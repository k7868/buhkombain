using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using System.Text.Json;

namespace BK;

internal static class Program
{
    public static string LogPath => Path.Combine(Folders.LogDir, "crash.log");

    [STAThread]
    public static void Main(string[] args)
    {
        if (args.Length > 0 && args[0] is "cli") Environment.Exit(Cli.Run(args.Skip(1).ToArray()));
        if (args.Length > 0 && args[0] is "shot")
        {
            Shot.Run(args.Skip(1).ToArray());
            return;
        }
        if (args.Length > 0 && args[0] is "uitest")
        {
            UiTest.Run(args.Skip(1).ToArray());
            return;
        }

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Crash(e.ExceptionObject as Exception ?? new Exception("неизвестная ошибка"), "AppDomain");
        TaskScheduler.UnobservedTaskException += (_, e) => { Crash(e.Exception, "Task"); e.SetObserved(); };

        try
        {
            Build().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            Crash(ex, "Старт");
            throw;
        }
    }

    public static AppBuilder Build() =>
        AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();

    public static void Crash(Exception ex, string where)
    {
        try
        {
            Directory.CreateDirectory(Folders.LogDir);
            File.AppendAllText(LogPath,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {where}\n{ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}\n\n");
        }
        catch
        {
        }
    }
}

public sealed class App : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        Theme.Apply(Theme.Parse(Config.Load().Look), this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            try
            {
                var window = new MainWindow(new AppState());

                // Фоновые задачи: копии в Telegram по расписанию и проверка обновлений.
                CloudBackup.StartSchedule();
                desktop.MainWindow = window;
                if (Shot.Mode) Shot.Attach(window);
                if (UiTest.Mode) UiTest.Attach(window);
            }
            catch (Exception ex)
            {
                Program.Crash(ex, "Главное окно");
                desktop.MainWindow = new CrashWindow(ex);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}

public static class Folders
{
    private static string? _data;

    public static string Data
    {
        get
        {
            if (_data is not null) return _data;
            var portable = Test(Path.Combine(AppContext.BaseDirectory, ".write-test"));
            _data = portable ? AppContext.BaseDirectory : FallbackData();
            Directory.CreateDirectory(_data);
            return _data;
        }
    }

    public static string LogDir
    {
        get
        {
            var dir = Path.Combine(Data, "logs");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string DbPath => Path.Combine(Data, "kombain.bkdb");
    public static string ConfigPath => Path.Combine(Data, "config.json");

    private static string FallbackData()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(local) && Path.IsPathRooted(local))
            return Path.Combine(local, "BuhKombain");

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home) && Path.IsPathRooted(home))
            return Path.Combine(home, ".buhkombain");

        return Path.Combine(Path.GetTempPath(), "BuhKombain");
    }

    private static bool Test(string probe)
    {
        try
        {
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }
}

public sealed class Config
{
    public string Author { get; set; } = Environment.UserName;
    public string DatabasePath { get; set; } = Folders.DbPath;
    public string BackupFolder { get; set; } = "";
    public int BackupKeep { get; set; } = 30;
    public int LastYear { get; set; }

    // что пользователь выбрал в отчётах — чтобы не выбирать заново каждый раз
    public string CompareDim { get; set; } = "менеджеры";
    public string CompareMetric { get; set; } = "сумма";
    public string CompareKind { get; set; } = "Bars";
    public string CompareYears { get; set; } = "";
    public bool CompareAll { get; set; }

    // блокировка
    public bool LockEnabled { get; set; } = true;
    public bool LockOnStart { get; set; } = true;
    public int LockMinutes { get; set; } = 15;
    public string LastLogin { get; set; } = "";

    public List<string> Scenario { get; set; } = new();

    // оформление: Light | Dark | Glass
    public string Look { get; set; } = "Light";

    // обновления с GitHub
    public string RepoUrl { get; set; } = "";
    public bool UpdateCheckOnStart { get; set; } = true;
    public string SkippedVersion { get; set; } = "";
    public string LastUpdateCheck { get; set; } = "";

    // резервные копии в Telegram через свой n8n
    public bool CloudEnabled { get; set; }
    public string CloudUrl { get; set; } = "";
    public string CloudToken { get; set; } = "";
    public int CloudIntervalMinutes { get; set; } = 60;
    public string CloudLastRun { get; set; } = "";
    public string CloudLastResult { get; set; } = "";

    // папка, куда складываются выгрузки Excel (их же отправляем в облако)
    public string ExportFolder { get; set; } = "";

    public string EffectiveExportFolder
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(ExportFolder)) return ExportFolder;
            var dir = Path.Combine(Folders.Data, "выгрузки");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public string EffectiveBackupFolder =>
        string.IsNullOrWhiteSpace(BackupFolder) ? Backup.DefaultFolder() : BackupFolder;

    public static Config Load()
    {
        try
        {
            if (File.Exists(Folders.ConfigPath))
            {
                var loaded = JsonSerializer.Deserialize<Config>(File.ReadAllText(Folders.ConfigPath));
                if (loaded is not null)
                {
                    if (string.IsNullOrWhiteSpace(loaded.DatabasePath)) loaded.DatabasePath = Folders.DbPath;
                    return loaded;
                }
            }
        }
        catch
        {
        }

        return new Config();
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(Folders.ConfigPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
        }
    }
}

public sealed class AppState : IDisposable
{
    public AppState()
    {
        Settings = Config.Load();
        Db = new Db(Settings.DatabasePath);
        Store = new Storage(Db) { Actor = Settings.Author };
        Recon = new ReconService(Db);
        Reports = new ReportService(Db);
        Years = Store.Years();
        Year = Settings.LastYear > 0 ? Settings.LastYear : (Years.Count > 0 ? Years[0] : 0);

        try { Store.SeedManagers(); } catch { /* справочник дозаполнится при первом вводе */ }
    }

    public Config Settings { get; }
    public Db Db { get; }
    public Storage Store { get; }
    public ReconService Recon { get; }
    public ReportService Reports { get; }
    public List<int> Years { get; private set; }
    public int Year { get; private set; }
    public string YearText => Year > 0 ? Year.ToString() : "все годы";
    public int? YearFilter => Year > 0 ? Year : null;

    public void SetYear(int year)
    {
        Year = year;
        Settings.LastYear = year;
        Settings.Save();
    }

    public void Rename(string name)
    {
        Settings.Author = name;
        Settings.Save();
        Store.Actor = name;
    }

    public void Refresh()
    {
        Years = Store.Years();
        if (Year > 0 && !Years.Contains(Year) && Years.Count > 0) Year = Years[0];
    }

    public void Dispose() => Db.Dispose();
}
