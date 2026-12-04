using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace BK;

public sealed class Db : IDisposable
{
    public const int Version = 1;
    private readonly SqliteConnection _c;

    public Db(string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        _c = new SqliteConnection($"Data Source={path};Pooling=false");
        _c.Open();
        Exec("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON;");
        Migrate();
    }

    public void Exec(string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = _c.CreateCommand();
        cmd.CommandText = sql;
        Bind(cmd, args);
        cmd.ExecuteNonQuery();
    }

    public List<Dictionary<string, object?>> Query(string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = _c.CreateCommand();
        cmd.CommandText = sql;
        Bind(cmd, args);
        using var reader = cmd.ExecuteReader();
        var list = new List<Dictionary<string, object?>>();
        while (reader.Read())
        {
            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < reader.FieldCount; i++)
                row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            list.Add(row);
        }
        return list;
    }

    public long Num(string sql, params (string Name, object? Value)[] args)
    {
        var rows = Query(sql, args);
        if (rows.Count == 0) return 0;
        var value = rows[0].Values.FirstOrDefault();
        return value is null or DBNull ? 0 : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    public string Integrity()
    {
        try
        {
            var rows = Query("PRAGMA integrity_check;");
            return rows.Count == 0 ? "нет ответа" : rows[0].Values.First()?.ToString() ?? "?";
        }
        catch (Exception ex) { return "ошибка: " + ex.Message; }
    }

    public int SchemaVersion =>
        (int)Num("SELECT COALESCE((SELECT CAST(value AS INTEGER) FROM meta WHERE key='schema'),0);");

    private static void Bind(SqliteCommand cmd, (string Name, object? Value)[] args)
    {
        foreach (var (name, value) in args)
            cmd.Parameters.AddWithValue(name.StartsWith('$') ? name : "$" + name, value ?? DBNull.Value);
    }

    private void Migrate()
    {
        Exec("""
            CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS counterparty (
                id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE, inn TEXT, is_active INTEGER NOT NULL DEFAULT 1);
            CREATE TABLE IF NOT EXISTS invoice (
                id INTEGER PRIMARY KEY, number TEXT NOT NULL, inv_date TEXT, counterparty_id INTEGER,
                manager TEXT, amount_cents INTEGER, pay_cents INTEGER, debt_cents INTEGER,
                pay_status TEXT, comment TEXT, is_active INTEGER NOT NULL DEFAULT 1,
                src_file INTEGER, created_at TEXT NOT NULL, updated_at TEXT NOT NULL);
            CREATE UNIQUE INDEX IF NOT EXISTS ux_invoice ON invoice(number, IFNULL(inv_date,''));
            CREATE TABLE IF NOT EXISTS shipment (
                id INTEGER PRIMARY KEY, number TEXT NOT NULL, ship_date TEXT, buyer TEXT, state TEXT,
                amount_cents INTEGER, currency TEXT, src_file INTEGER, is_active INTEGER NOT NULL DEFAULT 1);
            CREATE INDEX IF NOT EXISTS ix_shipment ON shipment(number);
            CREATE TABLE IF NOT EXISTS extra_field (
                id INTEGER PRIMARY KEY, code TEXT NOT NULL UNIQUE, title TEXT NOT NULL, header TEXT NOT NULL,
                is_ratio INTEGER NOT NULL DEFAULT 0, sort INTEGER NOT NULL DEFAULT 0, is_active INTEGER NOT NULL DEFAULT 1);
            CREATE TABLE IF NOT EXISTS invoice_extra (
                id INTEGER PRIMARY KEY, invoice_id INTEGER NOT NULL, field_id INTEGER NOT NULL,
                amount_cents INTEGER, ratio REAL, updated_at TEXT NOT NULL,
                UNIQUE(invoice_id, field_id));
            CREATE TABLE IF NOT EXISTS audit (
                id INTEGER PRIMARY KEY, at TEXT NOT NULL, actor TEXT, entity TEXT, entity_id INTEGER,
                field TEXT, old_value TEXT, new_value TEXT);
            CREATE TABLE IF NOT EXISTS account (
                id INTEGER PRIMARY KEY, login TEXT NOT NULL UNIQUE, display TEXT, role TEXT,
                salt TEXT NOT NULL, hash TEXT NOT NULL, iter INTEGER NOT NULL,
                is_active INTEGER NOT NULL DEFAULT 1, created_at TEXT NOT NULL, last_login TEXT);
            CREATE TABLE IF NOT EXISTS manager (
                id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE, is_active INTEGER NOT NULL DEFAULT 1);
            CREATE TABLE IF NOT EXISTS import_file (
                id INTEGER PRIMARY KEY, kind TEXT NOT NULL, name TEXT NOT NULL, hash TEXT NOT NULL UNIQUE,
                size INTEGER, rows INTEGER, sheet TEXT, imported_at TEXT NOT NULL);
            """);

        Exec("INSERT INTO meta(key,value) VALUES('schema',$v) ON CONFLICT(key) DO UPDATE SET value=$v;",
            ("$v", Version.ToString(CultureInfo.InvariantCulture)));
        SeedExtras();
    }

    private void SeedExtras()
    {
        var sort = 0;
        foreach (var def in Extras.Seeds)
        {
            Exec("""
                INSERT INTO extra_field(code,title,header,is_ratio,sort,is_active) VALUES($c,$t,$h,$r,$s,1)
                ON CONFLICT(code) DO NOTHING;
                """, ("$c", def.Code), ("$t", def.Title), ("$h", def.Header),
                ("$r", def.IsRatio ? 1 : 0), ("$s", sort));
            sort += 10;
        }
    }

    public void Dispose() => _c.Dispose();
}

