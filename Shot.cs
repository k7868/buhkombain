using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace BK;

/// <summary>
/// Служебный режим для снятия скриншотов всех разделов без ручного клика.
/// Запуск: BuhKombain shot &lt;папка-назначения&gt;
/// Нужен только разработчику, на работу бухгалтера не влияет.
/// </summary>
public static class Shot
{
    public static bool Mode { get; private set; }
    private static string _dir = ".";
    private static MainWindow? _window;
    private static DispatcherTimer? _timer;
    private static int _step;

    public static void Run(string[] args)
    {
        Mode = true;
        _dir = args.Length > 0 ? args[0] : ".";
        Directory.CreateDirectory(_dir);

        AppDomain.CurrentDomain.UnhandledException += (_, e) => Program.Crash(e.ExceptionObject as Exception ?? new Exception("shot"), "Shot");
        try
        {
            Program.Build().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            Program.Crash(ex, "Shot-старт");
            Console.Error.WriteLine(ex);
            Environment.Exit(2);
        }
    }

    public static void Attach(MainWindow window)
    {
        _window = window;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _timer.Tick += (_, _) => Next();
        _timer.Start();
        Console.WriteLine($"shot: пишу в {Path.GetFullPath(_dir)}");
    }

    private static void Next()
    {
        if (_window is null || _timer is null) return;

        var pages = 11;
        var index = _step / 2;
        var capture = _step % 2 == 1;

        if (index >= pages)
        {
            _timer.Stop();
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.Shutdown();
            return;
        }

        if (!capture)
        {
            _window.Show(index);
            _step++;
            return;
        }

        try
        {
            var content = _window.Content as Visual;
            if (content is null) throw new InvalidOperationException("нет содержимого окна");

            var size = new PixelSize(
                Math.Max(1, (int)Math.Round(_window.Bounds.Width)),
                Math.Max(1, (int)Math.Round(_window.Bounds.Height)));

            using var bmp = new RenderTargetBitmap(size, new Vector(96, 96));
            bmp.Render(content);

            var name = $"{index + 1:00}-{Slug(_window.PageTitle(index))}.png";
            var path = Path.Combine(_dir, name);
            bmp.Save(path);
            Console.WriteLine($"shot: {name} ({size.Width}x{size.Height})");

            if (content is Control root) DumpText(root, Path.ChangeExtension(path, ".txt"));
        }
        catch (Exception ex)
        {
            Program.Crash(ex, "Shot-снимок " + index);
            Console.Error.WriteLine("shot: ошибка на странице " + index + ": " + ex.Message);
        }

        _step++;
    }

    /// <summary>
    /// Выгружает весь текст страницы с координатами — по нему видно,
    /// не вылезло ли что-то за край окна и не наехали ли блоки друг на друга.
    /// </summary>
    private static void DumpText(Control root, string path)
    {
        if (_window is null) return;
        var lines = new List<string> { "x\ty\tw\th\ttext" };
        var nodes = root.GetVisualDescendants().OfType<TextBlock>()
            .Select(tb => new
            {
                tb,
                Origin = tb.TranslatePoint(new Point(0, 0), _window)
            })
            .Where(v => !string.IsNullOrWhiteSpace(v.tb.Text) && v.Origin is not null)
            .OrderBy(v => v.Origin!.Value.Y).ThenBy(v => v.Origin!.Value.X);

        foreach (var n in nodes)
        {
            var o = n.Origin!.Value;
            var text = n.tb.Text!.Replace("\t", " ").Replace("\r", " ").Replace("\n", " ");
            lines.Add($"{o.X:0}\t{o.Y:0}\t{n.tb.Bounds.Width:0}\t{n.tb.Bounds.Height:0}\t{text}");
        }

        File.WriteAllLines(path, lines);
    }

    private static string Slug(string title)
    {
        var map = new Dictionary<string, string>
        {
            ["Главная"] = "home",
            ["Реестр счетов"] = "registry",
            ["Сверка с 1С"] = "recon",
            ["Показатели"] = "fields",
            ["Отчёты и сравнение"] = "compare",
            ["Ввод данных"] = "data",
            ["Сценарии"] = "scenario",
            ["Справка"] = "help",
            ["Настройки"] = "settings"
        };
        return map.TryGetValue(title, out var s) ? s : "page";
    }
}
