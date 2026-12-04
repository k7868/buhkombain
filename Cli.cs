namespace BK;

public static class Cli
{
    public static int Run(string[] args)
    {
        try
        {
            var command = args.Length > 0 ? args[0] : "help";
            var options = Parse(args.Skip(1).ToArray());
            var db = new Db(options.GetValueOrDefault("db", Folders.DbPath));
            var store = new Storage(db) { Actor = options.GetValueOrDefault("actor", Environment.UserName) };

            switch (command)
            {
                case "import-1c":
                {
                    var path = Require(options, "file");
                    var result = OneCImporter.Import(path);
                    var saved = store.SaveOneC(path, result);
                    Console.WriteLine(saved.Skipped ? "пропуск: " + saved.Message : "готово: " + saved.Message);
                    Console.WriteLine($"лист: {result.Sheet}, сумма: {Money.Fmt(result.Rows.Sum(r => r.Cents))}");
                    return 0;
                }
                case "import-reg":
                {
                    var path = Require(options, "file");
                    var defs = store.ExtraFields().Select(f => new ExtraDef(f.Code, f.Title, f.Header, f.IsRatio)).ToList();
                    var result = RegistryImporter.Import(path, defs);
                    var saved = store.SaveRegistry(path, result);
                    Console.WriteLine(saved.Skipped ? "пропуск: " + saved.Message : "готово: " + saved.Message);
                    Console.WriteLine($"лист: {result.Sheet}, сумма: {Money.Fmt(result.Rows.Sum(r => r.Cents))}");
                    return 0;
                }
                case "recon":
                {
                    var year = options.TryGetValue("year", out var yText) && int.TryParse(yText, out var y) ? y : (int?)null;
                    var recon = new ReconService(db).Compare(year);
                    Console.WriteLine($"строк: {recon.Total}, совпало: {recon.Matched}, сумма расходится: {recon.Differ}, " +
                                      $"только в 1С: {recon.OnlyInOneC}, только в реестре: {recon.OnlyInRegistry}");
                    Console.WriteLine($"не попало в реестр: {Money.Fmt(recon.OnlyInOneCCents)}, " +
                                      $"не попало в 1С: {Money.Fmt(recon.OnlyInRegistryCents)}");
                    foreach (var row in recon.ProblemRows().Take(8))
                        Console.WriteLine($"  {row.Number} · {row.Counterparty} · 1С {row.OneCText} · реестр {row.RegistryText} · {row.StatusTitle}");
                    return 0;
                }
                case "stats":
                {
                    var totals = store.Totals(null);
                    foreach (var (key, value) in totals)
                        Console.WriteLine($"{key,-12} {(key.Contains("sum") || key is "sum" or "debt" or "paid" ? Money.Fmt(value) : value.ToString())}");
                    Console.WriteLine("годы: " + string.Join(", ", store.Years()));
                    Console.WriteLine("показатели: " + string.Join(", ",
                        store.ExtraFields().Select(f => f.IsRatio
                            ? $"{f.Title}=коэффициент ({f.Count})"
                            : $"{f.Title}={Money.Fmt(f.TotalCents)} ({f.Count})")));
                    return 0;
                }
                case "anonym":
                {
                    var file = Require(options, "file");
                    var outPath = options.GetValueOrDefault("out")
                        ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file))!, "обезличено-" + Path.GetFileName(file));
                    var report = FileAnonymizer.Run(file, outPath, new AnonymOptions
                    {
                        Names = !options.ContainsKey("no-names"),
                        Numbers = !options.ContainsKey("no-numbers"),
                        Contacts = !options.ContainsKey("no-contacts"),
                        Comments = !options.ContainsKey("no-comments")
                    });
                    Console.WriteLine(report.Summary);
                    Console.WriteLine("что заменено: " + report.KindsText);
                    Console.WriteLine("формат сохранён: " + (report.FormatPreserved ? "да" : "нет — " + report.Note));
                    return 0;
                }
                case "refpeek":
                {
                    var info = RegistryMerge.Describe(Require(options, "ref"));
                    Console.WriteLine($"лист {info.Sheet}, таблица «{info.Name}» {info.Reference}, " +
                                      $"шапка строка {info.HeaderRow}, итоговых строк {info.TotalsRows}");
                    Console.WriteLine("колонки: " + string.Join(" | ", info.Columns));
                    return 0;
                }
                case "1c":
                {
                    var file = Require(options, "file");
                    var registry = Require(options, "ref");
                    var outPath = options.GetValueOrDefault("out")
                        ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(registry))!,
                            Path.GetFileNameWithoutExtension(registry) + "-с-1с" + Path.GetExtension(registry));

                    var report = RegistryMerge.Run(registry, file, outPath, dry: options.ContainsKey("dry"));
                    Console.WriteLine(report.Summary);
                    foreach (var note in report.Notes) Console.WriteLine("  " + note);
                    if (!options.ContainsKey("dry")) Console.WriteLine("книга: " + report.Output);
                    return 0;
                }
                case "update":
                {
                    var repo = options.GetValueOrDefault("repo") ?? Config.Load().RepoUrl;
                    var found = UpdateCenter.Check(repo).GetAwaiter().GetResult();
                    Console.WriteLine("текущая версия: " + UpdateCenter.CurrentVersion);
                    Console.WriteLine(found is null
                        ? UpdateCenter.Status
                        : $"доступна {found.Version}: {found.AssetName} ({found.Size / 1024} КБ)");
                    return 0;
                }
                case "selftest":
                    return SelfTest.Run(args.Skip(1).ToArray());
                case "export":
                {
                    var target = options.GetValueOrDefault("out") ??
                        Path.Combine(Path.GetDirectoryName(Folders.DbPath)!, "реестр-выгрузка.xlsx");
                    var yearText = options.GetValueOrDefault("year");
                    int? year = int.TryParse(yearText, out var yv) ? yv : null;
                    var result = Exporter.Build(db, target, year, store.Actor);
                    Console.WriteLine($"{result.Path} · листов {result.Sheets} · строк {result.Rows} · {result.SizeBytes / 1024} КБ");
                    return 0;
                }
                case "backup":
                {
                    var password = Require(options, "pass");
                    var result = Backup.Create(db.ToString()!, password, null, 30);
                    Console.WriteLine($"{result.Path} · {result.SizeText} · счетов {result.Invoices} · проверена: {result.Verified}");
                    return 0;
                }
                default:
                    Console.WriteLine("BuhKombain — команды:");
                    Console.WriteLine("  import-1c  --file <выгрузка 1С> [--db <путь>]");
                    Console.WriteLine("  import-reg --file <реестр>      [--db <путь>]");
                    Console.WriteLine("  recon      [--year 2026]        [--db <путь>]");
                    Console.WriteLine("  stats                           [--db <путь>]");
                    Console.WriteLine("  backup     --pass <пароль>      [--db <путь>]");
                    Console.WriteLine("  anonym     --file <книга> [--out <файл>]  (формат файла сохраняется)");
                    Console.WriteLine("  refpeek    --ref <Реестр.xlsm>");
                    Console.WriteLine("  1c         --file <выгрузка 1С> --ref <Реестр.xlsm> [--out <файл>] [--dry]");
                    Console.WriteLine("  update     [--repo <ссылка>]");
                    return 0;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ошибка: " + ex.Message);
            return 2;
        }
    }

    private static Dictionary<string, string> Parse(string[] args)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--")) continue;
            var key = args[i].TrimStart('-');
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) { map[key] = args[i + 1]; i++; }
            else map[key] = "1";
        }
        return map;
    }

    private static string Require(Dictionary<string, string> options, string key) =>
        options.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new ArgumentException("нужен параметр --" + key);
}