public sealed record ShipmentRow(
    string Number,
    string? Date,
    string Buyer,
    string State,
    long Cents,
    string Currency,
    string Author = "",
    string Comment = "");
public sealed record InvoiceRow(string Number, string? Date, string Client, string Manager, long Cents,
    long PayCents, long DebtCents, string Pay, string Comment, Dictionary<string, string> ExtraRaw);

public sealed class OneCResult
{
    public string Sheet { get; init; } = "";
    public List<ShipmentRow> Rows { get; init; } = new();
}

public sealed class RegResult
{
    public string Sheet { get; init; } = "";
    public List<InvoiceRow> Rows { get; init; } = new();
}

public sealed record ImportOutcome(bool Skipped, int Invoices, int Extras, string Message, int Id = 0);

public sealed class Storage
{
    private readonly Db _db;
    public Storage(Db db) => _db = db;

    public string Actor { get; set; } = Environment.UserName;
    private static string Now() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    public ImportOutcome SaveOneC(string path, OneCResult result)
    {
        var hash = TextNorm.Sha(path);
        if (_db.Num("SELECT COUNT(*) FROM import_file WHERE hash=$h;", ("$h", hash)) > 0)
            return new ImportOutcome(true, 0, 0, "этот файл 1С уже загружали");

        _db.Exec("INSERT INTO import_file(kind,name,hash,size,rows,sheet,imported_at) VALUES('1c',$n,$h,$s,$r,$sh,$at);",
            ("$n", Path.GetFileName(path)), ("$h", hash), ("$s", new FileInfo(path).Length),
            ("$r", result.Rows.Count), ("$sh", result.Sheet), ("$at", Now()));
        var fileId = _db.Num("SELECT id FROM import_file WHERE hash=$h;", ("$h", hash));

        foreach (var row in result.Rows)
            _db.Exec("""
                INSERT INTO shipment(number,ship_date,buyer,state,amount_cents,currency,src_file,is_active)
                VALUES($n,$d,$b,$st,$a,$c,$f,1);
                """, ("$n", row.Number), ("$d", row.Date), ("$b", row.Buyer), ("$st", row.State),
                ("$a", row.Cents), ("$c", row.Currency), ("$f", fileId));

        Audit("импорт", fileId, "1С", null, $"{result.Rows.Count} отгрузок, лист {result.Sheet}");
        return new ImportOutcome(false, 0, 0, $"1С: {result.Rows.Count} отгрузок", (int)fileId);
    }

