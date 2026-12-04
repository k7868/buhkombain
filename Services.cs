namespace BK;

public sealed class ReconRow
{
    public string Number { get; init; } = "";
    public string? OneCDate { get; init; }
    public string? RegistryDate { get; init; }
    public string Counterparty { get; init; } = "";
    public string? OneCState { get; init; }
    public string? PayStatus { get; init; }
    public long? OneCCents { get; init; }
    public long? RegistryCents { get; init; }
    public ReconStatus Status { get; init; }
    public int RegistryRows { get; init; }
    public int OneCRows { get; init; }
    public bool RegistryDuplicate { get; init; }

    public long DiffCents => (RegistryCents ?? 0) - (OneCCents ?? 0);
    public string StatusTitle => RegistryDuplicate && Status == ReconStatus.OnlyInRegistry
        ? "дубль в реестре"
        : Recon.Title(Status);
    public string OneCText => OneCCents is null ? "—" : Money.Fmt(OneCCents.Value);
    public string RegistryText => RegistryCents is null ? "—" : Money.Fmt(RegistryCents.Value);
    // пустая разница не занимает колонку: «+0,00 ₽» только путает
    public string DiffText => Status == ReconStatus.Matched || DiffCents == 0 ? "" :
        (DiffCents > 0 ? "+" : "\u2212") + Money.Fmt(Math.Abs(DiffCents));
    public string DateText => RegistryDate ?? OneCDate ?? "";
    public string Note => OneCRows > 1 && RegistryRows > 1 ? "номер повторяется в обоих файлах"
        : RegistryRows > 1 ? $"в реестре {RegistryRows} строки с этим номером"
        : OneCRows > 1 ? $"в 1С {OneCRows} строки с этим номером"
        : "";
}

public sealed class ReconResult
{
    public List<ReconRow> Rows { get; init; } = new();
    public long OnlyInOneCCents { get; init; }
    public long OnlyInRegistryCents { get; init; }
    public long DiffCents { get; init; }

    public int Matched => Rows.Count(r => r.Status == ReconStatus.Matched);
    public int Differ => Rows.Count(r => r.Status == ReconStatus.AmountDiffers);
    public int DateShift => Rows.Count(r => r.Status == ReconStatus.DateDiffers);
    public int RegistryDuplicates => Rows.Count(r => r.RegistryDuplicate);
    public int OnlyInOneC => Rows.Count(r => r.Status == ReconStatus.OnlyInOneC);
    public int OnlyInRegistry => Rows.Count(r => r.Status == ReconStatus.OnlyInRegistry);
    public int Problems => Differ + DateShift + OnlyInOneC + OnlyInRegistry;
    public int Total => Rows.Count;
    public string Verdict => Total == 0 ? "сравнивать нечего" :
        Problems == 0 ? "расхождений нет" : $"{Problems} из {Total} строк требуют внимания";
    public List<ReconRow> ProblemRows() => Rows.Where(r => r.Status != ReconStatus.Matched).ToList();
    public int RepeatedNumbers => Rows.Count(r => r.RegistryRows > 1 || r.OneCRows > 1);
}

public sealed class ReconService
{
    private readonly Db _db;
    public ReconService(Db db) => _db = db;

    private sealed class Side
    {
        public long Cents;
        public string? Date;
        public string Text = "";
        public string Pay = "";
        public string Display = "";   // номер как его напечатал человек, без приведения к нижнему регистру
        public int Rows;
    }

    private static string Key(string number, string? date) => number + "|" + (date ?? "");

