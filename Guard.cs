using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace BK;

/// <summary>
/// Страховка от «программа молча закрылась». Любая ошибка попадает в журнал и
/// показывается человеку красной полосой сверху — с текстом и кнопкой
/// «скопировать», чтобы можно было прислать разработчику. Раньше исключение
/// в обработчике клика валило процесс без единого слова.
/// </summary>
public static class Guard
{
    private static Window? _host;
    private static Border? _bar;
    private static TextBlock? _label;
    private static Exception? _last;
    private static string _where = "";

    public static bool HasError => _last is not null;
    public static int Count { get; private set; }

    public static void Install(Window host, Border bar, TextBlock label)
    {
        _host = host;
        _bar = bar;
        _label = label;
        _bar.IsVisible = false;

        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            e.Handled = true;
            Report(e.Exception, "интерфейс");
        };
    }

    /// <summary>Выполняет действие, не давая ему уронить программу.</summary>
    public static void Run(string where, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Report(ex, where);
        }
    }

    /// <summary>
    /// Выполняет действие в следующем проходе очереди интерфейса. Нужно везде,
    /// где мы перестраиваем экран из обработчика клика: удалять кнопку, которая
    /// сейчас обрабатывает нажатие, — верный способ уронить окно на Windows.
    /// </summary>
    public static void Post(string where, Action action) =>
        Dispatcher.UIThread.Post(() => Run(where, action), DispatcherPriority.Background);

    public static void Report(Exception ex, string where)
    {
        Count++;
        _last = ex;
        _where = where;
        Program.Crash(ex, where);

        if (_bar is null || _label is null)
        {
            Console.Error.WriteLine($"ОШИБКА ({where}): {ex}");
            return;
        }

        _label.Text = $"Ошибка в разделе «{where}»: {Short(ex)}. Данные не потеряны — " +
                      "работайте дальше, а текст ошибки можно скопировать и отправить разработчику.";
        _bar.IsVisible = true;
    }

    private static string Short(Exception ex) =>
        ex.Message.Length > 160 ? ex.Message[..159] + "…" : ex.Message;

    public static void Clear()
    {
        _last = null;
        if (_bar is not null) _bar.IsVisible = false;
    }

    public static Control DetailsButton() => Ui.Ghost("показать ошибку", ShowDetails);

    private static void ShowDetails()
    {
        if (_host is null) return;

        var text = _last is null
            ? "ошибок не было"
            : $"{_where}\n\n{_last.GetType().Name}: {_last.Message}\n\n{_last.StackTrace}";

        var body = new TextBox
        {
            Text = text,
            IsReadOnly = true,
            AcceptsReturn = true,
            Height = 300,
            FontFamily = new FontFamily("Consolas,DejaVu Sans Mono,monospace"),
            FontSize = 12,
            TextWrapping = TextWrapping.NoWrap
        };

        var window = new Window
        {
            Title = "BuhKombain — что случилось",
            Width = 780,
            Height = 460,
            Background = Ui.Page,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        buttons.Children.Add(Ui.Primary("скопировать", () =>
        {
            try
            {
                _ = window.Clipboard?.SetTextAsync(text);

            }
            catch { /* буфер обмена может быть занят — не повод падать */ }
        }));
        buttons.Children.Add(Ui.Ghost("открыть папку с журналом", () => CrashWindow.Open(Folders.LogDir)));
        buttons.Children.Add(Ui.Ghost("закрыть", window.Close));

        window.Content = new StackPanel
        {
            Spacing = 12,
            Margin = new Thickness(20),
            Children = { Ui.Text("ошибка не закрыла программу", 16, Ui.Ink, bold: true), body, buttons }
        };

        window.ShowDialog(_host);
    }
}
