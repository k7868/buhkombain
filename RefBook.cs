using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace BK;

public sealed record MergeReport(
    string Output,
    string Sheet,
    string Table,
    int Added,
    int Already,
    int Checked,
    int NewRows,
    List<string> Notes)
{
    public string Summary =>
        $"добавлено {Added}, уже было {Already}, на проверку {Checked}";
}

/// <summary>
/// Переносит выгрузку 1С в боевой Реестр так, как это делает бот: новые счета встают
/// в ту же таблицу (Таблица33) рядом со старыми — номер к номерам, дата к датам, клиент к
/// клиентам, суммы к суммам. Строка берётся по образцу последней строки реестра, поэтому
/// формулы, форматы, проверки данных и оформление наследуются, а значит новые данные так же
/// подхватываются сводными, дашбордами и макросами. Книга остаётся .xlsm с vbaProject.bin.
/// </summary>
public static class RegistryMerge
{
    private static readonly Regex RowPattern = new(@"<row\b[^>]*?(?:/>|>.*?</row>)", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex CellPattern = new(@"<c\b[^>]*?(?:/>|>.*?</c>)", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex CellRef = new(@"r=""(?<col>[A-Z]+)(?<row>\d+)""", RegexOptions.Compiled);
    private static readonly Regex RowNum = new(@"<row\b[^>]*?r=""(?<row>\d+)""", RegexOptions.Compiled);
    private static readonly Regex TableRef = new(@"<table\b[^>]*?\bref=""(?<ref>[^""]*)""", RegexOptions.Compiled);
    private static readonly Regex ColumnName = new(@"<tableColumn\b[^>]*\bname=""(?<name>[^""]*)""", RegexOptions.Compiled);

    public sealed record TableInfo(string Sheet, string SheetPath, string TablePath, string Name, string Reference,
        int HeaderRow, int FirstColumn, int LastRow, int TotalsRows, List<string> Columns);

    // ---- чтение книги ----------------------------------------------------------

    /// <summary>Находит в книге таблицу Реестра: та, где есть номер счёта, дата, клиент и сумма.</summary>
    public static TableInfo Describe(string path)
    {
        using var zip = ZipFile.OpenRead(path);

        var sheets = ReadSheets(zip);
        var tables = ReadTables(zip, sheets);

        foreach (var table in tables)
        {
            var names = table.Columns.Select(c => TextNorm.Header(c)).ToList();

            bool Has(params string[] keys) => names.Any(n => keys.Any(k => n.Contains(k)));

            if (!Has("счет", "номер") || !Has("дата") || !Has("сумм")) continue;

            var owner = sheets.FirstOrDefault(s => s.Targets.Contains(table.Path));
            if (owner is null) continue;

            var reference = table.Reference;
            var (firstCol, headerRow, lastColLetter, lastRow) = ParseRef(reference);

            return new TableInfo(owner.Name, owner.Path, table.Path, table.Name, reference,
                headerRow, firstCol, lastRow, table.TotalsRows, table.Columns);
        }

        throw new InvalidOperationException(
            "в книге не нашлась таблица Реестра: нужны колонки с номером счёта, датой, клиентом и суммой");
    }

    // ---- основной проход -------------------------------------------------------

    public static MergeReport Run(string registryPath, string oneCPath, string outputPath, bool dry = false)
    {
        if (!File.Exists(registryPath)) throw new FileNotFoundException("реестр не найден", registryPath);
        if (!File.Exists(oneCPath)) throw new FileNotFoundException("выгрузка 1С не найдена", oneCPath);

        var oneC = OneCImporter.Import(oneCPath);
        var info = Describe(registryPath);

        var notes = new List<string>
        {
            $"выгрузка 1С: лист «{oneC.Sheet}», строк {oneC.Rows.Count}",
            $"реестр: лист «{info.Sheet}», таблица «{info.Name}» {info.Reference}"
        };

        using var zip = ZipFile.OpenRead(registryPath);
        var sheet = ReadText(zip, info.SheetPath);

        var rows = ReadRows(sheet, ReadShared(zip));
        var dataEnd = info.LastRow - info.TotalsRows;
        var columnOf = MapColumns(info);

        // Что уже есть в реестре: номер → строки с датами.
        var existing = new Dictionary<string, List<(int Row, string? Date)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (number, row, date) in rows.Data)
        {
            if (row < info.HeaderRow + 1 || row > dataEnd) continue;
            if (string.IsNullOrWhiteSpace(number)) continue;

            if (!existing.TryGetValue(number, out var list)) existing[number] = list = new();
            list.Add((row, date));
        }

        var added = new List<ShipmentRow>();
        var already = 0;
        var checkedRows = 0;

        foreach (var row in oneC.Rows)
        {
            var key = TextNorm.Number(row.Number);
            if (key.Length == 0) continue;

            if (!existing.TryGetValue(key, out var found))
            {
                added.Add(row);
                continue;
            }

            if (found.Any(f => SameDay(f.Date, row.Date)))
            {
                already++;
                continue;
            }

            checkedRows++;
            notes.Add($"на проверку {row.Number} · {row.Date} · {row.Buyer} — в реестре уже есть строки {string.Join(", ", found.Select(f => f.Row))}");
        }

        if (dry)
            return new MergeReport(outputPath, info.Sheet, info.Name, added.Count, already, checkedRows, 0, notes);

        var template = rows.TemplateRow(dataEnd);
        if (template is null)
            throw new InvalidOperationException($"в таблице нет строки-образца (строка {dataEnd}) — некуда вставлять новые счета");

        // Новые строки встают сразу после последней строки данных, итоговая строка съезжает вниз.
        var insertAt = dataEnd + 1;
        var shift = added.Count;

        var builder = new StringBuilder(sheet);
        var elements = rows.Elements.OrderByDescending(e => e.Start).ToList();

        // 1. Сдвигаем всё, что было на месте итоговой строки и ниже.
        var moved = new List<string>();
        foreach (var element in elements.Where(e => e.Row >= insertAt))
        {
            var shifted = ShiftRow(element.Xml, element.Row + shift);
            builder.Remove(element.Start, element.Length);
            builder.Insert(element.Start, shifted);
            moved.Add(element.Xml);
        }

        // 2. Вставляем новые строки на освободившееся место.
        var position = rows.ElementAt(insertAt)?.Start ?? rows.EndOfData;
        var fresh = new StringBuilder();
        for (var i = 0; i < added.Count; i++)
            fresh.Append(BuildRow(template, insertAt + i, added[i], columnOf));

        builder.Insert(position, fresh.ToString());

        var result = builder.ToString();

        // 3. Растягиваем саму таблицу и фильтр, иначе Excel не увидит новые данные.
        var newLast = info.LastRow + shift;

        var tableXml = ReadText(zip, info.TablePath);
        var columnsCount = info.Columns.Count;
        var lastColumn = ColumnLetter(info.FirstColumn + columnsCount - 1);
        var newRef = $"{ColumnLetter(info.FirstColumn)}{info.HeaderRow}:{lastColumn}{newLast}";

        tableXml = Regex.Replace(tableXml, @"(<table\b[^>]*?)\bref=""[^""]*""",
            m => m.Groups[1].Value + $"ref=\"{newRef}\"", RegexOptions.None, TimeSpan.FromSeconds(5));
        tableXml = Regex.Replace(tableXml, @"<autoFilter\b[^>]*\bref=""[^""]*""",
            $"<autoFilter ref=\"{ColumnLetter(info.FirstColumn)}{info.HeaderRow}:{lastColumn}{(info.TotalsRows > 0 ? newLast - 1 : newLast)}\"");

        // 4. Диапазон листа и полный пересчёт при открытии.
        var lastSheetRow = rows.Elements.Count == 0 ? newLast : rows.Elements.Max(e => e.Row) + shift;
        result = Regex.Replace(result, @"<dimension\b[^>]*/>", m =>
        {
            var text = m.Value;
            var reference = Regex.Match(text, @"ref=""([A-Z]+)(\d+):([A-Z]+)(\d+)""");
            return reference.Success
                ? $"<dimension ref=\"{reference.Groups[1].Value}{reference.Groups[2].Value}:{reference.Groups[3].Value}{lastSheetRow}\"/>"
                : text;
        });

        // Общие формулы (одна формула на блок строк) растягиваем вместе со сдвигом.
        result = Regex.Replace(result, @"<f t=""shared""\s+ref=""(?<a>[A-Z]+)(?<from>\d+):(?<b>[A-Z]+)(?<to>\d+)""",
            m =>
            {
                var to = int.Parse(m.Groups["to"].Value, CultureInfo.InvariantCulture);
                var from = int.Parse(m.Groups["from"].Value, CultureInfo.InvariantCulture);
                // Растягиваем и блоки, которые заканчиваются последней строкой данных:
                // иначе вставленные строки оказались бы вне общего диапазона.
                var end = to >= dataEnd ? to + shift : to;
                return $"<f t=\"shared\" ref=\"{m.Groups["a"].Value}{from}:{m.Groups["b"].Value}{end}\"";
            });

        var workbook = ReadText(zip, "xl/workbook.xml");
        workbook = Regex.Replace(workbook, @"<calcPr\b[^>]*/>", m =>
        {
            var text = m.Value.TrimEnd('/', '>');
            if (text.Contains("fullCalcOnLoad")) return Regex.Replace(text, @"fullCalcOnLoad=""[^""]*""", "fullCalcOnLoad=\"1\"") + "/>";
            return text + " fullCalcOnLoad=\"1\"/>";
        });
        if (!workbook.Contains("<calcPr"))
            workbook = workbook.Replace("</workbook>", "<calcPr calcId=\"191029\" fullCalcOnLoad=\"1\"/></workbook>");

        // 5. Пишем книгу: всё, кроме изменённых частей, копируется байт в байт (vbaProject.bin в том числе).
        var full = Path.GetFullPath(outputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(full) ?? ".");

        using (var output = new FileStream(full, FileMode.Create, FileAccess.Write))
        using (var target = new ZipArchive(output, ZipArchiveMode.Create))
        {
            foreach (var entry in zip.Entries)
            {
                var lower = entry.FullName.ToLowerInvariant();
                if (lower == "xl/calccalcchain.xml" || lower == "xl/calcchain.xml") continue;

                var copy = target.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                using var stream = copy.Open();

                switch (lower)
                {
                    case var name when name == info.SheetPath.ToLowerInvariant():
                        Write(stream, result);
                        break;
                    case "xl/workbook.xml":
                        Write(stream, workbook);
                        break;
                    case var name when name == info.TablePath.ToLowerInvariant():
                        Write(stream, tableXml);
                        break;
                    case "[content_types].xml":
                        Write(stream, StripCalcChain(ReadText(zip, entry.FullName)));
                        break;
                    case "xl/_rels/workbook.xml.rels":
                        Write(stream, Regex.Replace(ReadText(zip, entry.FullName),
                            @"<Relationship[^>]*calcChain[^>]*/>", ""));
                        break;
                    case "xl/pivotcache/pivotcachedefinition1.xml":
                    case "xl/pivotcache/pivotcachedefinition2.xml":
                        Write(stream, Regex.Replace(ReadText(zip, entry.FullName), @"<pivotCacheDefinition\b",
                            "<pivotCacheDefinition refreshOnLoad=\"1\"", RegexOptions.None, TimeSpan.FromSeconds(5)));
                        break;
                    default:
                        using (var origin = entry.Open()) origin.CopyTo(stream);
                        break;
                }
            }
        }

        notes.Add($"новые строки поставлены в таблицу как {insertAt}…{insertAt + shift - 1}, итоговая строка съехала на {newLast}");
        notes.Add("макросы, сводные и дашборды на месте — Excel пересчитает всё при открытии");

        return new MergeReport(full, info.Sheet, info.Name, added.Count, already, checkedRows, shift, notes);
    }

    private static void Write(Stream stream, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        stream.Write(bytes, 0, bytes.Length);
    }

    private static string StripCalcChain(string xml) =>
        Regex.Replace(xml, @"<Override[^>]*calcChain[^>]*/>", "");

    // ---- строки листа ----------------------------------------------------------

    private sealed record SheetRow(int Row, int Start, int Length, string Xml);

    private sealed class RowSet
    {
        public List<SheetRow> Elements { get; } = new();
        public Dictionary<int, SheetRow> ByRow { get; } = new();
        public List<(string Number, int Row, string? Date)> Data { get; } = new();
        public int EndOfData { get; set; }

        public IReadOnlyList<(string Number, int Row, string? Date)> All => Data;

        public string? TemplateRow(int row) => ByRow.TryGetValue(row, out var found) ? found.Xml : null;

        public SheetRow? ElementAt(int row) => ByRow.GetValueOrDefault(row);
    }

    private static RowSet ReadRows(string sheet, List<string> shared)
    {
        var set = new RowSet();
        foreach (Match match in RowPattern.Matches(sheet))
        {
            var number = RowNum.Match(match.Value);
            if (!number.Success) continue;

            var row = int.Parse(number.Groups["row"].Value, CultureInfo.InvariantCulture);
            var element = new SheetRow(row, match.Index, match.Length, match.Value);
            set.Elements.Add(element);
            set.ByRow[row] = element;
            set.Data.Add((TextOf(element.Xml, "A", shared), row, TextOf(element.Xml, "B", shared)));
        }

        set.EndOfData = set.Elements.Count == 0 ? 0 : set.Elements.Max(e => e.Row);
        return set;
    }

    /// <summary>Достаёт текст ячейки колонки (общие строки не разворачиваем — нам нужны номера и даты).</summary>
    private static string TextOf(string rowXml, string column, List<string>? shared = null)
    {
        foreach (Match cell in CellPattern.Matches(rowXml))
        {
            var reference = CellRef.Match(cell.Value);
            if (!reference.Success || reference.Groups["col"].Value != column) continue;

            var body = cell.Value;
            var inline = Regex.Match(body, @"<is>.*?<t[^>]*>(?<text>.*?)</t>", RegexOptions.Singleline);
            if (inline.Success) return System.Net.WebUtility.HtmlDecode(inline.Groups["text"].Value);

            var value = Regex.Match(body, @"<v>(?<text>.*?)</v>", RegexOptions.Singleline);
            if (!value.Success) return "";

            var raw = System.Net.WebUtility.HtmlDecode(value.Groups["text"].Value);
            if (body.Contains("t=\"s\"") && shared is not null && int.TryParse(raw, out var index)
                && index >= 0 && index < shared.Count)
                return shared[index];

            return raw;
        }

        return "";
    }

    /// <summary>Переносит строку на новый номер: и саму <row>, и все ссылки ячеек внутри неё.</summary>
    private static string ShiftRow(string xml, int newRow)
    {
        var original = CurrentRow(xml);
        if (original == 0) return xml;

        // Сначала номер самой строки, потом ссылки ячеек внутри неё.
        var moved = Regex.Replace(xml, @"^<row\b(?<attr>[^>]*?)\br=""" + original + @"""",
            m => "<row" + m.Groups["attr"].Value + $"r=\"{newRow}\"", RegexOptions.None, TimeSpan.FromSeconds(2));

        return Regex.Replace(moved, @"r=""(?<col>[A-Z]+)" + original + @"""",
            m => $"r=\"{m.Groups["col"].Value}{newRow}\"", RegexOptions.None, TimeSpan.FromSeconds(2));
    }

    // Номер строки, которую сдвигаем: считается один раз на вызов.
    private static int CurrentRow(string xml) =>
        int.TryParse(RowNum.Match(xml).Groups["row"].Value, out var row) ? row : 0;

    /// <summary>Собирает новую строку по образцу: те же стили и формулы, только данные 1С.</summary>
    private static string BuildRow(string template, int row, ShipmentRow data, Dictionary<string, string> columnOf)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [columnOf.GetValueOrDefault("number", "A")] = data.Number,
            [columnOf.GetValueOrDefault("date", "B")] = RuDate(data.Date),
            [columnOf.GetValueOrDefault("client", "C")] = data.Buyer,
            [columnOf.GetValueOrDefault("amount", "D")] = (data.Cents / 100m).ToString("0.##", CultureInfo.InvariantCulture),
            [columnOf.GetValueOrDefault("status", "I")] = "не опл."
        };

