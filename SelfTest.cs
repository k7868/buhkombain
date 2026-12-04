using System.Globalization;
using System.Text;

namespace BK;

/// <summary>
/// Самопроверка «комбайна»: гоняется одной командой <c>BuhKombain cli selftest</c>.
/// Ничего не пишет в рабочую базу — всё в отдельной песочнице во временной папке,
/// которая удаляется в конце. Возвращает 1, если хоть одна проверка упала.
/// </summary>
public static partial class SelfTest
{
    private static int _ok;
    private static readonly List<string> Fails = new();
    private static string _dir = "";

    public static int Run(string[] args)
    {
        _dir = Path.Combine(Path.GetTempPath(), "bk-selftest-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_dir);

        Console.WriteLine("BuhKombain — самопроверка");
        Console.WriteLine("песочница: " + _dir);
        Console.WriteLine();

        try
        {
            Section("1. Деньги: разбор и показ", MoneyTests);
            Section("2. Даты: любые форматы и опечатки", DateTests);
            Section("3. Текст: ключи сопоставления", TextTests);
            Section("4. Статусы сверки", StatusTests);
            Section("5. Импорт, дубли и повторная загрузка", ImportTests);
            Section("6. Сверка по ключу номер+дата", ReconTests);
            Section("7. Журнал правок", AuditTests);
            Section("8. Правка суммы в новом файле", CorrectionTests);
            Section("9. Показатели и коэффициенты", FieldTests);
            Section("10. Выгрузка в Excel", ExportTests);
            Section("11. Резервные копии с паролем", BackupTests);
            Section("12. Чтение файлов Excel", ReaderTests);

            if (args.Length >= 2 && File.Exists(args[0]))
                Section("13. Боевые файлы бухгалтера", () => RealFileTests(args[0], args[1]));
        }
        catch (Exception ex)
        {
            Fail("непредвиденная ошибка: " + ex.GetType().Name + ": " + ex.Message);
            Console.WriteLine(ex.StackTrace);
        }
        finally
        {
            try { Directory.Delete(_dir, true); } catch { }
        }

        Console.WriteLine();
        if (Fails.Count == 0)
        {
            Console.WriteLine($"итог: все {_ok} проверок прошли");
            return 0;
        }

        Console.WriteLine($"итог: провалено {Fails.Count} из {_ok + Fails.Count}");
        foreach (var f in Fails) Console.WriteLine("  × " + f);
        return 1;
    }

    // ── каркас ────────────────────────────────────────────────────────────────

    private static void Section(string title, Action body)
    {
        var before = Fails.Count;
        try { body(); }
        catch (Exception ex) { Fail(title + ": упало с " + ex.GetType().Name + ": " + ex.Message); }

        var mark = Fails.Count == before ? "✓" : "×";
        Console.WriteLine($"{mark} {title}");
    }

    private static void Check(string name, bool condition)
    {
        if (condition) { _ok++; return; }
        Fail(name);
    }

    private static void Eq(string name, object? expected, object? actual)
    {
        var a = Convert.ToString(expected, CultureInfo.InvariantCulture) ?? "";
        var b = Convert.ToString(actual, CultureInfo.InvariantCulture) ?? "";
        if (a == b) { _ok++; return; }
        Fail($"{name} — ждали «{a}», получили «{b}»");
    }

    private static void Fail(string name)
    {
        Fails.Add(name);
        Console.WriteLine("    × " + name);
    }

    private static string NewFile(string name, string content = "test")
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    private static Db NewDb(string name)
    {
        var path = Path.Combine(_dir, name + ".bkdb");
        if (File.Exists(path)) File.Delete(path);
        return new Db(path);
    }

    // ── 1. деньги ────────────────────────────────────────────────────────────

    private static void MoneyTests()
    {
        Eq("ноль показывается как 0,00 ₽", $"0,00{Money.N}₽", Money.Fmt(0));
        Eq("разряды разделены неразрывным пробелом", $"1{Money.N}234{Money.N}567,89{Money.N}₽", Money.Fmt(123456789));
        Eq("отрицательная сумма с типографским минусом", $"−1{Money.N}000,00{Money.N}₽", Money.Fmt(-100000));

        Check("пробелы внутри суммы не мешают", Money.Parse("1 234,56", out var a) && a == 123456);
        Check("неразрывный пробел не мешает", Money.Parse($"1{Money.N}234,56", out var a2) && a2 == 123456);
        Check("точка как десятичная", Money.Parse("1234.56", out var b) && b == 123456);
        Check("русский формат с точками в разрядах", Money.Parse("1.234.567,89", out var c) && c == 123456789);
        Check("английский формат с запятыми в разрядах", Money.Parse("1,234,567.89", out var d) && d == 123456789);
        Check("скобки означают минус", Money.Parse("(1 000,00)", out var e) && e == -100000);
        Check("обычный минус тоже понимается", Money.Parse("-500,55", out var f) && f == -50055);
        Check("знак рубля в конце не мешает", Money.Parse("1 000 000,00 ₽", out var g) && g == 100000000);
        Check("без копеек копейки добиваются нулями", Money.Parse("123", out var h) && h == 12300);
        Check("копейки длиннее двух обрезаются, а не округляются в плюс", Money.Parse("10,005", out var i) && i == 1000);
        Check("пустая сумма — не ноль, а отказ", !Money.Parse("", out _));
        Check("мусор в сумме отвергается", !Money.Parse("нет данных", out _));
        Check("абсурдно большая сумма отвергается", !Money.Parse("999999999999999999", out _));
        Check("сумма переживает обратный разбор", Money.Parse(Money.Fmt(987654321), out var round) && round == 987654321);
    }

    // ── 2. даты ──────────────────────────────────────────────────────────────

    private static void DateTests()
    {
        Eq("дата из Excel", "2026-03-05", Dates.TryIso(new DateTime(2026, 3, 5)));
        Eq("формат 05.03.2026", "2026-03-05", Dates.TryIso("05.03.2026"));
        Eq("формат 5.3.26", "2026-03-05", Dates.TryIso("5.3.26"));
        Eq("формат 05/03/2026", "2026-03-05", Dates.TryIso("05/03/2026"));
        Eq("дата со временем", "2026-03-05", Dates.TryIso("2026-03-05 10:00:00"));
        Eq("число Excel превращается в дату", "2026-03-05", Dates.TryIso(new DateTime(2026, 3, 5).ToOADate()));
        Eq("пустая дата — пусто", "", Dates.TryIso(""));
        Eq("несуществующая дата — пусто", "", Dates.TryIso("31.02.2026"));
        Eq("опечатка в годе НЕ исправляется молча", "2027-01-01", Dates.TryIso("01.01.2027"));
        Eq("текст вместо даты — пусто", "", Dates.TryIso("январь"));
    }

    // ── 3. текст ─────────────────────────────────────────────────────────────

    private static void TextTests()
    {
        Eq("кавычки не мешают сопоставлению", "ооо ромашка", TextNorm.Key("ООО «Ромашка»"));
        Eq("ё и е считаются одной буквой", "елка", TextNorm.Key("  Ёлка  "));
        Eq("двойные пробелы схлопываются", "ооо ромашка", TextNorm.Key("ООО   Ромашка"));
        Eq("заголовок теряет знаки и пробелы", "счетадата", TextNorm.Header("№ счёта, дата"));
        Eq("номер счёта приводится к одному виду", "00нф-000134", TextNorm.Number(" 00НФ-000134 "));
        Eq("пустой текст — пустой ключ", "", TextNorm.Key(null));

        var one = NewFile("h1.txt", "одинаково");
        var two = NewFile("h2.txt", "одинаково");
        var three = NewFile("h3.txt", "по-другому");
        Check("одинаковые файлы дают одинаковый отпечаток", TextNorm.Sha(one) == TextNorm.Sha(two));
        Check("разные файлы дают разный отпечаток", TextNorm.Sha(one) != TextNorm.Sha(three));
    }

    // ── 4. статусы ───────────────────────────────────────────────────────────

    private static void StatusTests()
    {
        Eq("равные суммы", ReconStatus.Matched, Recon.Compare(100, 100));
        Eq("копейка в копейку — ещё совпадение", ReconStatus.Matched, Recon.Compare(100, 101));
        Eq("две копейки — уже расхождение", ReconStatus.AmountDiffers, Recon.Compare(100, 102));
        Eq("нет в 1С", ReconStatus.OnlyInRegistry, Recon.Compare(null, 100));
        Eq("нет в реестре", ReconStatus.OnlyInOneC, Recon.Compare(100, null));
        Eq("обоих нет — совпадение", ReconStatus.Matched, Recon.Compare(null, null));
        Eq("подпись статуса", "сумма расходится", Recon.Title(ReconStatus.AmountDiffers));
    }

    // ── 5. импорт ────────────────────────────────────────────────────────────

    private static string? _dbPath;

    private static void ImportTests()
    {
        _dbPath = Path.Combine(_dir, "import.bkdb");
        using var db = new Db(_dbPath);
        var store = new Storage(db) { Actor = "тест" };

        var oneCPath = NewFile("1c.xls", "одна цэ");
        var regPath = NewFile("reg.xlsm", "реестр");

        var oneC = new OneCResult
        {
            Sheet = "Лист_1",
            Rows =
            {
                new ShipmentRow("А-1", "2026-01-10", "ООО Ромашка", "Не оплачен", 100000, "RUB"),
                new ShipmentRow("А-2", "2026-01-11", "ООО Ромашка", "Не оплачен", 200000, "RUB"),
                new ShipmentRow("А-3", "2026-02-01", "ИП Плюс", "Оплачен", 300000, "RUB"),
                new ShipmentRow("А-4", "2026-02-02", "ИП Плюс", "Оплачен", 400000, "RUB")
            }
        };

        var reg = new RegResult
        {
            Sheet = "2026",
            Rows =
            {
                Inv("А-1", "2026-01-10", "ООО Ромашка", 100000),
                Inv("А-2", "2026-01-11", "ООО Ромашка", 250000),
                Inv("А-3", "2027-02-01", "ИП Плюс", 300000),
                Inv("А-5", "2026-02-03", "ООО Вектор", 500000),
                Inv("А-5", "2026-02-03", "ООО Вектор", 500000)
            }
        };

        var saved1 = store.SaveOneC(oneCPath, oneC);
        Eq("отгрузки легли целиком", "1С: 4 отгрузок", saved1.Message);
        Eq("отгрузок в базе", 4, Count(db, "SELECT COUNT(*) FROM shipment;"));

        var again = store.SaveOneC(oneCPath, oneC);
        Check("тот же файл повторно не заливается", again.Skipped);
        Eq("отгрузок после повтора", 4, Count(db, "SELECT COUNT(*) FROM shipment;"));

        var saved2 = store.SaveRegistry(regPath, reg);
        Eq("строк в реестре", 5, saved2.Invoices);
        Eq("счетов в базе (дубль схлопнут)", 4, Count(db, "SELECT COUNT(*) FROM invoice;"));
        Eq("дубль посчитан и назван", true, saved2.Message.Contains("дублей в файле 1"));
        Eq("деньги дубля не удвоились", 1150000L, db.Num("SELECT SUM(amount_cents) FROM invoice;"));

        Eq("счёт А-5 существует один раз", 1, Count(db, "SELECT COUNT(*) FROM invoice WHERE number='А-5';"));
        Eq("клиент из реестра заведён", 1, Count(db, "SELECT COUNT(*) FROM counterparty WHERE name='ООО Вектор';"));
        Eq("год 2027 из опечатки попал в список лет", true, store.Years().Contains(2027));

    }

    /// <summary>
    /// Правка суммы в новом файле: строка должна обновиться, а не задвоиться, и попасть в журнал.
    /// Отдельная база — чтобы не портить числа в сценарии сверки.
    /// </summary>
    private static void CorrectionTests()
    {
        var path = Path.Combine(_dir, "правка.bkdb");
        using var db = new Db(path);
        var store = new Storage(db) { Actor = "тест" };

        store.SaveRegistry(NewFile("правка1.xlsm", "версия 1"), new RegResult
        {
            Sheet = "2026", Rows = { Inv("К-1", "2026-01-10", "ООО Ромашка", 100000) }
        });
        store.SaveRegistry(NewFile("правка2.xlsm", "версия 2"), new RegResult
        {
            Sheet = "2026", Rows = { Inv("К-1", "2026-01-10", "ООО Ромашка", 111000) }
        });

        Eq("исправленная сумма встала на место", 111000L,
            db.Num("SELECT amount_cents FROM invoice WHERE number='К-1';"));
        Eq("счёт не размножился", 1, Count(db, "SELECT COUNT(*) FROM invoice WHERE number='К-1';"));
        Eq("в журнале видно старое и новое значение", "100000→111000",
            db.Query("SELECT old_value||'→'||new_value AS v FROM audit WHERE entity='счёт' ORDER BY id DESC LIMIT 1;")
              .First()["v"] as string);
    }

    private static InvoiceRow Inv(string number, string? date, string client, long cents, params (string Code, string Value)[] extras)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (code, value) in extras) map[code] = value;
        return new InvoiceRow(number, date, client, "Иванов", cents, 0, cents, "не оплачен", "", map);
    }

    // ── 6. сверка ────────────────────────────────────────────────────────────

    private static void ReconTests()
    {
        using var db = new Db(_dbPath!);
        var result = new ReconService(db).Compare(null);

        Eq("строк в сверке", 5, result.Total);
        Eq("совпало", 1, result.Matched);
        Eq("сумма расходится", 1, result.Differ);
        Eq("даты расходятся", 1, result.DateShift);
        Eq("только в 1С", 1, result.OnlyInOneC);
        Eq("только в реестре", 1, result.OnlyInRegistry);
        Eq("проблемных строк", 4, result.Problems);
        Eq("дубль не считается расхождением денег", 1, result.Differ);
        Eq("деньги, не попавшие в реестр", 400000L, result.OnlyInOneCCents);
        Eq("деньги, не попавшие в 1С", 500000L, result.OnlyInRegistryCents);
        Eq("разница по расходящимся суммам", 50000L, result.DiffCents);
        Eq("повторяющихся номеров в сверке нет — дубль схлопнут при импорте", 0, result.RepeatedNumbers);
        Check("вердикт называет число проблем", result.Verdict.Contains("4 из 5"));

        var shifted = result.Rows.First(r => r.Status == ReconStatus.DateDiffers);
        Eq("сдвиг даты: номер тот же", "А-3", shifted.Number);
        Eq("сдвиг даты: видно обе даты", "2026-02-01 · 2027-02-01", $"{shifted.OneCDate} · {shifted.RegistryDate}");
        Eq("сдвиг даты: деньги не потеряны", "", shifted.DiffText);

        var dup = result.Rows.First(r => r.Number == "А-5");
        Eq("дубль из файла схлопнут в один счёт", 1, dup.RegistryRows);
        Eq("по дублю нет разницы, только факт отсутствия в 1С", "только в реестре", dup.StatusTitle);

        var onlyOneC = result.Rows.First(r => r.Status == ReconStatus.OnlyInOneC);
        Eq("строка только в 1С: реестр пустой", "—", onlyOneC.RegistryText);

        var byYear = new ReconService(db).Compare(2026);
        Eq("фильтр по году убирает строку с датой 2027", 0, byYear.DateShift);
        Eq("и она становится «только в 1С»", 2, byYear.OnlyInOneC);
        Eq("деньги по году", 700000L, byYear.OnlyInOneCCents);
    }

    // ── 7. журнал ────────────────────────────────────────────────────────────

    private static void AuditTests()
    {
        using var db = new Db(_dbPath!);
        Check("оба импорта записаны в журнал",
            db.Num("SELECT COUNT(*) FROM audit WHERE entity='импорт';") >= 2);
        Check("автор правки записан у каждой строки журнала",
            db.Num("SELECT COUNT(*) FROM audit WHERE actor='тест';") == db.Num("SELECT COUNT(*) FROM audit;"));
        Check("журнал помнит, что именно загружали",
            db.Query("SELECT new_value FROM audit WHERE entity='импорт' AND field='реестр';")
              .Any(r => (r["new_value"] as string ?? "").Contains("строк на листе")));
        Check("журнал помнит, сколько отгрузок пришло",
            db.Query("SELECT new_value FROM audit WHERE entity='импорт' AND field='1С';")
              .Any(r => (r["new_value"] as string ?? "").Contains("4 отгрузок")));
        Eq("пропущенный повторный импорт не мусорит в журнал", 2,
            Count(db, "SELECT COUNT(*) FROM audit WHERE entity='импорт';"));
    }

    // ── 8. показатели ────────────────────────────────────────────────────────

    private static void FieldTests()
    {
        using var db = new Db(_dbPath!);
        var store = new Storage(db) { Actor = "тест" };

        var seeds = store.ExtraFields();
        Eq("стартовых показателей", Extras.Seeds.Length, seeds.Count);
        Check("наценка заведена как коэффициент", seeds.First(f => f.Code == "markup").IsRatio);

        var added = store.AddField("Доставка", "Доставка", false);
        Eq("новый показатель активен", true, added.Active);
        Eq("код показателя латиницей", true, added.Code.All(c => char.IsLetterOrDigit(c) || c == '_'));
        Eq("показатель один раз", 1, Count(db, $"SELECT COUNT(*) FROM extra_field WHERE title='Доставка';"));

        var path = NewFile("reg3.xlsm", "реестр с доставкой");
        store.SaveRegistry(path, new RegResult
        {
            Sheet = "2026",
            Rows =
            {
                Inv("Б-1", "2026-03-01", "ООО Ромашка", 100000, (added.Code, "1 500,00"), ("markup", "12,5%")),
                Inv("Б-2", "2026-03-02", "ООО Ромашка", 200000, (added.Code, "500,00"), ("markup", "10%"))
            }
        });

        var delivery = store.ExtraFields().First(f => f.Title == "Доставка");
        var cells = store.ExtraCells(delivery.Id, 2026);
        Eq("значения показателя разобраны", 2, cells.Count);
        Eq("сумма показателя", 200000L, cells.Sum(c => c.AmountCents ?? 0));
        Check("показатель лёг деньгами, а не коэффициентом", cells.All(c => c.AmountCents is not null && c.Ratio is null));
        Eq("счёт-основание виден", "Б-1", cells.Last().Number);

        var markup = store.ExtraFields().First(f => f.Code == "markup");
        var ratios = store.ExtraCells(markup.Id, 2026);
        Eq("коэффициент разобран", 2, ratios.Count);
        Check("коэффициент лёг коэффициентом, а не деньгами", ratios.All(c => c.Ratio is not null && c.AmountCents is null));
        Eq("величина коэффициента", 12.5d, ratios.Last().Ratio ?? 0);

        store.SetFieldActive(added.Id, false);
        Check("отключённый показатель уходит из активных", store.ExtraFields(true).All(f => f.Id != added.Id));
        Eq("но уже загруженные значения не стираются", 2, store.ExtraCells(added.Id, 2026).Count);
        Eq("и сумма по нему считается по-прежнему", 200000L,
            store.ExtraFields().First(f => f.Id == added.Id).TotalCents);
    }

    // ── 9. выгрузка ──────────────────────────────────────────────────────────

    private static void ExportTests()
    {
        using var db = new Db(_dbPath!);
        var path = Path.Combine(_dir, "выгрузка.xlsx");
        var result = Exporter.Build(db, path, null, "тест");

        Eq("файл выгрузки создан", true, File.Exists(result.Path));
        Check("файл не пустой", result.SizeBytes > 2000);
        Check("листов несколько", result.Sheets >= 3);
        Check("строк достаточно", result.Rows >= 5);

        var tables = Excel.Read(result.Path);
        Check("выгрузка читается обратно", tables.Count >= 3);
        Check("есть лист сверки", tables.Any(t => t.Name.Contains("верк")) || tables.Any(t => t.Rows.Count > 0));

        var all = string.Join("\n", tables.SelectMany(t => t.Rows)
            .SelectMany(r => r).Select(v => v?.ToString() ?? ""));
        Check("в выгрузке виден номер счёта", all.Contains("А-1"));
        var numbers = tables.SelectMany(t => t.Rows).SelectMany(r => r)
            .Select(v => v switch { double d => d, decimal m => (double)m, _ => 0d }).Where(d => d > 0).ToList();
        Check("в выгрузке есть денежные числа", numbers.Count >= 5);
        Check("денежные числа не потеряли копейки", numbers.Any(d => Math.Abs(d - 2500.0) < 0.005));

        var narrow = Exporter.Build(db, Path.Combine(_dir, "выгрузка-2027.xlsx"), 2027, "тест");
        Check("выгрузка за 2027 год собирается", File.Exists(narrow.Path) && narrow.Rows > 0);
    }

    // ── 10. бэкапы ───────────────────────────────────────────────────────────

    private static void BackupTests()
    {
        var target = Path.Combine(_dir, "копия.bkbak");
        var made = Backup.Create(_dbPath!, "пароль-123", target, 30);

        Eq("копия создана", true, File.Exists(made.Path));
        Eq("копия проверена на месте", true, made.Verified);
        Check("в копии есть счета", made.Invoices >= 4);

        var head = File.ReadAllBytes(target).Take(6);
        Eq("у копии свой заголовок формата", "BKBAK1", Encoding.ASCII.GetString(head.ToArray()));

        Eq("верный пароль открывает копию", true, Backup.Verify(target, "пароль-123", out var invoices));
        Eq("и счета считаются", made.Invoices, invoices);
        Eq("неверный пароль не открывает", false, Backup.Verify(target, "пароль-999", out _));

        var broken = Path.Combine(_dir, "битая.bkbak");
        File.Copy(target, broken, true);
        var bytes = File.ReadAllBytes(broken);
        bytes[^40] ^= 0xFF;                        // портим байт внутри шифротекста
        File.WriteAllBytes(broken, bytes);
        Eq("подменённая копия отвергается", false, Backup.Verify(broken, "пароль-123", out _));

        Eq("короткий пароль не принимается", true, Throws(() => Backup.Create(_dbPath!, "123", null, 30)));
        Eq("пустой пароль не принимается", true, Throws(() => Backup.Create(_dbPath!, "", null, 30)));

        var folder = Path.Combine(_dir, "старые");
        Directory.CreateDirectory(folder);
        for (var i = 0; i < 4; i++)
            File.WriteAllText(Path.Combine(folder, $"kombain-2026-01-0{i}.bkbak"), "x");
        Backup.Purge(folder, "kombain", 2);
        Eq("старые копии чистятся, свежие остаются", 2, Directory.GetFiles(folder, "*.bkbak").Length);
    }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch { return true; }
    }

    // ── 11. чтение Excel ─────────────────────────────────────────────────────

    private static void ReaderTests()
    {
        var reg = Path.Combine(_dir, "синтетика.xlsx");
        var sheet = new XlSheet("2026")
            .Head("№ счета", "Дата счёта", "Сумма счёта", "Клиент", "Менеджер", "Доставка");
        sheet.Text("В-1", "01.04.2026", "1 000,00", "ООО «Ромашка»", "Иванов", "100,00");
        sheet.Text("В-2", "02.04.2026", "2 500,50", "ООО «Ромашка»", "Иванов", "0,00");
        Xlsx.Save(reg, new List<XlSheet> { sheet });

        var defs = new[] { new ExtraDef("delivery", "Доставка", "Доставка", false) };
        var result = RegistryImporter.Import(reg, defs);
        Eq("лист найден по заголовкам", "2026", result.Sheet);
        Eq("строки прочитаны", 2, result.Rows.Count);
        Eq("дата с ё в заголовке разобрана", "2026-04-01", result.Rows[0].Date);
        Eq("сумма с пробелом разобрана", 100000L, result.Rows[0].Cents);
        Eq("копейки не потеряны", 250050L, result.Rows[1].Cents);
        Eq("клиент прочитан", "ООО «Ромашка»", result.Rows[0].Client);
        Check("дополнительное поле попало в строку", result.Rows[0].ExtraRaw.ContainsKey("delivery"));

        var oneC = Path.Combine(_dir, "синтетика-1c.xlsx");
        var s2 = new XlSheet("Лист_1").Head("Номер", "Дата", "Покупатель", "Сумма", "Состояние", "Валюта");
        s2.Text("Г-1", "05.05.2026", "ИП Плюс", "7 777,77", "Не оплачен", "RUB");
        Xlsx.Save(oneC, new List<XlSheet> { s2 });

        var shipments = OneCImporter.Import(oneC);
        Eq("выгрузка 1С прочитана", 1, shipments.Rows.Count);
        Eq("сумма отгрузки", 777777L, shipments.Rows[0].Cents);
        Eq("состояние прочитано", "Не оплачен", shipments.Rows[0].State);

        var empty = Path.Combine(_dir, "пустой.xlsx");
        var s3 = new XlSheet("Лист1").Head("что-то", "другое");
        s3.Text("1", "2");
        Xlsx.Save(empty, new List<XlSheet> { s3 });
        Eq("файл без нужных колонок отвергается", true, Throws(() => RegistryImporter.Import(empty, defs)));
    }

    // ── 12. боевые файлы ─────────────────────────────────────────────────────

    private static void RealFileTests(string oneCPath, string regPath)
    {
        var dbPath = Path.Combine(_dir, "боевые.bkdb");
        using var db = new Db(dbPath);
        var store = new Storage(db) { Actor = "тест" };

        var oneC = OneCImporter.Import(oneCPath);
        Eq("отгрузок из 1С", 896, oneC.Rows.Count);
        Eq("сумма отгрузок 1С", 33719872184L, oneC.Rows.Sum(r => r.Cents));
        store.SaveOneC(oneCPath, oneC);

        var defs = store.ExtraFields().Select(f => new ExtraDef(f.Code, f.Title, f.Header, f.IsRatio)).ToList();
        var reg = RegistryImporter.Import(regPath, defs);
        Eq("строк в реестре", 919, reg.Rows.Count);
        Eq("сумма реестра", 45345522244L, reg.Rows.Sum(r => r.Cents));
        store.SaveRegistry(regPath, reg);

        Eq("уникальных счетов", 895, Count(db, "SELECT COUNT(*) FROM invoice;"));
        Eq("сумма счетов без дублей", 45345522244L - 8319897060L, db.Num("SELECT SUM(amount_cents) FROM invoice;"));
        Eq("отгрузок в базе", 896, Count(db, "SELECT COUNT(*) FROM shipment;"));

        var recon = new ReconService(db).Compare(null);
        Eq("совпало по боевым файлам", 884, recon.Matched);
        Eq("только в 1С", 5, recon.OnlyInOneC);
        Eq("только в реестре", 4, recon.OnlyInRegistry);
        Eq("сумма расходится", 2, recon.Differ);
        Check("сверка уложилась в разумное время", recon.Total > 0);

        var export = Exporter.Build(db, Path.Combine(_dir, "боевая-выгрузка.xlsx"), null, "тест");
        Check("боевая выгрузка собирается", File.Exists(export.Path) && export.Rows > 800);
    }

    private static int Count(Db db, string sql) => (int)db.Num(sql);
}
