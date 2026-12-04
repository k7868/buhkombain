using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace BK;

/// <summary>
/// Обезличиватель Excel: выбираете книгу (обычно Реестр), программа заменяет компании и людей
/// на «Компания 1», «Сотрудник 1», скрывает ИНН, счета, телефоны, адреса и почту, а файл
/// отдаёт в том же формате, в котором его дали — .xlsm остаётся .xlsm с макросами.
/// </summary>
public sealed class PageAnonym
{
    private readonly AppState _state;
    private readonly MainWindow _window;

    private readonly TextBlock _file = Ui.Wrap("книга не выбрана", 13, Ui.Muted);
    private readonly TextBlock _log = Ui.Wrap("", 12, Ui.Muted);
    private readonly ContentControl _result = new();

    private readonly CheckBox _names = new() { Content = "Компании и ФИО", IsChecked = true };
    private readonly CheckBox _numbers = new() { Content = "ИНН, ОГРН, счета", IsChecked = true };
    private readonly CheckBox _contacts = new() { Content = "Телефоны, почта, адреса", IsChecked = true };
    private readonly CheckBox _comments = new() { Content = "Свойства файла и примечания", IsChecked = true };

    private string? _path;

    public PageAnonym(AppState state, MainWindow window)
    {
        _state = state;
        _window = window;
    }

    public Control Build()
    {
        var root = new StackPanel { Spacing = 14 };
        root.Children.Add(Ui.Title("Обезличиватель",
            "убирает названия компаний, ФИО и реквизиты, а книгу отдаёт в том же формате — с макросами и оформлением"));

        root.Children.Add(Ui.Card(FileBox()));
        root.Children.Add(Ui.Card(RulesBox()));
        root.Children.Add(Ui.Card(ActionBox()));

        _result.Content = Empty();
        root.Children.Add(_result);
        return root;
    }

    private Control FileBox()
    {
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(Ui.Text("Что обезличиваем", 14, Ui.Ink, bold: true));
        stack.Children.Add(_file);

        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        line.Children.Add(Ui.Primary("Выбрать книгу", () => _ = Pick()));
        line.Children.Add(Ui.Ghost("Открыть папку с результатом", () =>
        {
            var folder = Path.Combine(_state.Settings.EffectiveExportFolder, "обезличено");
            Directory.CreateDirectory(folder);
            CrashWindow.Open(folder);
        }));
        stack.Children.Add(line);
        stack.Children.Add(Ui.Wrap(
            "поддерживаются .xlsx, .xlsm, .xlsb и .xls — формат на выходе остаётся прежним, " +
            "макросы и VBA не пере сохраняются и не ломаются", 12));
        return stack;
    }

    private Control RulesBox()
    {
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(Ui.Text("Что заменять", 14, Ui.Ink, bold: true));

        var grid = new WrapPanel();
        foreach (var box in new[] { _names, _numbers, _contacts, _comments })
        {
            box.Margin = new Thickness(0, 0, 18, 6);
            box.Foreground = Ui.Ink;
            grid.Children.Add(box);
        }

        stack.Children.Add(grid);
        stack.Children.Add(Ui.Wrap(
            "суммы, даты и номера счетов остаются как есть — сверка, сводные и дашборды продолжают работать", 12));
        return stack;
    }

