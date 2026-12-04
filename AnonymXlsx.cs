using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace BK;

public sealed class AnonymOptions
{
    public bool Names { get; init; } = true;
    public bool Numbers { get; init; } = true;
    public bool Contacts { get; init; } = true;
    public bool Comments { get; init; } = true;
}

public sealed record AnonymReport(
    string Output,
    string Format,
    bool FormatPreserved,
    int Sheets,
    int Cells,
    int Replaced,
    Dictionary<string, int> ByKind,
    string Note)
{
    public string Summary =>
        $"{Path.GetFileName(Output)} · листов {Sheets} · просмотрено ячеек {Cells} · замен {Replaced}";

    public string KindsText =>
        string.Join(" · ", ByKind.OrderByDescending(p => p.Value).Select(p => $"{p.Key}: {p.Value}"));
}

/// <summary>
/// Обезличиватель книг Excel. Работает на уровне пакета OOXML: меняются только значения ячеек,
/// а стили, формулы, листы, диаграммы, сводные и макросы (xl/vbaProject.bin) переносятся байт в байт.
/// Поэтому файл возвращается в том же формате, в котором его дали: .xlsm остаётся .xlsm с VBA,
/// .xlsx остаётся .xlsx, а .xls/.xlsb временно переводятся через установленный Excel (или LibreOffice).
/// Чаще всего обезличивают Реестр счетов.
/// </summary>
public static class FileAnonymizer
{
    private const string CompanyPrefix = "Компания ";
    private const string PersonPrefix = "Сотрудник ";
    private const string AddressPrefix = "Адрес ";
    private const string MailPrefix = "user";
    private const string PhoneMask = "+7 000 000-00-00";

