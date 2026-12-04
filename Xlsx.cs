using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace BK;

public enum XlKind { Text, Number, Money, Date, Head }

public sealed record XlCell(string Text, XlKind Kind, double Number = 0);

public sealed class XlSheet
{
    public string Name { get; }
    public List<XlCell[]> Rows { get; } = new();
    public int[] Widths { get; set; } = Array.Empty<int>();
    public string? Title { get; set; }
    public string? FilterRange { get; set; }
    public bool Freeze { get; set; } = true;

    public XlSheet(string name) => Name = name.Length > 30 ? name[..30] : name;

    public XlSheet Head(params string[] titles)
    {
        Rows.Add(titles.Select(t => new XlCell(t, XlKind.Head)).ToArray());
        return this;
    }

    public XlSheet Text(params string?[] values)
    {
        Rows.Add(values.Select(v => new XlCell(v ?? "", XlKind.Text)).ToArray());
        return this;
    }

    public XlSheet Money(long cents, params object?[] values)
    {
        var list = new List<XlCell>();
        var put = false;
        foreach (var value in values)
        {
            if (value is long m && !put) { list.Add(new XlCell("", XlKind.Money, m / 100.0)); put = true; }
            else if (value is null) list.Add(new XlCell("", XlKind.Text));
            else list.Add(new XlCell(value.ToString()!, XlKind.Text));
        }
        Rows.Add(list.ToArray());
        return this;
    }

    public XlSheet Row(params XlCell[] cells)
    {
        Rows.Add(cells);
        return this;
    }
}

public static class Xlsx
{
    public static string Save(string path, List<XlSheet> sheets)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        if (File.Exists(path)) File.Delete(path);

        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        Put(zip, "[Content_Types].xml", ContentTypes(sheets.Count));
        Put(zip, "_rels/.rels", Rels());
        Put(zip, "xl/workbook.xml", Workbook(sheets));
        Put(zip, "xl/_rels/workbook.xml.rels", WorkbookRels(sheets.Count));
        Put(zip, "xl/styles.xml", Styles());

        for (var i = 0; i < sheets.Count; i++)
            Put(zip, $"xl/worksheets/sheet{i + 1}.xml", Sheet(sheets[i]));

        return path;
    }

    private static void Put(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        var bytes = new UTF8Encoding(false).GetBytes(content);
        stream.Write(bytes, 0, bytes.Length);
    }

    private static string ContentTypes(int count)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        sb.Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
        sb.Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>");
        sb.Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
        sb.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
        sb.Append("<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
        for (var i = 1; i <= count; i++)
            sb.Append($"<Override PartName=\"/xl/worksheets/sheet{i}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
        sb.Append("</Types>");
        return sb.ToString();
    }

    private static string Rels() =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
        "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
        "</Relationships>";

    private static string Workbook(List<XlSheet> sheets)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        sb.Append("<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" ");
        sb.Append("xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">");
        sb.Append("<sheets>");
        for (var i = 0; i < sheets.Count; i++)
            sb.Append($"<sheet name=\"{Esc(sheets[i].Name)}\" sheetId=\"{i + 1}\" r:id=\"rId{i + 1}\"/>");
        sb.Append("</sheets></workbook>");
        return sb.ToString();
    }

    private static string WorkbookRels(int count)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        sb.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
        for (var i = 1; i <= count; i++)
            sb.Append($"<Relationship Id=\"rId{i}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{i}.xml\"/>");
        sb.Append($"<Relationship Id=\"rId{count + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
        sb.Append("</Relationships>");
        return sb.ToString();
    }

    private static string Styles() =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
        "<numFmts count=\"2\">" +
        "<numFmt numFmtId=\"164\" formatCode=\"#,##0.00\\ &quot;₽&quot;\"/>" +
        "<numFmt numFmtId=\"165\" formatCode=\"dd.mm.yyyy\"/>" +
        "</numFmts>" +
        "<fonts count=\"3\">" +
        "<font><sz val=\"11\"/><name val=\"Calibri\"/></font>" +
        "<font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font>" +
        "<font><b/><sz val=\"11\"/><color rgb=\"FFFFFFFF\"/><name val=\"Calibri\"/></font>" +
        "</fonts>" +
        "<fills count=\"3\">" +
        "<fill><patternFill patternType=\"none\"/></fill>" +
        "<fill><patternFill patternType=\"gray125\"/></fill>" +
        "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF1F5C4A\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
        "</fills>" +
        "<borders count=\"2\"><border/><border><bottom style=\"thin\"><color rgb=\"FFD5DBD7\"/></bottom></border></borders>" +
        "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
        "<cellXfs count=\"6\">" +
        "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
        "<xf numFmtId=\"165\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +
        "<xf numFmtId=\"164\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +
        "<xf numFmtId=\"0\" fontId=\"2\" fillId=\"2\" borderId=\"0\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\"/>" +
        "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/>" +
        "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyBorder=\"1\"/>" +
        "</cellXfs>" +
        "<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles>" +
        "</styleSheet>";

    private static string Sheet(XlSheet sheet)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        sb.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");

        sb.Append("<sheetViews><sheetView workbookViewId=\"0\"");
        if (sheet.Freeze) sb.Append("><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView>");
        else sb.Append("/>");
        sb.Append("</sheetViews>");

        if (sheet.Widths.Length > 0)
        {
            sb.Append("<cols>");
            for (var i = 0; i < sheet.Widths.Length; i++)
                sb.Append($"<col min=\"{i + 1}\" max=\"{i + 1}\" width=\"{sheet.Widths[i]}\" customWidth=\"1\"/>");
            sb.Append("</cols>");
        }

        sb.Append("<sheetData>");
        for (var r = 0; r < sheet.Rows.Count; r++)
        {
            sb.Append($"<row r=\"{r + 1}\">");
            var cells = sheet.Rows[r];
            for (var c = 0; c < cells.Length; c++)
            {
                var cell = cells[c];
                var reference = Col(c) + (r + 1).ToString(CultureInfo.InvariantCulture);
                switch (cell.Kind)
                {
                    case XlKind.Number:
                        sb.Append($"<c r=\"{reference}\"><v>{cell.Number.ToString(CultureInfo.InvariantCulture)}</v></c>");
                        break;
                    case XlKind.Money:
                        sb.Append($"<c r=\"{reference}\" s=\"2\"><v>{cell.Number.ToString(CultureInfo.InvariantCulture)}</v></c>");
                        break;
                    case XlKind.Date:
                        sb.Append($"<c r=\"{reference}\" s=\"1\"><v>{cell.Number.ToString(CultureInfo.InvariantCulture)}</v></c>");
                        break;
                    case XlKind.Head:
                        sb.Append($"<c r=\"{reference}\" s=\"3\" t=\"inlineStr\"><is><t>{Esc(cell.Text)}</t></is></c>");
                        break;
                    default:
                        if (cell.Text.Length == 0) break;
                        sb.Append($"<c r=\"{reference}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{Esc(cell.Text)}</t></is></c>");
                        break;
                }
            }
            sb.Append("</row>");
        }
        sb.Append("</sheetData>");

        if (!string.IsNullOrWhiteSpace(sheet.FilterRange))
            sb.Append($"<autoFilter ref=\"{sheet.FilterRange}\"/>");

        sb.Append("</worksheet>");
        return sb.ToString();
    }

    private static string Col(int index)
    {
        var name = "";
        var n = index;
        do
        {
            name = (char)('A' + n % 26) + name;
            n = n / 26 - 1;
        } while (n >= 0);
        return name;
    }

    private static string Esc(string text) =>
        text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
}
