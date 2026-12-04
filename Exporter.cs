using System.Globalization;

namespace BK;

public sealed class ExportResult
{
    public string Path { get; init; } = "";
    public int Sheets { get; init; }
    public int Rows { get; init; }
    public long SizeBytes { get; init; }
}

public static class Exporter
{
    public static ExportResult Build(Db db, string path, int? year, string author)
    {
        var store = new Storage(db);
        var reports = new ReportService(db);
        var recon = new ReconService(db).Compare(year);

        var sheets = new List<XlSheet>
        {
            RegistrySheet(db, store, year),
            ReconSheet(recon),
            ManagersSheet(reports, year),
            MonthsSheet(reports, year),
            FieldsSheet(db, year),
            YearsSheet(reports)
        };

        Xlsx.Save(path, sheets);

        return new ExportResult
        {
            Path = path,
            Sheets = sheets.Count,
            Rows = sheets.Sum(s => s.Rows.Count),
            SizeBytes = File.Exists(path) ? new FileInfo(path).Length : 0
        };
    }

    private static double Serial(string? iso)
    {
        if (string.IsNullOrWhiteSpace(iso)) return 0;
        return DateTime.TryParseExact(iso[..Math.Min(10, iso.Length)], "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date.ToOADate()
            : 0;
    }

    private static XlSheet RegistrySheet(Db db, Storage store, int? year)
    {
        var sheet = new XlSheet("Реестр")
        {
            Widths = new[] { 14, 11, 32, 15, 15, 12, 14, 22, 26 },
            FilterRange = "A1:I1"
        };

        var fields = store.ExtraFields().Where(f => f.Active && !f.IsRatio).ToList();
        var head = new List<string> { "№ счёта", "дата", "клиент", "сумма счёта", "оплата", "статус", "долг", "менеджер", "примечание" };
        head.AddRange(fields.Select(f => f.Title));
        sheet.Head(head.ToArray());

        var rows = db.Query("""
            SELECT i.id, i.number, i.inv_date, IFNULL(c.name,'') AS client, COALESCE(i.amount_cents,0) AS amt,
                   COALESCE(i.pay_cents,0) AS pay, IFNULL(i.pay_status,'') AS pay_status,
                   COALESCE(i.debt_cents,0) AS debt, IFNULL(i.manager,'') AS manager, IFNULL(i.comment,'') AS comment
            FROM invoice i LEFT JOIN counterparty c ON c.id = i.counterparty_id
            WHERE i.is_active = 1 AND ($y IS NULL OR substr(i.inv_date,1,4) = $y)
            ORDER BY i.inv_date, i.number;
            """, ("$y", year?.ToString()));

        var extras = new Dictionary<(long Invoice, long Field), long>();
        foreach (var row in db.Query("""
            SELECT x.invoice_id, x.field_id, COALESCE(x.amount_cents,0) AS amt FROM invoice_extra x
            JOIN invoice i ON i.id = x.invoice_id
            WHERE x.amount_cents IS NOT NULL AND i.is_active = 1
              AND ($y IS NULL OR substr(i.inv_date,1,4) = $y);
            """, ("$y", year?.ToString())))
            extras[(Convert.ToInt64(row["invoice_id"]), Convert.ToInt64(row["field_id"]))] = Convert.ToInt64(row["amt"]);

        foreach (var row in rows)
        {
            var id = Convert.ToInt64(row["id"]);
            var cells = new List<XlCell>
            {
                new(row["number"]?.ToString() ?? "", XlKind.Text),
                new("", XlKind.Date, Serial(row["inv_date"]?.ToString())),
                new(row["client"]?.ToString() ?? "", XlKind.Text),
                new("", XlKind.Money, Convert.ToInt64(row["amt"]) / 100.0),
                new("", XlKind.Money, Convert.ToInt64(row["pay"]) / 100.0),
                new(row["pay_status"]?.ToString() ?? "", XlKind.Text),
                new("", XlKind.Money, Convert.ToInt64(row["debt"]) / 100.0),
                new(row["manager"]?.ToString() ?? "", XlKind.Text),
                new(row["comment"]?.ToString() ?? "", XlKind.Text)
            };

            foreach (var field in fields)
            {
                var value = extras.GetValueOrDefault((id, field.Id));
                cells.Add(value == 0
                    ? new XlCell("", XlKind.Text)
                    : new XlCell("", XlKind.Money, value / 100.0));
            }

            sheet.Row(cells.ToArray());
        }

        sheet.FilterRange = $"A1:{Col(head.Count)}{Math.Max(1, sheet.Rows.Count)}";
        return sheet;
    }

    private static XlSheet ReconSheet(ReconResult recon)
    {
        var sheet = new XlSheet("Сверка") { Widths = new[] { 14, 12, 32, 15, 15, 15, 30 } };
        sheet.Head("№ счёта", "дата реестра", "клиент", "в 1С", "в реестре", "разница", "статус");

        foreach (var row in recon.Rows)
        {
            sheet.Row(
                new XlCell(row.Number, XlKind.Text),
                new XlCell("", XlKind.Date, Serial(row.DateText)),
                new XlCell(row.Counterparty, XlKind.Text),
                new XlCell("", XlKind.Money, (row.OneCCents ?? 0) / 100.0),
                new XlCell("", XlKind.Money, (row.RegistryCents ?? 0) / 100.0),
                new XlCell("", XlKind.Money, row.DiffCents / 100.0),
                new XlCell(row.StatusTitle + (string.IsNullOrEmpty(row.Note) ? "" : " · " + row.Note), XlKind.Text));
        }

        sheet.FilterRange = $"A1:G{Math.Max(1, sheet.Rows.Count)}";
        return sheet;
    }

    private static XlSheet ManagersSheet(ReportService reports, int? year)
    {
        var sheet = new XlSheet("Менеджеры") { Widths = new[] { 32, 10, 16, 16, 10 } };
        sheet.Head("менеджер", "счетов", "сумма", "долг", "доля");

        foreach (var line in reports.ByManager(year))
            sheet.Row(
                new XlCell(line.Title, XlKind.Text),
                new XlCell("", XlKind.Number, Convert.ToDouble(line.Count)),
                new XlCell("", XlKind.Money, line.SumCents / 100.0),
                new XlCell("", XlKind.Money, line.DebtCents / 100.0),
                new XlCell("", XlKind.Number, Math.Round(line.Share * 100, 1)));

        return sheet;
    }

    private static XlSheet MonthsSheet(ReportService reports, int? year)
    {
        var sheet = new XlSheet("Месяцы") { Widths = new[] { 16, 18, 18, 18 } };
        sheet.Head("месяц", "сумма", "оплачено", "долг");

        var actual = year ?? DateTime.Now.Year;
        foreach (var line in reports.Monthly(actual))
            sheet.Row(
                new XlCell(line.MonthTitle, XlKind.Text),
                new XlCell("", XlKind.Money, line.SumCents / 100.0),
                new XlCell("", XlKind.Money, line.PaidCents / 100.0),
                new XlCell("", XlKind.Money, line.DebtCents / 100.0));

        return sheet;
    }

    private static XlSheet FieldsSheet(Db db, int? year)
    {
        var sheet = new XlSheet("Показатели") { Widths = new[] { 30, 12, 16, 10 } };
        sheet.Head("показатель", "тип", "итого", "счетов");

        foreach (var row in db.Query("""
            SELECT f.title, f.is_ratio,
                   COALESCE(SUM(CASE WHEN i.is_active = 1 THEN x.amount_cents ELSE 0 END),0) AS total,
                   COUNT(CASE WHEN i.is_active = 1 AND x.amount_cents IS NOT NULL THEN 1 END) AS cnt
            FROM extra_field f
            LEFT JOIN invoice_extra x ON x.field_id = f.id
            LEFT JOIN invoice i ON i.id = x.invoice_id AND ($y IS NULL OR substr(i.inv_date,1,4) = $y)
            WHERE f.is_active = 1
            GROUP BY f.id ORDER BY f.sort, f.id;
            """, ("$y", year?.ToString())))
        {
            var isRatio = Convert.ToInt64(row["is_ratio"]) == 1;
            sheet.Row(
                new XlCell(row["title"]?.ToString() ?? "", XlKind.Text),
                new XlCell(isRatio ? "коэффициент" : "деньги", XlKind.Text),
                new XlCell("", XlKind.Money, Convert.ToInt64(row["total"]) / 100.0),
                new XlCell("", XlKind.Number, Convert.ToDouble(Convert.ToInt64(row["cnt"]))));
        }

        return sheet;
    }

    private static XlSheet YearsSheet(ReportService reports)
    {
        var sheet = new XlSheet("Годы") { Widths = new[] { 10, 12, 18, 18, 18 } };
        sheet.Head("год", "счетов", "сумма", "долг", "средний счёт");

        foreach (var line in reports.ByYear())
            sheet.Row(
                new XlCell(line.Year.ToString(CultureInfo.InvariantCulture), XlKind.Text),
                new XlCell("", XlKind.Number, Convert.ToDouble(line.Count)),
                new XlCell("", XlKind.Money, line.SumCents / 100.0),
                new XlCell("", XlKind.Money, line.DebtCents / 100.0),
                new XlCell("", XlKind.Money, line.AverageCents / 100.0));

        return sheet;
    }

    private static string Col(int count)
    {
        var name = "";
        var n = count - 1;
        do
        {
            name = (char)('A' + n % 26) + name;
            n = n / 26 - 1;
        } while (n >= 0);
        return name;
    }
}