    private static readonly Regex Inn = new(@"^\d{10}$|^\d{12}$", RegexOptions.Compiled);
    private static readonly Regex Ogrn = new(@"^\d{13}$|^\d{15}$", RegexOptions.Compiled);
    private static readonly Regex Kpp = new(@"^\d{9}$", RegexOptions.Compiled);
    private static readonly Regex Account = new(@"^\d{20}$", RegexOptions.Compiled);
    private static readonly Regex Snils = new(@"^\d{3}-?\d{3}-?\d{3} ?\d{2}$", RegexOptions.Compiled);
    private static readonly Regex Phone = new(@"^\+?[\d\s\-()]{10,20}$", RegexOptions.Compiled);
    private static readonly Regex Mail = new(@"[\w.+-]+@[\w-]+\.[\w.-]+", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex CompanyLike = new(
        @"(^|\s)(ООО|ОАО|ЗАО|ПАО|АО|ИП|НКО|АНО|ГУП|МУП|ФГУП|LLC|Ltd|Inc)(\s|$|""|«)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // «Иванов Иван Иванович», «Иванов И. И.», «И.И. Иванов»
    private static readonly Regex FullName = new(
        @"^[А-ЯЁ][а-яё]+(\s+[А-ЯЁ][а-яё]+){1,2}$|^[А-ЯЁ][а-яё]+\s+[А-ЯЁ]\.\s?[А-ЯЁ]\.$|^[А-ЯЁ]\.\s?[А-ЯЁ]\.\s?[А-ЯЁ][а-яё]+$",
        RegexOptions.Compiled);

    private static readonly Regex AddressLike = new(
        @"(^|\s)(г\.|город|ул\.|улица|пр-т|проспект|пер\.|обл\.|область|край|респ\.|д\.|дом|кв\.|офис|шоссе|наб\.)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex CellPattern = new(
        @"<c\b(?<attr>[^>]*?)(?:/>|>(?<body>.*?)</c>)",
        RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex RefPattern = new(@"\br=""(?<ref>[A-Z]+)(?<row>\d+)""", RegexOptions.Compiled);
    private static readonly Regex SimpleText = new(@"<t\b[^>]*>(?<text>.*?)</t>", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex SharedIndex = new(@"<v>(?<index>\d+)</v>", RegexOptions.Compiled);

    private enum Kind { Unknown, Company, Person, Inn, Kpp, Ogrn, Account, Phone, Mail, Address }

    /// <summary>
    /// Уже встреченные названия: точное совпадение даёт тот же псевдоним,
    /// а вхождение внутрь более длинного текста тоже вырезается.
    /// </summary>
    private sealed class KnownNames
    {
        private readonly Dictionary<string, string> _exact = new(StringComparer.Ordinal);
        private readonly List<KeyValuePair<string, string>> _inside = new();

        public KnownNames(IEnumerable<KeyValuePair<string, string>> pairs)
        {
            foreach (var pair in pairs)
            {
                var from = pair.Key.Trim();
                if (from.Length < 4) continue;
                if (from.All(c => char.IsDigit(c) || c is '.' or ',' or ' ' or '-')) continue;

                _exact.TryAdd(TextNorm.Key(from), pair.Value);
                _inside.Add(new KeyValuePair<string, string>(from, pair.Value));
            }

            // Длинные названия заменяем первыми: «ООО Ромашка плюс» раньше, чем «Ромашка».
            _inside.Sort((a, b) => b.Key.Length.CompareTo(a.Key.Length));
        }

        public int Count => _exact.Count;

        public bool Exact(string text, out string alias) => _exact.TryGetValue(TextNorm.Key(text), out alias!);

        public string? Inside(string text)
        {
            var result = text;
            var touched = false;

            foreach (var pair in _inside)
            {
                if (pair.Key.Length > result.Length) continue;
                if (!result.Contains(pair.Key, StringComparison.OrdinalIgnoreCase)) continue;

                result = Replace(result, pair.Key, pair.Value);
                touched = true;
            }

            return touched ? result : null;
        }

        private static string Replace(string text, string from, string to)
        {
            var index = 0;
            var builder = new StringBuilder(text.Length);

            while (index < text.Length)
            {
                var at = text.IndexOf(from, index, StringComparison.OrdinalIgnoreCase);
                if (at < 0) break;

                builder.Append(text, index, at - index).Append(to);
                index = at + from.Length;
            }

            builder.Append(text, index, text.Length - index);
            return builder.ToString();
        }
    }

    public static AnonymReport Run(string source, string output, AnonymOptions? options = null)
    {
        options ??= new AnonymOptions();
        if (!File.Exists(source)) throw new FileNotFoundException("файл не найден", source);

        var ext = Path.GetExtension(source).ToLowerInvariant();
        if (Path.GetExtension(output).Length == 0) output += ext;

        // .xls и .xlsb нельзя переписать «как есть»: в них нет XML-пакета.
        // Переводим туда и обратно установленным Excel — оформление и макросы сохраняются.
        if (ext is ".xls" or ".xlsb")
            return RoundTrip(source, output, ext, options) ?? LegacyFallback(source, output, options);

        if (ext is not (".xlsx" or ".xlsm" or ".xltx" or ".xltm"))
            throw new NotSupportedException($"формат «{ext}» не поддерживается — дайте .xlsx, .xlsm, .xlsb или .xls");

        return Rewrite(source, output, options);
    }

    /// <summary>
    /// .xls / .xlsb → (Excel или LibreOffice) → .xlsx/.xlsm → чистка → обратно в исходный формат.
    /// Если офисного пакета нет, возвращает null и срабатывает запасной путь.
    /// </summary>
    private static AnonymReport? RoundTrip(string source, string output, string ext, AnonymOptions options)
    {
        var temp = Path.Combine(Path.GetTempPath(), "bk-anon-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        try
        {
            var middle = ext == ".xlsb" ? ".xlsm" : ".xlsx";
            var open = Path.Combine(temp, "in" + middle);
            var clean = Path.Combine(temp, "clean" + middle);
            var back = Path.Combine(temp, "out" + ext);

            if (!OfficeConvert.TryConvert(source, open, out var via)) return null;
            var inner = Rewrite(open, clean, options);
            if (!OfficeConvert.TryConvert(clean, back, out _)) return null;

            var full = Path.GetFullPath(output);
            Directory.CreateDirectory(Path.GetDirectoryName(full) ?? ".");
            File.Copy(back, full, true);

            return inner with
            {
                Output = full,
                Format = ext.TrimStart('.'),
                FormatPreserved = true,
                Note = $"формат {ext} сохранён: книга временно открыта через {via}, оформление и макросы не тронуты"
            };
        }
        catch
        {
            return null;
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { /* временная папка */ }
        }
    }

    /// <summary>Запасной путь без Excel: читаем значения и пишем новую .xlsx (только данные).</summary>
    private static AnonymReport LegacyFallback(string source, string output, AnonymOptions options)
    {
        var actual = Path.ChangeExtension(output, ".xlsx");
        var book = new Book();
        var kinds = new Dictionary<string, int>();
        var sheets = new List<XlSheet>();
        var cells = 0;
        var replaced = 0;

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        using (var stream = File.OpenRead(source))
        using (var reader = ExcelDataReader.ExcelReaderFactory.CreateReader(stream))
        {
            do
            {
                var sheet = new XlSheet(string.IsNullOrWhiteSpace(reader.Name) ? "Лист" : reader.Name);
                var columnKinds = new Dictionary<int, Kind>();
                var first = true;

                while (reader.Read())
                {
                    var row = new string[Math.Max(1, reader.FieldCount)];
                    for (var c = 0; c < row.Length; c++)
                    {
                        var value = reader.GetValue(c);
                        row[c] = value switch
                        {
                            null => "",
                            DateTime date => date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
                            double number => Math.Round(number, 2).ToString("0.##", CultureInfo.InvariantCulture),
                            _ => value.ToString() ?? ""
                        };
                        cells++;
                    }

                    if (first)
                    {
                        for (var c = 0; c < row.Length; c++) columnKinds[c] = Classify(row[c]);
                        sheet.Head(row);
                        first = false;
                        continue;
                    }

                    for (var c = 0; c < row.Length; c++)
                    {
                        if (row[c].Length == 0) continue;
                        var clean = Apply(row[c], columnKinds.GetValueOrDefault(c, Kind.Unknown), book, options, out var label);
                        if (clean == row[c]) continue;

                        row[c] = clean;
                        replaced++;
                        kinds[label] = kinds.GetValueOrDefault(label) + 1;
                    }

                    sheet.Text(row.Cast<string?>().ToArray());
                }

                if (first) sheet.Head("пусто");
                sheets.Add(sheet);
            }
            while (reader.NextResult());
        }

        var full = Path.GetFullPath(actual);
        Directory.CreateDirectory(Path.GetDirectoryName(full) ?? ".");
        Xlsx.Save(full, sheets);

        return new AnonymReport(full, "xlsx", false, sheets.Count, cells, replaced, kinds,
            $"на компьютере не найден ни Excel, ни LibreOffice — {Path.GetExtension(source)} сохранён как .xlsx (только данные). " +
            "Установите Excel, и файл вернётся в исходном формате вместе с оформлением");
    }

    // ---- основная чистка OOXML -------------------------------------------------

    private static AnonymReport Rewrite(string source, string output, AnonymOptions options)
    {
        var book = new Book();
        var kinds = new Dictionary<string, int>();
        var swaps = new Dictionary<string, string>(StringComparer.Ordinal);
        var sheets = 0;
        var cells = 0;
        var replaced = 0;

        var full = Path.GetFullPath(output);
        Directory.CreateDirectory(Path.GetDirectoryName(full) ?? ".");

        using var input = ZipFile.OpenRead(source);

        var shared = ReadShared(input);

        // Проход 1: разведка. Копим пары «было → стало», чтобы те же имена вычистить
        // из кэшей сводных, подписей диаграмм и с других листов — там, где колонку
        // никак не назвали и определить «это компания» по шапке нельзя.
        foreach (var entry in input.Entries)
        {
            var lower = entry.FullName.ToLowerInvariant();
            if (!(lower.StartsWith("xl/worksheets/") && lower.EndsWith(".xml"))) continue;
            AnonymizeSheet(ReadText(entry), shared, book, options, swaps);
        }

        var known = new KnownNames(swaps);

        // Проход 2: собственно запись — теперь любое знакомое название заменяется на том же листе,
        // в какой бы колонке оно ни стояло.
        var ready = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var entry in input.Entries)
        {
            var lower = entry.FullName.ToLowerInvariant();
            if (!(lower.StartsWith("xl/worksheets/") && lower.EndsWith(".xml"))) continue;

            var outcome = AnonymizeSheet(ReadText(entry), shared, book, options, swaps, known);
            sheets++;
            cells += outcome.Cells;
            replaced += outcome.Replaced;
            foreach (var pair in outcome.Kinds)
                kinds[pair.Key] = kinds.GetValueOrDefault(pair.Key) + pair.Value;

            if (outcome.Changed) ready[entry.FullName] = Encoding.UTF8.GetBytes(outcome.Xml);
        }

        using var result = new FileStream(full, FileMode.Create, FileAccess.Write);
        using (var zip = new ZipArchive(result, ZipArchiveMode.Create))
        {
            foreach (var entry in input.Entries)
            {
                var name = entry.FullName;
                var lower = name.ToLowerInvariant();
                byte[]? replacement = null;

                if (ready.TryGetValue(name, out var sheet)) replacement = sheet;
                else if (lower == "xl/sharedstrings.xml") replacement = Encoding.UTF8.GetBytes(EmptyShared());
                else if (lower.StartsWith("xl/tables/") && lower.EndsWith(".xml"))
                {
                    var text = ReadText(entry);
                    var clean = CleanFilter(text, swaps);
                    if (!ReferenceEquals(clean, text)) replacement = Encoding.UTF8.GetBytes(clean);
                }
                else if (lower.StartsWith("xl/pivotcache/") && lower.EndsWith(".xml"))
                {
                    var text = ReadText(entry);
                    var clean = CleanCache(text, swaps, book, options, lower.Contains("definition"));
                    if (!ReferenceEquals(clean, text)) replacement = Encoding.UTF8.GetBytes(clean);
                }
                else if ((lower.StartsWith("xl/charts/") || lower.StartsWith("xl/drawings/"))
                         && lower.EndsWith(".xml") && swaps.Count > 0)
                {
                    var text = ReadText(entry);
                    var clean = CleanChart(text, swaps);
                    if (!ReferenceEquals(clean, text)) replacement = Encoding.UTF8.GetBytes(clean);
                }
                else if (options.Comments && lower == "docprops/core.xml")
                    replacement = Encoding.UTF8.GetBytes(CleanTags(ReadText(entry), "creator", "lastModifiedBy"));
                else if (options.Comments && lower == "docprops/app.xml")
                    replacement = Encoding.UTF8.GetBytes(CleanTags(ReadText(entry), "Company", "Manager"));
                else if (options.Comments && lower.StartsWith("xl/comments") && lower.EndsWith(".xml"))
                    replacement = Encoding.UTF8.GetBytes(CleanTags(ReadText(entry), "t", "author"));
                else if (options.Comments && lower.StartsWith("xl/threadedcomments") && lower.EndsWith(".xml"))
                    replacement = Encoding.UTF8.GetBytes(CleanTags(ReadText(entry), "t", "author"));

                var copy = zip.CreateEntry(name, CompressionLevel.Optimal);
                using var target = copy.Open();

                if (replacement is null)
                {
                    using var origin = entry.Open();
                    origin.CopyTo(target);
                }
                else
                {
                    target.Write(replacement, 0, replacement.Length);
                }
            }
        }

        return new AnonymReport(
            full,
            Path.GetExtension(full).TrimStart('.').ToLowerInvariant(),
            true,
            sheets,
            cells,
            replaced,
            kinds,
            "формат сохранён: стили, формулы, листы, сводные и макросы не тронуты");
    }

    private sealed record SheetOutcome(string Xml, bool Changed, int Cells, int Replaced, Dictionary<string, int> Kinds);

    private static SheetOutcome AnonymizeSheet(string xml, List<string> shared, Book book,
        AnonymOptions options, Dictionary<string, string> swaps, KnownNames? known = null)
    {
        // 1. Разбираем ячейки по местам: строка → колонка → (что нашли).
        var grid = new SortedDictionary<int, Dictionary<string, Cell>>();
        var cells = 0;

        foreach (Match match in CellPattern.Matches(xml))
        {
            var attr = match.Groups["attr"].Value;
            var reference = RefPattern.Match(attr);
            if (!reference.Success) continue;

            var column = reference.Groups["ref"].Value;
            var row = int.Parse(reference.Groups["row"].Value, CultureInfo.InvariantCulture);
            var body = match.Groups["body"].Success ? match.Groups["body"].Value : "";

            var type = Attr(attr, "t");
            var text = type switch
            {
                "s" => Indexed(body, shared),
                "inlineStr" => TextOf(body),
                "str" => Straight(body),
                _ => null
            };

            cells++;
            if (text is null) continue;

            if (!grid.TryGetValue(row, out var line)) grid[row] = line = new(StringComparer.Ordinal);
            line[column] = new Cell(match, attr, text);
        }

        if (grid.Count == 0) return new SheetOutcome(xml, false, cells, 0, new());

        // 2. Ищем шапку: первая строка сверху, где хотя бы две ячейки похожи на подписи колонок.
        var columnKinds = new Dictionary<string, Kind>(StringComparer.Ordinal);
        var headerRow = 0;

        foreach (var (row, line) in grid.Take(30))
        {
            var labels = line.Values.Count(c => c.Text.Length is > 0 and < 80);
            if (labels < 2) continue;

            headerRow = row;
            foreach (var pair in line) columnKinds[pair.Key] = Classify(pair.Value.Text);
            break;
        }

        // 3. Заменяем значения. Формулы не трогаем: они пересчитаются сами.
        var edits = new List<(Cell Cell, string New)>();
        var replaced = 0;
        var byKind = new Dictionary<string, int>();

        foreach (var (row, line) in grid)
        {
            foreach (var (column, cell) in line)
            {
                if (row <= headerRow) continue;
                if (cell.HasFormula) continue;
                if (string.IsNullOrWhiteSpace(cell.Text)) continue;

                var kind = columnKinds.GetValueOrDefault(column, Kind.Unknown);
                var clean = Apply(cell.Text, kind, book, options, out var label, known);
                if (clean == cell.Text) continue;

                edits.Add((cell, clean));
                swaps.TryAdd(cell.Text, clean);
                replaced++;
                byKind[label] = byKind.GetValueOrDefault(label) + 1;
            }
        }

        // 4. Общая таблица строк в результате опустеет — значит и нетронутые ячейки,
        // которые на неё ссылаются, надо перевести во встроенный текст, иначе они пропадут.
        var kept = new List<(Cell Cell, string New)>();
        foreach (var line in grid.Values)
        foreach (var cell in line.Values)
        {
            if (!cell.IsShared) continue;
            if (edits.Any(e => ReferenceEquals(e.Cell, cell))) continue;
            kept.Add((cell, cell.Text));
        }

        // 3б. У формул с текстовым результатом закешировано значение — если это название,
        // его надо убрать: Excel посчитает заново и возьмёт уже очищенные данные.
        foreach (var line in grid.Values)
        foreach (var cell in line.Values)
        {
            if (!cell.HasFormula) continue;
            if (!cell.Attr.Contains("t=\"str\"")) continue;
            if (!swaps.ContainsKey(cell.Text)) continue;

            cell.StripCached = true;
            if (!edits.Any(e => ReferenceEquals(e.Cell, cell)) && !kept.Any(k => ReferenceEquals(k.Cell, cell)))
                kept.Add((cell, cell.Text));
        }

        if (edits.Count == 0 && kept.Count == 0)
            return new SheetOutcome(xml, false, cells, 0, byKind);

        // Меняем с конца документа к началу, чтобы не сбить позиции найденных фрагментов.
        var ordered = edits.Concat(kept).OrderByDescending(e => e.Cell.Match.Index).ToList();
        var builder = new StringBuilder(xml);
        foreach (var (cell, value) in ordered)
        {
            builder.Remove(cell.Match.Index, cell.Match.Length);
            builder.Insert(cell.Match.Index,
                cell.StripCached ? FormulaOnly(cell) : CellXml(cell.Attr, value));
        }

        return new SheetOutcome(builder.ToString(), true, cells, replaced, byKind);
    }

    private sealed class Cell
    {
        public Cell(Match match, string attr, string text)
        {
            Match = match;
            Attr = attr;
            Text = text;
        }

        public Match Match { get; }
        public string Attr { get; }
        public string Text { get; }

        /// <summary>Убрать закешированное значение формулы: пусть Excel пересчитает.</summary>
        public bool StripCached { get; set; }

        public bool IsShared => Attr.Contains("t=\"s\"");
        public bool HasFormula => Match.Groups["body"].Success && Match.Groups["body"].Value.Contains("<f");
        public string Body => Match.Groups["body"].Success ? Match.Groups["body"].Value : "";
    }

    /// <summary>Оставляет формулу, но без закешированного текстового результата.</summary>
    private static string FormulaOnly(Cell cell)
    {
        var reference = RefPattern.Match(cell.Attr);
        var style = Attr(cell.Attr, "s");

        var head = new StringBuilder("<c r=\"").Append(reference.Success ? reference.Groups["ref"].Value + reference.Groups["row"].Value : "A1").Append('"');
        if (style.Length > 0) head.Append(" s=\"").Append(style).Append('"');
        head.Append('>');

        var formula = Regex.Match(cell.Body, @"<f\b[^>]*?(?:/>|>.*?</f>)", RegexOptions.Singleline);
        head.Append(formula.Success ? formula.Value : "");
        head.Append("</c>");
        return head.ToString();
    }

    /// <summary>Собирает ячейку заново: ссылка и стиль сохраняются, значение — встроенный текст.</summary>
    private static string CellXml(string attr, string text)
    {
        var reference = RefPattern.Match(attr);
        var style = Attr(attr, "s");

        var head = new StringBuilder("<c r=\"").Append(reference.Success ? reference.Groups["ref"].Value + reference.Groups["row"].Value : "A1").Append('"');
        if (style.Length > 0) head.Append(" s=\"").Append(style).Append('"');
        head.Append(" t=\"inlineStr\"><is><t xml:space=\"preserve\">");
        head.Append(SecurityElement.Escape(text));
        head.Append("</t></is></c>");
        return head.ToString();
    }

    private static string Attr(string attr, string name)
    {
        var match = Regex.Match(attr, $@"\b{name}=""(?<value>[^""]*)""", RegexOptions.None, TimeSpan.FromSeconds(2));
        return match.Success ? match.Groups["value"].Value : "";
    }

    private static string? Indexed(string body, List<string> shared)
    {
        var match = SharedIndex.Match(body);
        if (!match.Success) return null;
        var index = int.Parse(match.Groups["index"].Value, CultureInfo.InvariantCulture);
        return index >= 0 && index < shared.Count ? shared[index] : "";
    }

    private static string TextOf(string body)
    {
        var texts = SimpleText.Matches(body).Select(m => m.Groups["text"].Value);
        var joined = string.Concat(texts);
        return Unescape(joined);
    }

    private static string Straight(string body)
    {
        var match = Regex.Match(body, @"<v>(?<value>.*?)</v>", RegexOptions.Singleline, TimeSpan.FromSeconds(2));
        return match.Success ? Unescape(match.Groups["value"].Value) : "";
    }

    private static string Unescape(string text) =>
        SecurityElement.Escape(null!) is null ? System.Net.WebUtility.HtmlDecode(text) : text;

    private static readonly Regex CacheString = new(@"<s\b(?<pre>[^>]*?)\bv=""(?<value>[^""]*)""", RegexOptions.Compiled);
    private static readonly Regex ChartValue = new(@"<c:v>(?<value>[^<]*)</c:v>", RegexOptions.Compiled);

    private static readonly Regex FilterValue = new(@"<filter\b[^>]*\bval=""(?<value>[^""]*)""", RegexOptions.Compiled);

    /// <summary>Сохранённые значения фильтров в таблице — тоже текст с названиями клиентов.</summary>
    private static string CleanFilter(string xml, Dictionary<string, string> swaps)
    {
        var touched = false;
        var result = FilterValue.Replace(xml, m =>
        {
            var original = System.Net.WebUtility.HtmlDecode(m.Groups["value"].Value);
            if (!swaps.TryGetValue(original, out var clean)) return m.Value;
            touched = true;
            return m.Value.Replace(m.Groups["value"].Value, SecurityElement.Escape(clean));
        });

        return touched ? result : xml;
    }

    /// <summary>Кэш сводной: подменяем строки теми же псевдонимами и просим Excel пересобрать сводную при открытии.</summary>
    private static string CleanCache(string xml, Dictionary<string, string> swaps, Book book,
        AnonymOptions options, bool definition)
    {
        var touched = false;
        var result = CacheString.Replace(xml, m =>
        {
            var original = System.Net.WebUtility.HtmlDecode(m.Groups["value"].Value);
            if (!swaps.TryGetValue(original, out var clean))
            {
                clean = Apply(original, Kind.Unknown, book, options, out _);
                if (clean == original) return m.Value;
            }

            touched = true;
            return $"<s{m.Groups["pre"].Value}v=\"{SecurityElement.Escape(clean)}\"";
        });

        if (definition && touched && !result.Contains("refreshOnLoad="))
            result = Regex.Replace(result, @"<pivotCacheDefinition\b", "<pivotCacheDefinition refreshOnLoad=\"1\"",
                RegexOptions.None, TimeSpan.FromSeconds(5));

        return touched ? result : xml;
    }

    /// <summary>Подписи категорий диаграмм (топ клиентов и подобное).</summary>
    private static string CleanChart(string xml, Dictionary<string, string> swaps)
    {
        var touched = false;
        var result = ChartValue.Replace(xml, m =>
        {
            var original = System.Net.WebUtility.HtmlDecode(m.Groups["value"].Value);
            if (!swaps.TryGetValue(original, out var clean)) return m.Value;
            touched = true;
            return "<c:v>" + SecurityElement.Escape(clean) + "</c:v>";
        });

        return touched ? result : xml;
    }

    // ---- правила замены ---------------------------------------------------------

    private sealed class Book
    {
        private readonly Dictionary<string, string> _map = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _counters = new(StringComparer.Ordinal);

        public string Alias(string prefix, string key)
        {
            if (_map.TryGetValue(prefix + "\u0000" + key, out var known)) return known;

            var number = _counters.GetValueOrDefault(prefix) + 1;
            _counters[prefix] = number;

            var alias = prefix switch
            {
                MailPrefix => $"{MailPrefix}{number}@example.com",
                _ => prefix + number.ToString(CultureInfo.InvariantCulture)
            };

            _map[prefix + "\u0000" + key] = alias;
            return alias;
        }
    }

    private static string Apply(string raw, Kind kind, Book book, AnonymOptions options, out string label,
        KnownNames? known = null)
    {
        label = "";
        var text = raw.Trim();
        if (text.Length == 0) return raw;

        if (options.Numbers)
        {
            if (Inn.IsMatch(text)) { label = "ИНН и ОГРН"; return new string('0', text.Length); }
            if (Ogrn.IsMatch(text)) { label = "ИНН и ОГРН"; return new string('0', text.Length); }
            if (Kpp.IsMatch(text)) { label = "ИНН и ОГРН"; return new string('0', text.Length); }
            if (Account.IsMatch(text)) { label = "счета"; return new string('0', text.Length); }
            if (Snils.IsMatch(text)) { label = "счета"; return Regex.Replace(text, @"\d", "0"); }
        }

        if (options.Contacts)
        {
            if (Mail.IsMatch(text) && text.Length < 120) { label = "почта"; return book.Alias(MailPrefix, text); }
            if (Phone.IsMatch(text) && text.Length <= 20) { label = "телефоны"; return PhoneMask; }
            if (AddressLike.IsMatch(text) && text.Length > 12) { label = "адреса"; return book.Alias(AddressPrefix, text); }
        }

        if (options.Names)
        {
            if (kind == Kind.Company || CompanyLike.IsMatch(text))
            {
                label = "компании";
                return book.Alias(CompanyPrefix, TextNorm.Key(text));
            }

            if (kind == Kind.Person || (FullName.IsMatch(text) && text.Length <= 60 && !CompanyLike.IsMatch(text)))
            {
                label = "люди";
                return book.Alias(PersonPrefix, TextNorm.Key(text));
            }
        }

        // Сюда дошли только те значения, которые по шапке не опознали. Если такое название
        // уже встречалось на другом листе — берём тот же псевдоним, чтобы «БалтКам» везде
        // становился одной и той же «Компанией 3», а не оставался вовсе без замены.
        if (known is not null && text.Length > 2 && !text.All(char.IsDigit))
        {
            if (known.Exact(text, out var alias))
            {
                label = "по реестру";
                return alias;
            }

            if (known.Inside(text) is { } mixed)
            {
                label = "по реестру";
                return mixed;
            }
        }

        return raw;
    }

    private static Kind Classify(string text)
    {
        var value = (text ?? "").Trim().ToLowerInvariant();
        if (value.Length == 0) return Kind.Unknown;

        if (value.Contains("инн")) return Kind.Inn;
        if (value.Contains("кпп")) return Kind.Kpp;
        if (value.Contains("огрн")) return Kind.Ogrn;
        if (value.Contains("счет") || value.Contains("счёт") || value.Contains("р/с")) return Kind.Account;
        if (value.Contains("телефон") || value.Contains("тел.")) return Kind.Phone;
        if (value.Contains("почта") || value.Contains("e-mail") || value.Contains("email")) return Kind.Mail;
        if (value.Contains("адрес")) return Kind.Address;
        if (value.Contains("менеджер") || value.Contains("автор") || value.Contains("сотрудник") ||
            value.Contains("фио") || value.Contains("исполнитель")) return Kind.Person;
        if (value.Contains("контрагент") || value.Contains("покупатель") || value.Contains("клиент") ||
            value.Contains("поставщик") || value.Contains("компания") || value.Contains("организация")) return Kind.Company;

        return Kind.Unknown;
    }

    // ---- служебное ---------------------------------------------------------------

    private static List<string> ReadShared(ZipArchive archive)
    {
        var list = new List<string>();
        var entry = archive.GetEntry("xl/sharedStrings.xml");
        if (entry is null) return list;

        var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        try
        {
            doc.LoadXml(ReadText(entry));
        }
        catch
        {
            return list;
        }

        var ns = new XmlNamespaceManager(doc.NameTable);
        ns.AddNamespace("m", "http://schemas.openxmlformats.org/spreadsheetml/2006/main");

        var items = doc.SelectNodes("//m:si", ns);
        if (items is null) return list;

        foreach (XmlNode item in items)
        {
            var direct = item.SelectSingleNode("m:t", ns)?.InnerText;
            if (direct is not null)
            {
                list.Add(direct);
                continue;
            }

            var runs = item.SelectNodes("m:r/m:t", ns);
            list.Add(runs is null ? "" : string.Concat(runs.Cast<XmlNode>().Select(r => r.InnerText)));
        }

        return list;
    }

    private static string EmptyShared() =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" count=\"0\" uniqueCount=\"0\"/>";

    private static string CleanTags(string xml, params string[] tags)
    {
        var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        try
        {
            doc.LoadXml(xml);
            var changed = false;

            foreach (var tag in tags)
            {
                var nodes = doc.GetElementsByTagName(tag);
                foreach (XmlNode node in nodes)
                {
                    if (node.InnerText.Length == 0) continue;
                    node.InnerText = "";
                    changed = true;
                }
            }

            return changed ? doc.OuterXml : xml;
        }
        catch
        {
            return xml;
        }
    }

    private static string ReadText(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
