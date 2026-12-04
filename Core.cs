using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace BK;

public static class Money
{
    public const string N = "\u00A0";

    public static string Fmt(long cents)
    {
        var sign = cents < 0 ? "\u2212" : "";
        var abs = Math.Abs(cents);
        var rub = (abs / 100).ToString("N0", CultureInfo.InvariantCulture).Replace(",", N).Replace(" ", N);
        return $"{sign}{rub},{(abs % 100).ToString("00", CultureInfo.InvariantCulture)}{N}₽";
    }

    public static bool Parse(string? raw, out long cents)
    {
        cents = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var t = raw.Trim()
            .Replace("\u20bd", "").Replace("\u0440\u0443\u0431", "").Replace("\u00a0", "")
            .Replace(" ", "").Replace("\t", "").Replace("\u2009", "");

        var neg = false;
        if (t.StartsWith('(') && t.EndsWith(')')) { neg = true; t = t[1..^1]; }
        if (t.StartsWith('\u2212') || t.StartsWith('-')) { neg = true; t = t[1..]; }

        var dots = t.Count(c => c == '.');
        var commas = t.Count(c => c == ',');

        string whole, frac;
        if (commas > 0 && dots > 0)
        {
            // последний по позиции разделитель — десятичный
            var lastComma = t.LastIndexOf(',');
            var lastDot = t.LastIndexOf('.');
            if (lastComma > lastDot) { whole = t.Replace(".", "")[..^0]; frac = ""; var i = whole.LastIndexOf(','); frac = whole[(i + 1)..]; whole = whole[..i]; }
            else { var clean = t.Replace(",", ""); var i = clean.LastIndexOf('.'); whole = clean[..i]; frac = clean[(i + 1)..]; }
        }
        else if (commas == 1) { var i = t.IndexOf(','); whole = t[..i]; frac = t[(i + 1)..]; }
        else if (commas > 1) { whole = t.Replace(",", ""); frac = ""; }
        else if (dots == 1) { var i = t.IndexOf('.'); whole = t[..i]; frac = t[(i + 1)..]; }
        else if (dots > 1) { whole = t.Replace(".", ""); frac = ""; }
        else { whole = t; frac = ""; }

        whole = whole.Trim();
        if (whole.Length == 0 || whole == "-") whole = "0";
        if (!long.TryParse(whole, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var rub)) return false;

        frac = new string(frac.Where(char.IsDigit).ToArray());
        if (frac.Length > 2) frac = frac[..2];
        frac = frac.PadRight(2, '0');
        var kop = int.TryParse(frac, NumberStyles.Integer, CultureInfo.InvariantCulture, out var k) ? k : 0;

        cents = rub * 100 + Math.Sign(rub < 0 ? -1 : 1) * kop;
        if (neg) cents = -Math.Abs(cents);

        // защита от мусора: больше 10 триллионов рублей в реестре не бывает
        if (Math.Abs(cents) > 1_000_000_000_000_000) { cents = 0; return false; }
        return true;
    }
}

public static class Dates
{
    private static readonly string[] Formats =
    {
        "dd.MM.yyyy", "d.M.yyyy", "dd.MM.yy", "d.M.yy", "yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss", "dd/MM/yyyy"
    };

    public static string? TryIso(object? raw)
    {
        switch (raw)
        {
            case null: return null;
            case DateTime dt: return dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            case double d when d is > 20000 and < 80000:
                return DateTime.FromOADate(d).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        var text = raw.ToString()?.Trim();
        if (string.IsNullOrWhiteSpace(text)) return null;
        var head = text.Split(' ', 'T')[0];
        foreach (var f in Formats)
            if (DateTime.TryParseExact(head, f, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt2))
                return dt2.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return DateTime.TryParse(head, CultureInfo.GetCultureInfo("ru-RU"), DateTimeStyles.None, out var dt3)
            ? dt3.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : null;
    }
}

public static class TextNorm
{
    public static string Key(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw.Trim().ToLowerInvariant())
        {
            if (ch is '«' or '»' or '"' or '\'' or '`') continue;
            if (char.IsWhiteSpace(ch)) { if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' '); continue; }
            sb.Append(ch == 'ё' ? 'е' : ch);
        }
        return sb.ToString().Trim();
    }

    public static string Header(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw.Trim().ToLowerInvariant())
            if (char.IsLetterOrDigit(ch)) sb.Append(ch == 'ё' ? 'е' : ch);
        return sb.ToString();
    }

    public static string Number(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? "" : raw.Trim().Replace(" ", "").ToLowerInvariant();

    public static string Sha(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}

public enum ReconStatus { Matched, AmountDiffers, DateDiffers, OnlyInOneC, OnlyInRegistry }

public static class Recon
{
    public const long Tolerance = 1;

    public static ReconStatus Compare(long? a, long? b, long tol = Tolerance)
    {
        if (a is null && b is null) return ReconStatus.Matched;
        if (a is null) return ReconStatus.OnlyInRegistry;
        if (b is null) return ReconStatus.OnlyInOneC;
        return Math.Abs(a.Value - b.Value) <= tol ? ReconStatus.Matched : ReconStatus.AmountDiffers;
    }

    public static string Title(ReconStatus s) => s switch
    {
        ReconStatus.Matched => "совпало",
        ReconStatus.AmountDiffers => "сумма расходится",
        ReconStatus.DateDiffers => "даты расходятся",
        ReconStatus.OnlyInOneC => "только в 1С",
        _ => "только в реестре"
    };
}

public sealed record ExtraDef(string Code, string Title, string Header, bool IsRatio);

public static class Extras
{
    public static readonly ExtraDef[] Seeds =
    {
        new("termostrans", "Счета Термотранс", "Счета Термотранс", false),
        new("other_suppliers", "Счета др. постав.", "Счета др. постав.", false),
        new("valovka", "Валовка", "Валовка", false),
        new("candy", "Конфеты", "Конф", false),
        new("markup", "Наценка", "Наценка", true)
    };

    private static readonly Dictionary<char, string> Map = new()
    {
        ['а']="a",['б']="b",['в']="v",['г']="g",['д']="d",['е']="e",['ж']="zh",['з']="z",['и']="i",['й']="y",
        ['к']="k",['л']="l",['м']="m",['н']="n",['о']="o",['п']="p",['р']="r",['с']="s",['т']="t",['у']="u",
        ['ф']="f",['х']="h",['ц']="c",['ч']="ch",['ш']="sh",['щ']="sch",['ъ']="",['ы']="y",['ь']="",['э']="e",
        ['ю']="yu",['я']="ya",['ё']="e"
    };

    public static string Slug(string title)
    {
        var sb = new StringBuilder();
        foreach (var ch in (title ?? "").Trim().ToLowerInvariant())
        {
            if (ch is >= 'a' and <= 'z' or >= '0' and <= '9') sb.Append(ch);
            else if (Map.TryGetValue(ch, out var l)) sb.Append(l);
            else if (char.IsWhiteSpace(ch) || ch is '-' or '_' or '.' or ',')
            {
                if (sb.Length > 0 && sb[^1] != '_') sb.Append('_');
            }
        }
        var code = sb.ToString().Trim('_');
        return code.Length == 0 ? "field" : code;
    }
}