    public ImportOutcome SaveRegistry(string path, RegResult result)
    {
        var hash = TextNorm.Sha(path);
        if (_db.Num("SELECT COUNT(*) FROM import_file WHERE hash=$h;", ("$h", hash)) > 0)
            return new ImportOutcome(true, 0, 0, "этот реестр уже загружен");

        _db.Exec("INSERT INTO import_file(kind,name,hash,size,rows,sheet,imported_at) VALUES('registry',$n,$h,$s,$r,$sh,$at);",
            ("$n", Path.GetFileName(path)), ("$h", hash), ("$s", new FileInfo(path).Length),
            ("$r", result.Rows.Count), ("$sh", result.Sheet), ("$at", Now()));
        var fileId = _db.Num("SELECT id FROM import_file WHERE hash=$h;", ("$h", hash));

        var fields = ExtraFields();
        var extraCount = 0;
        var created = 0;
        var updated = 0;
        var duplicates = 0;
        long duplicateCents = 0;

        foreach (var row in result.Rows)
        {
            var clientId = CounterpartyId(row.Client);
            var existing = _db.Num("""
                SELECT COALESCE((SELECT id FROM invoice WHERE number=$n AND IFNULL(inv_date,'')=IFNULL($d,'')),0);
                """, ("$n", row.Number), ("$d", row.Date));

            long invoiceId;
            if (existing == 0)
            {
                _db.Exec("""
                    INSERT INTO invoice(number,inv_date,counterparty_id,manager,amount_cents,pay_cents,debt_cents,
                        pay_status,comment,is_active,src_file,created_at,updated_at)
                    VALUES($n,$d,$cp,$mg,$a,$p,$debt,$ps,$cm,1,$f,$at,$at);
                    """, ("$n", row.Number), ("$d", row.Date), ("$cp", clientId), ("$mg", row.Manager),
                    ("$a", row.Cents), ("$p", row.PayCents), ("$debt", row.DebtCents), ("$ps", row.Pay),
                    ("$cm", row.Comment), ("$f", fileId), ("$at", Now()));
                invoiceId = _db.Num("SELECT id FROM invoice WHERE number=$n AND IFNULL(inv_date,'')=IFNULL($d,'');",
                    ("$n", row.Number), ("$d", row.Date));
                created++;
            }
            else
            {
                invoiceId = existing;
                var oldAmount = _db.Num("SELECT COALESCE(amount_cents,0) FROM invoice WHERE id=$i;", ("$i", existing));
                if (oldAmount == row.Cents)
                {
                    // в файле та же строка повторяется: считаем один раз, но помним, что дубль был
                    duplicates++;
                    duplicateCents += row.Cents;
                }
                else
                {
                    Audit("счёт", existing, "сумма", oldAmount.ToString(), row.Cents.ToString());
                }
                _db.Exec("""
                    UPDATE invoice SET amount_cents=$a, pay_cents=$p, debt_cents=$debt, pay_status=$ps,
                        manager=$mg, comment=$cm, counterparty_id=$cp, is_active=1, updated_at=$at
                    WHERE id=$i;
                    """, ("$a", row.Cents), ("$p", row.PayCents), ("$debt", row.DebtCents), ("$ps", row.Pay),
                    ("$mg", row.Manager), ("$cm", row.Comment), ("$cp", clientId), ("$at", Now()), ("$i", existing));
                updated++;
            }

            foreach (var field in fields)
            {
                if (!row.ExtraRaw.TryGetValue(field.Code, out var raw) || string.IsNullOrWhiteSpace(raw)) continue;
                if (field.IsRatio)
                {
                    if (!double.TryParse(raw.Replace('%', ' ').Replace(',', '.').Trim(),
                            NumberStyles.Float, CultureInfo.InvariantCulture, out var ratio)) continue;
                    _db.Exec("""
                        INSERT INTO invoice_extra(invoice_id,field_id,amount_cents,ratio,updated_at)
                        VALUES($i,$f,NULL,$r,$at)
                        ON CONFLICT(invoice_id,field_id) DO UPDATE SET ratio=$r, amount_cents=NULL, updated_at=$at;
                        """, ("$i", invoiceId), ("$f", field.Id), ("$r", ratio), ("$at", Now()));
                    extraCount++;
                }
                else
                {
                    if (!Money.Parse(raw, out var cents)) continue;
                    _db.Exec("""
                        INSERT INTO invoice_extra(invoice_id,field_id,amount_cents,ratio,updated_at)
                        VALUES($i,$f,$a,NULL,$at)
                        ON CONFLICT(invoice_id,field_id) DO UPDATE SET amount_cents=$a, ratio=NULL, updated_at=$at;
                        """, ("$i", invoiceId), ("$f", field.Id), ("$a", cents), ("$at", Now()));
                    extraCount++;
                }
            }
        }

        var dupNote = duplicates == 0
            ? ""
            : $", дублей в файле {duplicates} на {Money.Fmt(duplicateCents)} — не считаю дважды";

        Audit("импорт", (int)fileId, "реестр", null,
            $"{result.Rows.Count} строк на листе {result.Sheet}: новых {created}, обновлено {updated}, дублей {duplicates}");

        return new ImportOutcome(false, result.Rows.Count, extraCount,
            $"{result.Rows.Count} строк (новых {created}, обновлено {updated}{dupNote}), показателей {extraCount}", (int)fileId);
    }