    public ReconResult Compare(int? year)
    {
        var oneC = new Dictionary<string, Side>(StringComparer.Ordinal);
        foreach (var row in _db.Query("""
            SELECT number, ship_date, IFNULL(state,'') AS state, COALESCE(amount_cents,0) AS amt
            FROM shipment WHERE is_active = 1 AND number IS NOT NULL;
            """))
        {
            var n = TextNorm.Number(row["number"] as string);
            if (n.Length == 0) continue;
            var d = row["ship_date"] as string;
            var k = Key(n, d);
            if (oneC.TryGetValue(k, out var side))
            {
                side.Cents += Convert.ToInt64(row["amt"]);
                side.Rows++;
            }
            else
            {
                oneC[k] = new Side
                {
                    Cents = Convert.ToInt64(row["amt"]), Date = d, Rows = 1,
                    Text = row["state"] as string ?? "",
                    Display = (row["number"] as string ?? "").Trim()
                };
            }
        }

        var reg = new Dictionary<string, Side>(StringComparer.Ordinal);
        foreach (var row in _db.Query("""
            SELECT i.number, i.inv_date, IFNULL(c.name,'') AS client, IFNULL(i.pay_status,'') AS pay,
                   COALESCE(i.amount_cents,0) AS amt
            FROM invoice i LEFT JOIN counterparty c ON c.id = i.counterparty_id
            WHERE i.is_active = 1 AND i.number IS NOT NULL
              AND ($y IS NULL OR substr(i.inv_date,1,4) = $y);
            """, ("$y", year?.ToString())))
        {
            var n = TextNorm.Number(row["number"] as string);
            if (n.Length == 0) continue;
            var d = row["inv_date"] as string;
            var k = Key(n, d);
            if (reg.TryGetValue(k, out var side))
            {
                side.Cents += Convert.ToInt64(row["amt"]);
                side.Rows++;
            }
            else
            {
                reg[k] = new Side
                {
                    Cents = Convert.ToInt64(row["amt"]), Date = d, Rows = 1,
                    Text = row["client"] as string ?? "", Pay = row["pay"] as string ?? "",
                    Display = (row["number"] as string ?? "").Trim()
                };
            }
        }

        var rows = new List<ReconRow>();
        long onlyOneC = 0, onlyReg = 0, diff = 0;

        var leftOneC = new List<string>();
        var leftReg = new List<string>();

        foreach (var k in oneC.Keys.Union(reg.Keys).OrderBy(x => x, StringComparer.Ordinal))
        {
            var has1 = oneC.TryGetValue(k, out var a);
            var has2 = reg.TryGetValue(k, out var b);
            if (!has1 || !has2) continue;

            long? a1 = a!.Cents;
            long? b1 = b!.Cents;
            var status = Recon.Compare(a1, b1);
            if (status == ReconStatus.AmountDiffers) diff += Math.Abs((b1 ?? 0) - (a1 ?? 0));

            rows.Add(new ReconRow
            {
                Number = Show(a, b),
                OneCDate = a.Date,
                RegistryDate = b.Date,
                Counterparty = b.Text,
                OneCState = a.Text,
                PayStatus = b.Pay,
                OneCCents = a1,
                RegistryCents = b1,
                Status = status,
                RegistryRows = b.Rows,
                OneCRows = a.Rows
            });
        }

        foreach (var k in oneC.Keys) if (!reg.ContainsKey(k)) leftOneC.Add(k);
        foreach (var k in reg.Keys) if (!oneC.ContainsKey(k)) leftReg.Add(k);

        // номер есть с обеих сторон, но даты разные — это не «пропало», это сдвиг даты
        foreach (var k in leftOneC.ToList())
        {
            var n = NumberOf(k);
            var match = leftReg.FirstOrDefault(x => NumberOf(x) == n);
            if (match is null) continue;

            var a = oneC[k];
            var b = reg[match];
            var status = Recon.Compare(a.Cents, b.Cents);
            if (status == ReconStatus.AmountDiffers) diff += Math.Abs(b.Cents - a.Cents);

            rows.Add(new ReconRow
            {
                Number = Show(a, b),
                OneCDate = a.Date,
                RegistryDate = b.Date,
                Counterparty = b.Text,
                OneCState = a.Text,
                PayStatus = b.Pay,
                OneCCents = a.Cents,
                RegistryCents = b.Cents,
                Status = ReconStatus.DateDiffers,
                RegistryRows = b.Rows,
                OneCRows = a.Rows
            });
            leftOneC.Remove(k);
            leftReg.Remove(match);
        }

        foreach (var k in leftOneC)
        {
            var a = oneC[k];
            onlyOneC += a.Cents;
            rows.Add(new ReconRow
            {
                Number = Show(a, null), OneCDate = a.Date, Counterparty = "",
                OneCState = a.Text, OneCCents = a.Cents, Status = ReconStatus.OnlyInOneC,
                OneCRows = a.Rows
            });
        }

        foreach (var k in leftReg)
        {
            var b = reg[k];
            var n = NumberOf(k);
            var twin = reg.Any(p => p.Key != k && NumberOf(p.Key) == n && p.Value.Cents == b.Cents);
            onlyReg += b.Cents;
            rows.Add(new ReconRow
            {
                Number = Show(null, b), RegistryDate = b.Date, Counterparty = b.Text,
                PayStatus = b.Pay, RegistryCents = b.Cents, Status = ReconStatus.OnlyInRegistry,
                RegistryRows = b.Rows, RegistryDuplicate = twin
            });
        }

        return new ReconResult
        {
            Rows = rows.OrderBy(r => r.Number, StringComparer.Ordinal).ToList(),
            OnlyInOneCCents = onlyOneC,
            OnlyInRegistryCents = onlyReg,
            DiffCents = diff
        };
    }

