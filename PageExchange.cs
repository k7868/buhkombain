using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;

namespace BK;

/// <summary>
/// Обмен с 1С: принесли выгрузку — программа сама вставит новые счета в боевой Реестр
/// в правильном порядке, как это делал бот. Выгрузка 1С после этого не нужна: она не хранится,
/// а только служит источником новых строк.
/// </summary>
public sealed class PageExchange
{
    private readonly AppState _state;
    private readonly MainWindow _window;

    private readonly TextBlock _oneC = Ui.Wrap("выгрузка 1С не выбрана", 13, Ui.Muted);
    private readonly TextBlock _registry = Ui.Wrap("реестр не выбран", 13, Ui.Muted);
    private readonly TextBlock _log = Ui.Wrap("", 12, Ui.Muted);
    private readonly ContentControl _result = new();

    private string? _oneCPath;
    private string? _registryPath;

    public PageExchange(AppState state, MainWindow window)
    {
        _state = state;
        _window = window;
    }

    public Control Build()
    {
        var root = new StackPanel { Spacing = 14 };
        root.Children.Add(Ui.Title("Обмен с 1С",
            "выгрузка 1С встаёт в Реестр на своё место: номер к номерам, клиент к клиентам, суммы к суммам"));

        root.Children.Add(Ui.Card(Steps()));
        root.Children.Add(Ui.Card(Actions()));
        _result.Content = Empty();
        root.Children.Add(_result);
        return root;
    }

    private Control Steps()
    {
        var stack = new StackPanel { Spacing = 10 };

        stack.Children.Add(Ui.Text("1. Выгрузка 1С", 14, Ui.Ink, bold: true));
        stack.Children.Add(_oneC);
        var first = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        first.Children.Add(Ui.Ghost("Выбрать файл 1С", () => _ = Pick(oneC: true)));
        stack.Children.Add(first);

        stack.Children.Add(new Border { Height = 1, Background = Ui.Line, Margin = new Thickness(0, 6) });

        stack.Children.Add(Ui.Text("2. Боевой Реестр", 14, Ui.Ink, bold: true));
        stack.Children.Add(_registry);
        var second = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        second.Children.Add(Ui.Ghost("Выбрать Реестр (.xlsm)", () => _ = Pick(oneC: false)));
        stack.Children.Add(second);

        stack.Children.Add(Ui.Wrap(
            "реестр не перезаписывается: рядом создаётся новая книга с новыми счетами. " +
            "Строка берётся по образцу последней строки, поэтому формулы, форматы и проверки наследуются, " +
            "а сводные, дашборды и макросы подхватывают новые данные при открытии", 12));

        return stack;
    }

    private Control Actions()
    {
        var stack = new StackPanel { Spacing = 10 };
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        line.Children.Add(Ui.Primary("Проверить, что изменится", () => _ = Run(dry: true)));
        line.Children.Add(Ui.Primary("Перенести в Реестр", () => _ = Run(dry: false)));
        stack.Children.Add(line);
        stack.Children.Add(_log);
        return stack;
    }

    private static Control Empty() =>
        Ui.Card(new StackPanel
        {
            Spacing = 6,
            Children =
            {
                Ui.Text("Как это работает", 14, Ui.Ink, bold: true),
                Ui.Wrap("1С выгружают раз в несколько дней. Принесите файл — программа сверит номера и даты.", 12),
                Ui.Wrap("Счета, которых в Реестре нет, встанут в таблицу сразу после последней строки, а итоговая строка съедет вниз.", 12),
                Ui.Wrap("Если номер уже есть, но с другой датой — такие строки попадут в список «на проверку», их ничего не тронет.", 12)
            }
        });

    private async Task Pick(bool oneC)
    {
        var files = await _window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = oneC ? "Выгрузка 1С" : "Боевой Реестр",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Таблицы Excel") { Patterns = new[] { "*.xls", "*.xlsx", "*.xlsm" } },
                FilePickerFileTypes.All
            }
        });

        var path = files.Count == 0 ? null : files[0].TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path)) return;

        var info = new FileInfo(path);
        if (oneC)
        {
            _oneCPath = path;
            _oneC.Text = $"{info.Name} · {info.Length / 1024} КБ";
        }
        else
        {
            _registryPath = path;
            _registry.Text = $"{info.Name} · {info.Length / 1024} КБ";
        }

        _log.Text = "";
        _result.Content = Empty();
    }

    private async Task Run(bool dry)
    {
        if (_oneCPath is null || _registryPath is null)
        {
            _log.Text = "нужны оба файла: выгрузка 1С и Реестр";
            _log.Foreground = Ui.Bad;
            return;
        }

        var oneC = _oneCPath;
        var registry = _registryPath;
        var folder = _state.Settings.EffectiveExportFolder;
        Directory.CreateDirectory(folder);

        var target = dry
            ? Path.Combine(Path.GetTempPath(), "bk-preview.xlsm")
            : Path.Combine(folder, Path.GetFileNameWithoutExtension(registry) +
                                   $" + 1С {DateTime.Now:yyyy-MM-dd HHmm}" + Path.GetExtension(registry));

        _log.Text = dry ? "сверяю…" : "переношу…";
        _log.Foreground = Ui.Muted;

        var outcome = await Task.Run(() =>
        {
            try
            {
                return (Report: RegistryMerge.Run(registry, oneC, target, dry), Error: (string?)null);
            }
            catch (Exception ex)
            {
                return (Report: (MergeReport?)null, Error: ex.Message);
            }
        });

        if (outcome.Report is null)
        {
            _log.Text = "не получилось: " + outcome.Error;
            _log.Foreground = Ui.Bad;
            return;
        }

        var report = outcome.Report;
        _log.Text = dry ? "проверка готова" : "готово";
        _log.Foreground = Ui.Good;
        Show(report, dry);
    }

    private void Show(MergeReport report, bool dry)
    {
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(Ui.Text(
            dry ? $"изменится: {report.Added}" : $"добавлено счетов: {report.Added}",
            15, Ui.Ink, bold: true));

        var chips = new WrapPanel();
        chips.Children.Add(Ui.Chip($"уже было: {report.Already}", Ui.AccentSoft, Ui.Accent));
        if (report.Checked > 0) chips.Children.Add(Ui.Chip($"на проверку: {report.Checked}", Ui.WarnSoft, Ui.Warn));
        if (!dry) chips.Children.Add(Ui.Chip($"строк вставлено: {report.NewRows}", Ui.GoodSoft, Ui.Good));
        stack.Children.Add(chips);

        foreach (var note in report.Notes.Take(12))
            stack.Children.Add(Ui.Wrap(note, 12, Ui.Muted));

        if (!dry && report.Added > 0)
        {
            stack.Children.Add(Ui.Primary("Открыть книгу", () =>
            {
                var folder = Path.GetDirectoryName(report.Output);
                if (!string.IsNullOrWhiteSpace(folder)) CrashWindow.Open(folder!);
            }));
        }

        _result.Content = Ui.Card(stack);
    }
}