    private long CounterpartyId(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return 0;
        var trimmed = name.Trim();
        _db.Exec("INSERT INTO counterparty(name,is_active) VALUES($n,1) ON CONFLICT(name) DO NOTHING;", ("$n", trimmed));
        return _db.Num("SELECT id FROM counterparty WHERE name=$n;", ("$n", trimmed));
    }

    public void Audit(string entity, long? entityId, string field, string? oldValue, string? newValue) =>
        _db.Exec("INSERT INTO audit(at,actor,entity,entity_id,field,old_value,new_value) VALUES($at,$a,$e,$i,$f,$o,$n);",
            ("$at", Now()), ("$a", Actor), ("$e", entity), ("$i", entityId), ("$f", field),
            ("$o", oldValue), ("$n", newValue));

    public sealed record FieldInfo(long Id, string Code, string Title, string Header, bool IsRatio, bool Active,
        long TotalCents, long Count);

    public List<FieldInfo> ExtraFields(bool onlyActive = false)
    {
        var rows = _db.Query("""
            SELECT f.id, f.code, f.title, f.header, f.is_ratio, f.is_active,
                   COALESCE((SELECT SUM(x.amount_cents) FROM invoice_extra x
                             WHERE x.field_id=f.id AND x.amount_cents IS NOT NULL),0) AS total,
                   COALESCE((SELECT COUNT(*) FROM invoice_extra x
                             WHERE x.field_id=f.id AND (x.amount_cents IS NOT NULL OR x.ratio IS NOT NULL)),0) AS cnt
            FROM extra_field f ORDER BY f.sort, f.id;
            """);
        return rows
            .Where(r => !onlyActive || Convert.ToInt64(r["is_active"]) == 1)
            .Select(r => new FieldInfo(Convert.ToInt64(r["id"]), (string)r["code"]!, (string)r["title"]!,
                (string)r["header"]!, Convert.ToInt64(r["is_ratio"]) == 1, Convert.ToInt64(r["is_active"]) == 1,
                Convert.ToInt64(r["total"]), Convert.ToInt64(r["cnt"])))
            .ToList();
    }