    private Control ActionBox()
    {
        var stack = new StackPanel { Spacing = 10 };
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        line.Children.Add(Ui.Primary("Обезличить", () => _ = Run()));
        line.Children.Add(Ui.Ghost("Сделать копию базы и обезличить", () => _ = RunBook()));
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
                Ui.Wrap("1. Выберите книгу — обычно это Реестр счетов за год.", 12),
                Ui.Wrap("2. Нажмите «Обезличить». Программа прошуршит все листы, сводные и диаграммы.", 12),
                Ui.Wrap("3. Готовый файл появится в папке «выгрузки/обезличено» и в том же формате, что исходник.", 12)
            }
        });

    private async Task Pick()
    {
        var files = await _window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Книга Excel для обезличивания",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Книги Excel") { Patterns = new[] { "*.xlsx", "*.xlsm", "*.xlsb", "*.xls" } },
                FilePickerFileTypes.All
            }
        });

        var path = files.Count == 0 ? null : files[0].TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path)) return;

        _path = path;
        var info = new FileInfo(path);
        _file.Text = $"{info.Name} · {info.Length / 1024} КБ";
        _log.Text = "";
        _result.Content = Empty();
    }

    private async Task Run()
    {
        if (_path is null)
        {
            _log.Text = "сначала выберите книгу";
            _log.Foreground = Ui.Bad;
            return;
        }

        var options = new AnonymOptions
        {
            Names = _names.IsChecked != false,
            Numbers = _numbers.IsChecked != false,
            Contacts = _contacts.IsChecked != false,
            Comments = _comments.IsChecked != false
        };

        var source = _path;
        var folder = Path.Combine(_state.Settings.EffectiveExportFolder, "обезличено");
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, Path.GetFileNameWithoutExtension(source) + " — обезличено" + Path.GetExtension(source));

        _log.Text = "работаю…";
        _log.Foreground = Ui.Muted;

        var outcome = await Task.Run(() =>
        {
            try
            {
                return (Report: FileAnonymizer.Run(source, target, options), Error: (string?)null);
            }
            catch (Exception ex)
            {
                return (Report: (AnonymReport?)null, Error: ex.Message);
            }
        });

        if (outcome.Report is null)
        {
            _log.Text = "не получилось: " + outcome.Error;
            _log.Foreground = Ui.Bad;
            return;
        }

        _log.Text = "готово";
        _log.Foreground = Ui.Good;
        Show(outcome.Report);
    }

    /// <summary>Копия базы программы (не файла) — на случай, если нужно отдать базу без названий.</summary>
    private async Task RunBook()
    {
        var folder = Path.Combine(_state.Settings.EffectiveExportFolder, "обезличено");
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, $"база-обезличено-{DateTime.Now:yyyyMMdd-HHmm}.bkdb");

        _log.Text = "делаю обезличенную копию базы…";
        var outcome = await Task.Run(() =>
        {
            try
            {
                var report = DbAnonymizer.Run(_state.Settings.DatabasePath, target);
                return (Message: report, Error: (string?)null);
            }
            catch (Exception ex)
            {
                return (Message: "", Error: ex.Message);
            }
        });

        if (outcome.Error is not null)
        {
            _log.Text = "не получилось: " + outcome.Error;
            _log.Foreground = Ui.Bad;
            return;
        }

        _log.Text = "готово: " + Path.GetFileName(target);
        _log.Foreground = Ui.Good;
        _result.Content = Ui.Card(Ui.Wrap(outcome.Message, 13, Ui.Ink));
    }

    private void Show(AnonymReport report)
    {
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(Ui.Text(report.Summary, 14, Ui.Ink, bold: true));
        if (report.KindsText.Length > 0) stack.Children.Add(Ui.Wrap("что заменено: " + report.KindsText, 12));

        var ok = report.FormatPreserved;
        stack.Children.Add(Ui.Chip(ok ? "формат сохранён" : "формат изменён", ok ? Ui.GoodSoft : Ui.WarnSoft,
            ok ? Ui.Good : Ui.Warn));
        stack.Children.Add(Ui.Wrap(report.Note, 12, ok ? Ui.Muted : Ui.Warn));

        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        line.Children.Add(Ui.Primary("Открыть папку", () =>
        {
            var folder = Path.GetDirectoryName(report.Output);
            if (!string.IsNullOrWhiteSpace(folder)) CrashWindow.Open(folder!);
        }));
        stack.Children.Add(line);

        _result.Content = Ui.Card(stack);
    }
}