    /// <summary>
    /// Номер для показа человеку: берём так, как он напечатан в файле, а не в нижнем регистре.
    /// В нижнем регистре номер живёт только в ключе сопоставления.
    /// </summary>
    private static string Show(Side? a, Side? b) =>
        !string.IsNullOrWhiteSpace(a?.Display) ? a!.Display
        : !string.IsNullOrWhiteSpace(b?.Display) ? b!.Display
        : "";

    private static string NumberOf(string key)
    {
        var at = key.IndexOf('|');
        return at < 0 ? key : key[..at];
    }
}

public sealed class ReportLine
{
    public string Title { get; init; } = "";
    public long Count { get; init; }
    public long SumCents { get; init; }
    public long DebtCents { get; init; }
    public double Share { get; init; }
    public string CountText => Count.ToString();
    public string SumText => Money.Fmt(SumCents);
    public string DebtText => Money.Fmt(DebtCents);
    public string ShareText => (Share * 100).ToString("0.0") + " %";
}

public sealed class MonthLine
{
    public int Month { get; init; }
    public long SumCents { get; init; }
    public long PaidCents { get; init; }
    public long DebtCents { get; init; }
    public string MonthTitle => new[] { "янв", "фев", "мар", "апр", "май", "июн", "июл", "авг", "сен", "окт", "ноя", "дек" }[Month - 1];
    public string SumText => Money.Fmt(SumCents);
    public string PaidText => Money.Fmt(PaidCents);
    public string DebtText => Money.Fmt(DebtCents);
}

public sealed class YearLine
{
    public int Year { get; init; }
    public long Count { get; init; }
    public long SumCents { get; init; }
    public long DebtCents { get; init; }
    public string CountText => Count.ToString();
    public string SumText => Money.Fmt(SumCents);
    public string DebtText => Money.Fmt(DebtCents);
    public long AverageCents => Count == 0 ? 0 : SumCents / Count;
    public string AverageText => Count == 0 ? "—" : Money.Fmt(SumCents / Count);
}

public sealed class ReportService
{
    private readonly Db _db;
    public ReportService(Db db) => _db = db;
    private static string? Y(int? year) => year?.ToString();

    public List<ReportLine> ByManager(int? year) =>
        Group("""
            SELECT CASE WHEN IFNULL(TRIM(manager),'') = '' THEN '(не указан)' ELSE manager END AS grp,
                   COUNT(*) AS c, COALESCE(SUM(amount_cents),0) AS s, COALESCE(SUM(debt_cents),0) AS d
            FROM invoice WHERE is_active = 1 AND ($y IS NULL OR substr(inv_date,1,4) = $y)
            GROUP BY grp ORDER BY s DESC;
            """, year);

