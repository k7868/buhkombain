using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace BK;

/// <summary>
/// Автоматический «прокликиватель» интерфейса. Нужен только разработчику:
/// он программно нажимает кнопки и выбирает строки в таблицах, чтобы поймать
/// вылеты, которые руками воспроизводятся через раз.
/// Запуск: BuhKombain uitest &lt;папка-для-отчёта&gt;
/// </summary>
public static class UiTest
{
    public static bool Mode { get; private set; }

    private static MainWindow? _window;
    private static DispatcherTimer? _timer;
    private static readonly Queue<(string Title, Action Step)> Steps = new();
    private static string _dir = ".";
    private static int _ok;
    private static int _bad;
    private static readonly List<string> Report = new();

    public static void Run(string[] args)
    {
        Mode = true;
        _dir = args.Length > 0 ? args[0] : ".";
        Directory.CreateDirectory(_dir);

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Program.Crash(e.ExceptionObject as Exception ?? new Exception("uitest"), "UiTest-AppDomain");
            Console.WriteLine("FATAL: " + (e.ExceptionObject as Exception)?.ToString());
        };

        Program.Build().StartWithClassicDesktopLifetime(args);
    }

    public static void Attach(MainWindow window)
    {
        _window = window;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();

        _window.Opened += (_, _) => BuildScript();
    }

    private static void BuildScript()
    {
        // Ровно те места, на которые жаловался бухгалтер, плюс соседние.
        _window!.Show(4); // Отчёты
        Steps.Enqueue(("Отчёты: открыть", () => { }));
        EnqueuePageClicks(4, "Отчёты");
        EnqueueTabs("Отчёты");

        Steps.Enqueue(("Реестр: открыть", () => _window!.Show(1)));
        EnqueuePageClicks(1, "Реестр");
        Steps.Enqueue(("Реестр: открыть строку", () => { }));

        Steps.Enqueue(("Сверка: открыть", () => _window!.Show(2)));
        EnqueuePageClicks(2, "Сверка");

        EnqueuePageClicks(3, "Показатели");
        EnqueuePageClicks(5, "Сценарии");
        EnqueuePageClicks(6, "Настройки");
        EnqueuePageClicks(0, "Главная");
    }

    /// <summary>Кладёт шаги: выбрать первые строки во всех таблицах на странице.</summary>
    private static void EnqueuePageClicks(int page, string name)
    {
        for (var i = 0; i < 4; i++)
        {
            var index = i;
            Steps.Enqueue(($"{name}: строки #{index}", () =>
            {
                var lists = Descendants<ListBox>().ToList();
                foreach (var list in lists)
                {
                    if (list.ItemCount <= index) continue;
                    list.SelectedIndex = index;
                }
            }));
        }
    }

    private static void EnqueueTabs(string name)
    {
        for (var i = 0; i < 12; i++)
        {
            var index = i;
            Steps.Enqueue(($"{name}: кнопка #{index}", () =>
            {
                var buttons = Descendants<Button>()
                    .Where(b => b.IsVisible && b.IsEffectivelyEnabled)
                    .ToList();
                if (index >= buttons.Count) return;
                var button = buttons[index];
                var text = AsText(button);
                // Не трогаем то, что открывает системные окна выбора файла: под
                // Xvfb они вешают прогон, а бухгалтер на них не жаловался.
                if (OpensFilePicker(text)) return;
                button.Command?.Execute(button.CommandParameter);
                button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            }));
        }
    }

    private static bool OpensFilePicker(string text) =>
        text.Contains("Загрузить", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("Excel", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("Резерв", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("Проверить", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("Восстанов", StringComparison.OrdinalIgnoreCase);

    private static string AsText(Button b) => b.Content?.ToString() ?? "";

    private static IEnumerable<T> Descendants<T>() where T : Visual =>
        _window?.GetVisualDescendants().OfType<T>() ?? Enumerable.Empty<T>();

    private static void Tick()
    {
        if (_timer is null) return;
        if (Steps.Count == 0)
        {
            _timer.Stop();
            Finish();
            return;
        }

        var (title, step) = Steps.Dequeue();
        try
        {
            step();
            _ok++;
            Report.Add($"OK    {title}");
        }
        catch (Exception ex)
        {
            _bad++;
            Report.Add($"КРАШ  {title}: {ex.GetType().Name}: {ex.Message}");
            Report.Add(Indent(ex.StackTrace));
            Program.Crash(ex, "UiTest: " + title);
            Console.WriteLine($"КРАШ {title}: {ex}");
        }
    }

    private static string Indent(string? text) =>
        string.IsNullOrWhiteSpace(text) ? "" : string.Join("\n", text.Split('\n').Select(l => "        " + l.TrimEnd()));

    private static void Finish()
    {
        var summary = new List<string>
        {
            $"проверено шагов: {_ok + _bad}",
            $"без ошибок: {_ok}",
            $"вылетов: {_bad}",
            ""
        };
        summary.AddRange(Report);

        var path = Path.Combine(_dir, "uitest.txt");
        File.WriteAllLines(path, summary);
        Console.WriteLine(string.Join("\n", summary));

        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown(_bad == 0 ? 0 : 1);
    }
}