    public FieldInfo AddField(string title, string? header, bool isRatio)
    {
        var code = Extras.Slug(title);
        var baseCode = code;
        var n = 2;
        while (_db.Num("SELECT COUNT(*) FROM extra_field WHERE code=$c;", ("$c", code)) > 0)
            code = $"{baseCode}{n++}";

        var sort = _db.Num("SELECT COALESCE(MAX(sort),0)+10 FROM extra_field;");
        _db.Exec("""
            INSERT INTO extra_field(code,title,header,is_ratio,sort,is_active) VALUES($c,$t,$h,$r,$s,1);
            """, ("$c", code), ("$t", title.Trim()), ("$h", string.IsNullOrWhiteSpace(header) ? title.Trim() : header.Trim()),
            ("$r", isRatio ? 1 : 0), ("$s", sort));
        Audit("показатель", null, title.Trim(), null, isRatio ? "коэффициент" : "деньги");
        return ExtraFields().First(f => f.Code == code);
    }

    public void SetFieldActive(long id, bool active)
    {
        _db.Exec("UPDATE extra_field SET is_active=$a WHERE id=$i;", ("$a", active ? 1 : 0), ("$i", id));
        Audit("показатель", id, "вкл", active ? "нет" : "да", active ? "да" : "нет");
    }

    public sealed record ExtraCell(string Number, string? Date, string Client, long InvoiceCents,
        long? AmountCents, double? Ratio);

    public List<ExtraCell> ExtraCells(long fieldId, int? year, int limit = 300)
    {
        var rows = _db.Query("""
            SELECT i.number, i.inv_date, IFNULL(c.name,'') AS client, COALESCE(i.amount_cents,0) AS inv,
                   x.amount_cents, x.ratio
            FROM invoice_extra x JOIN invoice i ON i.id=x.invoice_id
            LEFT JOIN counterparty c ON c.id=i.counterparty_id
            WHERE x.field_id=$f AND i.is_active=1 AND ($y IS NULL OR substr(i.inv_date,1,4)=$y)
              AND (x.amount_cents IS NOT NULL OR x.ratio IS NOT NULL)
            ORDER BY i.inv_date DESC LIMIT $l;
            """, ("$f", fieldId), ("$y", year?.ToString(CultureInfo.InvariantCulture)), ("$l", limit));
        return rows.Select(r => new ExtraCell(
            (string)r["number"]!, r["inv_date"] as string, (string)r["client"]!,
            Convert.ToInt64(r["inv"]),
            r["amount_cents"] is null ? null : Convert.ToInt64(r["amount_cents"]),
            r["ratio"] is null ? null : Convert.ToDouble(r["ratio"]))).ToList();
    }

    public Dictionary<string, long> Totals(int? year)
    {
        var y = year?.ToString(CultureInfo.InvariantCulture);
        long Q(string sql) => _db.Num(sql, ("$y", y));
        return new Dictionary<string, long>
        {
            ["invoices"] = Q("SELECT COUNT(*) FROM invoice WHERE is_active=1 AND ($y IS NULL OR substr(inv_date,1,4)=$y);"),
            ["sum"] = Q("SELECT COALESCE(SUM(amount_cents),0) FROM invoice WHERE is_active=1 AND ($y IS NULL OR substr(inv_date,1,4)=$y);"),
            ["paid"] = Q("SELECT COALESCE(SUM(pay_cents),0) FROM invoice WHERE is_active=1 AND ($y IS NULL OR substr(inv_date,1,4)=$y);"),
            ["debt"] = Q("SELECT COALESCE(SUM(debt_cents),0) FROM invoice WHERE is_active=1 AND ($y IS NULL OR substr(inv_date,1,4)=$y);"),
            ["shipments"] = Q("SELECT COUNT(*) FROM shipment WHERE is_active=1;"),
            ["ship_sum"] = Q("SELECT COALESCE(SUM(amount_cents),0) FROM shipment WHERE is_active=1;"),
            ["clients"] = Q("SELECT COUNT(DISTINCT counterparty_id) FROM invoice WHERE is_active=1;"),
            ["managers"] = Q("SELECT COUNT(DISTINCT manager) FROM invoice WHERE is_active=1 AND IFNULL(TRIM(manager),'')<>'';")
        };
    }