    public List<ReportLine> ByPayStatus(int? year) =>
        Group("""
            SELECT CASE WHEN IFNULL(TRIM(pay_status),'') = '' THEN '(не заполнено)' ELSE pay_status END AS grp,
                   COUNT(*) AS c, COALESCE(SUM(amount_cents),0) AS s, COALESCE(SUM(debt_cents),0) AS d
            FROM invoice WHERE is_active = 1 AND ($y IS NULL OR substr(inv_date,1,4) = $y)
            GROUP BY grp ORDER BY s DESC;
            """, year);

    public List<ReportLine> TopDebtors(int limit, int? year) =>
        Group("""
            SELECT IFNULL(c.name,'(без клиента)') AS grp, COUNT(*) AS c,
                   COALESCE(SUM(i.amount_cents),0) AS s, COALESCE(SUM(i.debt_cents),0) AS d
            FROM invoice i LEFT JOIN counterparty c ON c.id = i.counterparty_id
            WHERE i.is_active = 1 AND COALESCE(i.debt_cents,0) > 0
              AND ($y IS NULL OR substr(i.inv_date,1,4) = $y)
            GROUP BY grp ORDER BY d DESC LIMIT $l;
            """, year, limit);

    private List<ReportLine> Group(string sql, int? year, int limit = 200)
    {
        var rows = _db.Query(sql, ("$y", Y(year)), ("$l", limit));
        var total = rows.Sum(r => Convert.ToInt64(r["s"]));
        return rows.Select(r => new ReportLine
        {
            Title = r["grp"]?.ToString() ?? "",
            Count = Convert.ToInt64(r["c"]),
            SumCents = Convert.ToInt64(r["s"]),
            DebtCents = Convert.ToInt64(r["d"]),
            Share = total == 0 ? 0 : (double)Convert.ToInt64(r["s"]) / total
        }).ToList();
    }

    public List<MonthLine> Monthly(int year)
    {
        var data = new Dictionary<int, (long S, long P, long D)>();
        foreach (var r in _db.Query("""
            SELECT CAST(substr(inv_date,6,2) AS INTEGER) AS m, COALESCE(SUM(amount_cents),0) AS s,
                   COALESCE(SUM(pay_cents),0) AS p, COALESCE(SUM(debt_cents),0) AS d
            FROM invoice WHERE is_active = 1 AND substr(inv_date,1,4) = $y GROUP BY m;
            """, ("$y", year.ToString())))
            data[Convert.ToInt32(r["m"])] = (Convert.ToInt64(r["s"]), Convert.ToInt64(r["p"]), Convert.ToInt64(r["d"]));

        var result = new List<MonthLine>(12);
        for (var m = 1; m <= 12; m++)
        {
            var v = data.TryGetValue(m, out var f) ? f : (0L, 0L, 0L);
            result.Add(new MonthLine { Month = m, SumCents = v.Item1, PaidCents = v.Item2, DebtCents = v.Item3 });
        }
        return result;
    }

    public List<YearLine> ByYear() =>
        _db.Query("""
            SELECT CAST(substr(inv_date,1,4) AS INTEGER) AS y, COUNT(*) AS c,
                   COALESCE(SUM(amount_cents),0) AS s, COALESCE(SUM(debt_cents),0) AS d
            FROM invoice WHERE is_active = 1 AND inv_date IS NOT NULL GROUP BY y ORDER BY y;
            """).Select(r => new YearLine
        {
            Year = Convert.ToInt32(r["y"]),
            Count = Convert.ToInt64(r["c"]),
            SumCents = Convert.ToInt64(r["s"]),
            DebtCents = Convert.ToInt64(r["d"])
        }).ToList();
}