        if (columnOf.TryGetValue("manager", out var manager)) values[manager] = data.Author;
        if (columnOf.TryGetValue("comment", out var comment)) values[comment] = data.Comment;

        var open = Regex.Match(template, @"^<row\b[^>]*>").Value;
        var head = Regex.Replace(open, @"\br=""\d+""", $"r=\"{row}\"", RegexOptions.None, TimeSpan.FromSeconds(2));

        // Пересобираем ячейки: ссылки на новую строку, значения — из 1С, формулы остаются формулами.
        var cells = new StringBuilder();
        foreach (Match cell in CellPattern.Matches(template))
        {
            var xml = cell.Value;
            var reference = CellRef.Match(xml);
            var column = reference.Success ? reference.Groups["col"].Value : "";

            if (values.TryGetValue(column, out var value))
            {
                cells.Append(ValueCell(column, row, xml, value));
                continue;
            }

            // Формулы без закешированного значения: Excel посчитает сам.
            var recomputed = Regex.Replace(xml, @"<v>.*?</v>", "", RegexOptions.Singleline);
            cells.Append(Regex.Replace(recomputed, @"r=""(?<col>[A-Z]+)\d+""",
                m => $"r=\"{m.Groups["col"].Value}{row}\"", RegexOptions.None, TimeSpan.FromSeconds(2)));
        }

