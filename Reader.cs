using System.Text;
using ExcelDataReader;

namespace BK;

public sealed class Sheet
{
    public string Name { get; set; } = "";
    public List<object?[]> Rows { get; } = new();
    public int Width => Rows.Count == 0 ? 0 : Rows.Max(r => r.Length);
    public object? Cell(int r, int c) => r < Rows.Count && c < Rows[r].Length ? Rows[r][c] : null;
    public bool IsEmpty => Rows.Count == 0;
}

public static class Excel
{
    static Excel() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static List<Sheet> Read(string path)
    {
        var tables = new List<Sheet>();
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = ExcelReaderFactory.CreateReader(stream,
            new ExcelReaderConfiguration { FallbackEncoding = Encoding.GetEncoding(1251) });
        do
        {
            var table = new Sheet { Name = string.IsNullOrWhiteSpace(reader.Name) ? $"Лист{tables.Count + 1}" : reader.Name! };
            while (reader.Read())
            {
                var row = new object?[reader.FieldCount];
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    try { row[i] = reader.GetValue(i); } catch { row[i] = null; }
                }
                table.Rows.Add(row);
            }
            tables.Add(table);
        } while (reader.NextResult());
        return tables;
    }
}

public sealed class ColumnMap
{
    private readonly Dictionary<string, int> _byHeader = new(StringComparer.Ordinal);
    public int HeaderRow { get; private set; } = -1;

    public static ColumnMap? Find(Sheet table, IReadOnlyCollection<string> wanted, int maxScan = 25)
    {
        var map = new ColumnMap();
        var bestScore = 0;
        var bestRow = -1;

        for (var r = 0; r < Math.Min(maxScan, table.Rows.Count); r++)
        {
            var local = new Dictionary<string, int>(StringComparer.Ordinal);
            var width = table.Rows[r].Length;
            for (var c = 0; c < width; c++)
            {
                var key = TextNorm.Header(table.Rows[r][c]?.ToString());
                if (key.Length == 0) continue;
                local.TryAdd(key, c);
            }
            var score = local.Count(k => wanted.Contains(k.Key));
            if (score > bestScore) { bestScore = score; bestRow = r; map._byHeader.Clear(); foreach (var kv in local) map._byHeader[kv.Key] = kv.Value; }
        }

        if (bestRow < 0 || bestScore == 0) return null;
        map.HeaderRow = bestRow;
        return map;
    }

    public int Index(params string[] keys)
    {
        foreach (var k in keys)
            if (_byHeader.TryGetValue(TextNorm.Header(k), out var i)) return i;
        return -1;
    }

    public string HeaderAt(int index) => _byHeader.FirstOrDefault(kv => kv.Value == index).Key ?? "";

    public IEnumerable<(string Key, int Index)> All() => _byHeader.Select(kv => (kv.Key, kv.Value));
}