    public List<int> Years() => _db.Query("""
            SELECT DISTINCT CAST(substr(inv_date,1,4) AS INTEGER) AS y FROM invoice
            WHERE is_active=1 AND inv_date IS NOT NULL ORDER BY y DESC;
            """).Select(r => Convert.ToInt32(r["y"])).ToList();

    // ---- справочник менеджеров -------------------------------------------------
    // Менеджер в счёте — это просто текст, но бухгалтеру нужен список, из которого
    // можно выбирать, иначе появляются «Иванов», «Иванов И.И.» и «иванов» — три
    // разных менеджера в отчёте.

    public List<string> Managers(bool onlyActive = true) => _db.Query("""
            SELECT name FROM manager WHERE ($a = 0 OR is_active = 1) ORDER BY name;
            """, ("$a", onlyActive ? 1 : 0)).Select(r => r["name"]?.ToString() ?? "").ToList();

    public void AddManager(string name)
    {
        var trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0) throw new ArgumentException("имя пустое");
        _db.Exec("INSERT INTO manager(name,is_active) VALUES($n,1) ON CONFLICT(name) DO UPDATE SET is_active=1;",
            ("$n", trimmed));
        Audit("менеджер", null, "создан", null, trimmed);
    }

    public void SetManagerActive(string name, bool active)
    {
        _db.Exec("UPDATE manager SET is_active=$a WHERE name=$n;", ("$a", active ? 1 : 0), ("$n", name));
        Audit("менеджер", null, active ? "возвращён" : "скрыт", name, null);
    }

    /// <summary>Первый запуск: подтягиваем в справочник имена, которые уже есть в счетах.</summary>
    public int SeedManagers()
    {
        if (_db.Num("SELECT COUNT(*) FROM manager;") > 0) return 0;
        var names = _db.Query("""
                SELECT DISTINCT TRIM(manager) AS m FROM invoice
                WHERE is_active=1 AND IFNULL(TRIM(manager),'')<>'' ORDER BY m;
                """).Select(r => r["m"]?.ToString() ?? "").Where(n => n.Length > 0).ToList();
        foreach (var name in names) _db.Exec("INSERT OR IGNORE INTO manager(name,is_active) VALUES($n,1);", ("$n", name));
        return names.Count;
    }

    // ---- компании ---------------------------------------------------------------

    public List<(string Name, bool Active, int Invoices)> Counterparties(bool onlyActive = true) =>
        _db.Query("""
            SELECT c.name, c.is_active,
                   (SELECT COUNT(*) FROM invoice i WHERE i.counterparty_id=c.id AND i.is_active=1) AS cnt
            FROM counterparty c WHERE ($a = 0 OR c.is_active = 1) ORDER BY c.name;
            """, ("$a", onlyActive ? 1 : 0))
        .Select(r => (r["name"]?.ToString() ?? "", Convert.ToInt64(r["is_active"]) == 1, Convert.ToInt32(r["cnt"])))
        .ToList();

    public void AddCounterparty(string name)
    {
        var trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0) throw new ArgumentException("название пустое");
        CounterpartyId(trimmed);
        Audit("компания", null, "создана", null, trimmed);
    }

    public void RenameCounterparty(string oldName, string newName)
    {
        var trimmed = (newName ?? "").Trim();
        if (trimmed.Length == 0) throw new ArgumentException("название пустое");
        _db.Exec("UPDATE counterparty SET name=$new WHERE name=$old;", ("$new", trimmed), ("$old", oldName));
        Audit("компания", null, "название", oldName, trimmed);
    }

    // ---- ручное добавление счёта ------------------------------------------------

    public long CreateInvoice(string number, string? date, string client, string manager,
        long amountCents, long payCents, long? debtCents, string payStatus, string comment)
    {
        number = (number ?? "").Trim();
        if (number.Length == 0) throw new ArgumentException("номер счёта пустой");
        if (amountCents < 0) throw new ArgumentException("сумма отрицательная");
        if (payCents < 0) throw new ArgumentException("оплата отрицательная");
        if (payCents > amountCents) throw new ArgumentException("оплата больше суммы счёта");

        var day = string.IsNullOrWhiteSpace(date) ? null : date!.Trim();
        if (_db.Num("SELECT COUNT(*) FROM invoice WHERE number=$n AND IFNULL(inv_date,'')=IFNULL($d,'');",
                ("$n", number), ("$d", day)) > 0)
            throw new ArgumentException($"счёт {number} от {day ?? "без даты"} уже есть — правьте существующий");

        var debt = debtCents ?? Math.Max(0, amountCents - payCents);
        if (debt < 0) throw new ArgumentException("долг отрицательный");

        var clientId = CounterpartyId(client);
        var now = Now();
        _db.Exec("""
            INSERT INTO invoice(number, inv_date, counterparty_id, manager, amount_cents, pay_cents, debt_cents,
                                pay_status, comment, is_active, src_file, created_at, updated_at)
            VALUES($n, $d, $c, $m, $a, $p, $dt, $s, $cm, 1, NULL, $now, $now);
            """,
            ("$n", number), ("$d", day), ("$c", clientId), ("$m", (manager ?? "").Trim()),
            ("$a", amountCents), ("$p", payCents), ("$dt", debt),
            ("$s", (payStatus ?? "").Trim()), ("$cm", (comment ?? "").Trim()), ("$now", now));

        var id = _db.Num("SELECT id FROM invoice WHERE number=$n AND IFNULL(inv_date,'')=IFNULL($d,'');",
            ("$n", number), ("$d", day));
        Audit("счёт", id, "создан вручную", null, $"{number} от {day} на {Money.Fmt(amountCents)}");
        return id;
    }

    public void SetInvoiceActive(long id, bool active, string? why = null)
    {
        _db.Exec("UPDATE invoice SET is_active=$a, updated_at=$t WHERE id=$id;",
            ("$a", active ? 1 : 0), ("$t", Now()), ("$id", id));
        Audit("счёт", id, active ? "возвращён" : "скрыт", null, why);
    }

    // ---- примечания -------------------------------------------------------------

    public sealed record NoteRow(long Id, string Number, string Date, string Client, string Manager, string Comment);

    public List<NoteRow> Notes(int? year, int limit = 500) => _db.Query("""
            SELECT i.id, IFNULL(i.number,'') AS number, IFNULL(i.inv_date,'') AS inv_date,
                   IFNULL(c.name,'') AS client, IFNULL(i.manager,'') AS manager, IFNULL(i.comment,'') AS comment
            FROM invoice i LEFT JOIN counterparty c ON c.id = i.counterparty_id
            WHERE i.is_active=1 AND IFNULL(TRIM(i.comment),'')<>''
              AND ($y IS NULL OR substr(i.inv_date,1,4)=$y)
            ORDER BY i.inv_date DESC LIMIT $l;
            """, ("$y", year?.ToString(CultureInfo.InvariantCulture)), ("$l", limit))
        .Select(r => new NoteRow(
            Convert.ToInt64(r["id"]),
            r["number"]?.ToString() ?? "",
            (r["inv_date"]?.ToString() ?? "").Length >= 10 ? r["inv_date"]!.ToString()![..10] : r["inv_date"]?.ToString() ?? "",
            r["client"]?.ToString() ?? "",
            r["manager"]?.ToString() ?? "",
            r["comment"]?.ToString() ?? ""))
        .ToList();

    public long NoteCount(int? year) =>
        _db.Num("""
            SELECT COUNT(*) FROM invoice WHERE is_active=1 AND IFNULL(TRIM(comment),'')<>''
              AND ($y IS NULL OR substr(inv_date,1,4)=$y);
            """, ("$y", year?.ToString(CultureInfo.InvariantCulture)));

    public long HiddenCount() => _db.Num("SELECT COUNT(*) FROM invoice WHERE is_active=0;");
}