        return head + (head.EndsWith("/>") ? "" : cells + "</row>");
    }

    /// <summary>Ячейка с готовым значением: сохраняет стиль и номер строки.</summary>
    private static string ValueCell(string column, int row, string templateCell, string? value)
    {
        var style = Regex.Match(templateCell, @"\bs=""(?<s>\d+)""");
        var styleAttr = style.Success ? $" s=\"{style.Groups["s"].Value}\"" : "";

        if (string.IsNullOrEmpty(value))
            return $"<c r=\"{column}{row}\"{styleAttr}/>";

        var numeric = Regex.IsMatch(value, @"^-?\d+([.,]\d+)?$");
        var text = SecurityElement.Escape(value.Replace(',', '.'));

        return numeric
            ? $"<c r=\"{column}{row}\"{styleAttr}><v>{text}</v></c>"
            : $"<c r=\"{column}{row}\"{styleAttr} t=\"inlineStr\"><is><t xml:space=\"preserve\">{SecurityElement.Escape(value)}</t></is></c>";
    }

    // ---- соответствие колонок --------------------------------------------------

    private static Dictionary<string, string> MapColumns(TableInfo info)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var names = info.Columns;

        string? Find(params string[] keys)
        {
            for (var i = 0; i < names.Count; i++)
            {
                var header = TextNorm.Header(names[i]);
                if (keys.Any(k => header.Contains(k))) return ColumnLetter(info.FirstColumn + i);
            }

            return null;
        }

        if (Find("счет", "номер", "№") is { } number) map["number"] = number;
        if (Find("датасчета", "дата") is { } date) map["date"] = date;
        if (Find("клиент", "покупатель", "контрагент") is { } client) map["client"] = client;
        if (Find("суммасчета", "сумма") is { } amount) map["amount"] = amount;
        if (Find("оплата", "статус") is { } status) map["status"] = status;
        if (Find("менеджер", "автор") is { } manager) map["manager"] = manager;
        if (Find("комментар") is { } comment) map["comment"] = comment;

        map["managersrc"] = "1С";
        return map;
    }

    // ---- служебные разборы -----------------------------------------------------

    private sealed record SheetEntry(string Name, string Path, string RelationshipId)
    {
        /// <summary>Куда ссылается лист: таблицы, рисунки, примечания.</summary>
        public HashSet<string> Targets { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    }
    private sealed record TableEntry(string Name, string Path, string RelationshipId, string Reference, int TotalsRows, List<string> Columns);

    private static List<SheetEntry> ReadSheets(ZipArchive zip)
    {
        var result = new List<SheetEntry>();
        var workbook = ReadText(zip, "xl/workbook.xml");
        var rels = ReadText(zip, "xl/_rels/workbook.xml.rels");

        var targets = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match m in Regex.Matches(rels, @"<Relationship[^>]*Id=""(?<id>[^""]*)""[^>]*Target=""(?<target>[^""]*)"""))
            targets[m.Groups["id"].Value] = Normalize("xl", m.Groups["target"].Value);

        foreach (Match m in Regex.Matches(workbook, @"<sheet\b[^>]*name=""(?<name>[^""]*)""[^>]*r:id=""(?<id>[^""]*)"""))
        {
            var id = m.Groups["id"].Value;
            if (targets.TryGetValue(id, out var path)) result.Add(new SheetEntry(Unescape(m.Groups["name"].Value), path, id));
        }

        return result;
    }

    private static List<TableEntry> ReadTables(ZipArchive zip, List<SheetEntry> sheets)
    {
        var result = new List<TableEntry>();
        foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith("xl/tables/") && e.FullName.EndsWith(".xml")))
        {
            var xml = ReadText(zip, entry.FullName);
            var head = Regex.Match(xml, @"<table\b[^>]*>");
            if (!head.Success) continue;

            var name = Regex.Match(head.Value, @"\bname=""(?<name>[^""]*)""").Groups["name"].Value;
            var reference = Regex.Match(head.Value, @"\bref=""(?<ref>[^""]*)""").Groups["ref"].Value;
            var totals = Regex.Match(head.Value, @"\btotalsRowCount=""(?<n>\d+)""");
            var columns = ColumnName.Matches(xml).Select(m => Unescape(m.Groups["name"].Value)).ToList();

            result.Add(new TableEntry(Unescape(name), entry.FullName, "", reference,
                totals.Success ? int.Parse(totals.Groups["n"].Value, CultureInfo.InvariantCulture) : 0, columns));
        }

        // Лист знает свои части через файл отношений: xl/worksheets/_rels/sheet1.xml.rels
        for (var i = 0; i < sheets.Count; i++)
        {
            var sheet = sheets[i];
            var relsPath = "xl/worksheets/_rels/" + Path.GetFileName(sheet.Path) + ".rels";
            var entry = zip.GetEntry(relsPath);
            if (entry is null) continue;

            var rels = ReadText(zip, relsPath);
            var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in Regex.Matches(rels, @"<Relationship[^>]*Target=""(?<target>[^""]*)"""))
                targets.Add(Normalize("xl/worksheets", m.Groups["target"].Value));

            sheets[i] = sheet with { Targets = targets };
        }

        return result;
    }

    private static string Normalize(string baseDir, string target)
    {
        var parts = (baseDir + "/" + target.Replace('\\', '/')).Split('/');
        var stack = new List<string>();
        foreach (var part in parts)
        {
            if (part is "" or ".") continue;
            if (part == "..") { if (stack.Count > 0) stack.RemoveAt(stack.Count - 1); continue; }
            stack.Add(part);
        }

        return string.Join("/", stack);
    }

    private static (int FirstColumn, int HeaderRow, string LastColumn, int LastRow) ParseRef(string reference)
    {
        var match = Regex.Match(reference, @"(?<a>[A-Z]+)(?<r1>\d+):(?<b>[A-Z]+)(?<r2>\d+)");
        if (!match.Success) throw new InvalidOperationException("непонятный диапазон таблицы: " + reference);

        return (ColumnIndex(match.Groups["a"].Value), int.Parse(match.Groups["r1"].Value, CultureInfo.InvariantCulture),
            match.Groups["b"].Value, int.Parse(match.Groups["r2"].Value, CultureInfo.InvariantCulture));
    }

    public static int ColumnIndex(string letters)
    {
        var index = 0;
        foreach (var ch in letters) index = index * 26 + (ch - 'A' + 1);
        return index;
    }

    public static string ColumnLetter(int index)
    {
        var text = "";
        while (index > 0)
        {
            var rest = (index - 1) % 26;
            text = (char)('A' + rest) + text;
            index = (index - 1) / 26;
        }

        return text.Length == 0 ? "A" : text;
    }

    private static bool SameDay(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;

        var a = Dates.TryIso(left);
        var b = Dates.TryIso(right);
        return a is not null && a == b;
    }

    private static string RuDate(string? iso) =>
        DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)
            : iso ?? "";

    /// <summary>Общая таблица строк: по индексу получаем текст, иначе номера и даты не сравнить.</summary>
    private static List<string> ReadShared(ZipArchive zip)
    {
        var list = new List<string>();
        var entry = zip.GetEntry("xl/sharedStrings.xml");
        if (entry is null) return list;

        var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        try
        {
            using var stream = entry.Open();
            doc.Load(stream);
        }
        catch
        {
            return list;
        }

        var ns = new XmlNamespaceManager(doc.NameTable);
        ns.AddNamespace("m", "http://schemas.openxmlformats.org/spreadsheetml/2006/main");

        if (doc.SelectNodes("//m:si", ns) is not { } items) return list;
        foreach (XmlNode item in items)
        {
            var direct = item.SelectSingleNode("m:t", ns)?.InnerText;
            if (direct is not null) { list.Add(direct); continue; }

            var runs = item.SelectNodes("m:r/m:t", ns);
            list.Add(runs is null ? "" : string.Concat(runs.Cast<XmlNode>().Select(r => r.InnerText)));
        }

        return list;
    }

    private static string Unescape(string text) => System.Net.WebUtility.HtmlDecode(text);

    private static string ReadText(ZipArchive zip, string path)
    {
        var entry = zip.GetEntry(path) ?? throw new InvalidOperationException("в книге нет части " + path);
        using var stream = entry.Open();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
