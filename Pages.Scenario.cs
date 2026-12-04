using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Layout;
using Avalonia.Media;

namespace BK;

/// <summary>
/// Конструктор сценариев: бухгалтер собирает свой «маршрут» из кубиков и потом жмёт одну кнопку.
/// Рецепт хранится в config.json, поэтому не сбрасывается между запусками.
/// </summary>
public sealed class PageScenario
{
    private readonly AppState _state;
    private readonly Window _window;
    private readonly List<string> _picked;
    private readonly StackPanel _log = new() { Spacing = 2 };
    private readonly Dictionary<string, Button> _cubes = new(StringComparer.Ordinal);
    private StackPanel? _orderPanel;

    private static readonly (string Name, string[] Codes)[] Presets =
    {
        ("Утренний прогон", new[] { "import-reg", "recon", "export" }),
        ("После выгрузки из 1С", new[] { "import-1c", "recon" }),
        ("Закрытие месяца", new[] { "import-1c", "import-reg", "recon", "export", "backup" }),
        ("Только сверка", new[] { "recon" })
    };

    private static readonly (string Code, string Title, string Hint)[] Cubes =
    {
        ("import-1c", "1С", "выгрузка отгрузок"),
        ("import-reg", "реестр", "счета из .xlsm"),
        ("recon", "сверка", "номер + дата"),
        ("export", "выгрузка", "Excel в папку базы"),
        ("backup", "копия", "с паролем")
    };

    public PageScenario(AppState state, Window window)
    {
        _state = state;
        _window = window;
        _picked = state.Settings.Scenario.Count > 0
            ? state.Settings.Scenario.Where(code => Cubes.Any(c => c.Code == code)).ToList()
            : new List<string> { "recon", "export" };
    }

    public Control Build()
    {
        var root = new StackPanel { Spacing = 14 };
        root.Children.Add(Ui.Title("Сценарии",
            "маршрут из шагов, который настраивается один раз и запускается одной кнопкой"));

        root.Children.Add(Ui.Card(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Ui.Text("Что это такое простыми словами", 13, Ui.Ink, bold: true),
                Ui.Wrap("Сценарий — это «маршрут» из шагов. Выберите нужные шаги один раз: программа запоминает их порядок и дальше выполняет сама, по очереди, по нажатию одной кнопки. Это как рецепт: набор действий вместо десяти кликов по вкладкам.", 12, Ui.Muted),
                Ui.Text("Как пользоваться — три шага", 13, Ui.Ink, bold: true),
                Ui.Wrap("1. Нажмите на кубики в нужном порядке — они подсветятся, а в строке «порядок» появится весь маршрут.\n2. Или нажмите готовый набор («Утренний прогон», «Закрытие месяца») — он подставит шаги сам.\n3. Нажмите «Собрать». В журнале внизу построчно появится, что загрузилось, что нашла сверка, куда легла выгрузка.", 12, Ui.Muted),
                Ui.Text("Зачем это бухгалтеру", 13, Ui.Ink, bold: true),
                Ui.Wrap("• Не нужно помнить, в каком порядке обходить вкладки.\n• Каждый день один и тот же маршрут — сложнее что-то пропустить.\n• Всё, что произошло, остаётся в журнале: видно, что делали утром и что получилось.", 12, Ui.Muted)
            }
        }));

        var row = new WrapPanel();
        foreach (var (code, title, hint) in Cubes)
        {
            var button = new Button
            {
                Padding = new Thickness(14, 8),
                CornerRadius = new CornerRadius(10),
                Margin = new Thickness(0, 0, 10, 10),
                Content = new StackPanel
                {
                    Spacing = 1,
                    Children = { Ui.Text(title, 14, null, bold: true), Ui.Wrap(hint, 11) }
                }
            };
            button.Click += (_, _) => Toggle(code);
            _cubes[code] = button;
            row.Children.Add(button);
        }

        Paint();

        var presets = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        presets.Children.Add(new TextBlock
        {
            Text = "готовые наборы:",
            FontSize = 12,
            Foreground = Ui.Muted,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 6, 10, 10),
            VerticalAlignment = VerticalAlignment.Center
        });
        foreach (var (name, codes) in Presets)
        {
            var button = Ui.Ghost(name, () => ApplySet(codes));
            button.Margin = new Thickness(0, 0, 8, 10);
            presets.Children.Add(button);
        }

        var password = new TextBox { Watermark = "пароль для копии (если нужен кубик «копия»)", Width = 320, PasswordChar = '•' };
        var run = Ui.Primary("Собрать", () => Run(password.Text));

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        bar.Children.Add(run);
        bar.Children.Add(password);

        var order = new StackPanel { Spacing = 2 };
        order.Children.Add(Ui.Text("порядок", 12, Ui.Muted, bold: true));
        _orderPanel = order;

        var card = new StackPanel { Spacing = 12 };
        card.Children.Add(order);
        card.Children.Add(row);
        card.Children.Add(presets);
        card.Children.Add(bar);
        card.Children.Add(Ui.Wrap("кубики идут слева направо, в порядке нажатия. «Выгрузка» кладёт файл рядом с базой, «копия» — в папку резервных копий.", 12));

        root.Children.Add(Ui.Card(card));
        root.Children.Add(Ui.Card(new StackPanel { Spacing = 6, Children = { Ui.Text("журнал запуска", 12, Ui.Muted, bold: true), _log } }));
        PaintOrder(order);
        return root;
    }

    private void Toggle(string code)
    {
        if (!_picked.Remove(code)) _picked.Add(code);       // порядок = порядок нажатия
        Paint();
        RefreshOrder();
    }

    private void ApplySet(string[] codes)
    {
        _picked.Clear();
        _picked.AddRange(codes);
        Paint();
        RefreshOrder();
        Note("выбран набор: " + string.Join(" → ", codes.Select(Title)), Ui.Accent);
    }

    private void RefreshOrder()
    {
        if (_orderPanel != null) PaintOrder(_orderPanel);
    }

    private void Paint()
    {
        foreach (var (code, _, _) in Cubes)
        {
            var on = _picked.Contains(code);
            var button = _cubes[code];
            button.Background = on ? Ui.AccentSoft : Ui.Surface;
            button.BorderBrush = on ? Ui.Accent : Ui.Line;
            button.BorderThickness = new Thickness(1);
            button.Opacity = on ? 1 : 0.65;
        }

        _state.Settings.Scenario = _picked.ToList();
        _state.Settings.Save();
    }

    private void PaintOrder(StackPanel order)
    {
        var text = _picked.Count == 0 ? "ничего не выбрано" : string.Join("  →  ", _picked.Select(Code => Title(Code)));
        if (order.Children.Count > 1) order.Children.RemoveAt(1);
        order.Children.Add(Ui.Text(text, 13, _picked.Count == 0 ? Ui.Muted : Ui.Ink, bold: _picked.Count > 0));
    }

    private static string Title(string code) => Cubes.FirstOrDefault(c => c.Code == code).Title ?? code;

    private void Note(string text, IBrush? color = null)
    {
        _log.Children.Add(Ui.Wrap(DateTime.Now.ToString("HH:mm:ss") + "  " + text, 12, color ?? Ui.Ink));
        while (_log.Children.Count > 40) _log.Children.RemoveAt(0);
    }

    private async void Run(string password)
    {
        if (_picked.Count == 0)
        {
            Note("сначала выберите хотя бы один кубик", Ui.Bad);
            return;
        }

        Note("старт: " + string.Join(" → ", _picked.Select(Title)), Ui.Accent);

        foreach (var code in _picked.ToList())
        {
            switch (code)
            {
                case "import-1c":
                    await Import(true);
                    break;
                case "import-reg":
                    await Import(false);
                    break;
                case "recon":
                    Recon();
                    break;
                case "export":
                    Export();
                    break;
                case "backup":
                    MakeBackup(password);
                    break;
            }
        }

        Note("готово", Ui.Good);
    }

    private async Task Import(bool oneC)
    {
        var file = await _window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = oneC ? "Выгрузка из 1С" : "Реестр счетов",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Таблицы Excel") { Patterns = new[] { oneC ? "*.xls" : "*.xlsm", "*.xlsx", "*.xls" } },
                FilePickerFileTypes.All
            }
        });

        var path = file.Count > 0 ? file[0].TryGetLocalPath() : null;
        if (string.IsNullOrWhiteSpace(path))
        {
            Note((oneC ? "1С" : "реестр") + ": файл не выбран — кубик пропущен", Ui.Warn);
            return;
        }

        var outcome = await Task.Run(() =>
        {
            try
            {
                if (oneC)
                {
                    var result = OneCImporter.Import(path);
                    var saved = _state.Store.SaveOneC(path, result);
                    return (saved.Skipped ? "1С: этот файл уже загружали" : $"1С: {result.Rows.Count} отгрузок на {Money.Fmt(result.Rows.Sum(r => r.Cents))}",
                        !saved.Skipped);
                }
                else
                {
                    var defs = _state.Store.ExtraFields().Select(f => new ExtraDef(f.Code, f.Title, f.Header, f.IsRatio)).ToList();
                    var result = RegistryImporter.Import(path, defs);
                    var saved = _state.Store.SaveRegistry(path, result);
                    return (saved.Skipped ? "реестр: уже в базе" : "реестр: " + saved.Message, !saved.Skipped);
                }
            }
            catch (Exception ex)
            {
                return ("ошибка чтения: " + ex.Message, false);
            }
        });

        Note(outcome.Item1, outcome.Item2 ? Ui.Good : Ui.Warn);
        _state.Refresh();
    }

    private void Recon()
    {
        try
        {
            var result = _state.Recon.Compare(_state.YearFilter);
            Note($"сверка: {result.Verdict}", result.Problems == 0 ? Ui.Good : Ui.Warn);
            if (result.Problems > 0)
                Note($"не попало в реестр {Money.Fmt(result.OnlyInOneCCents)}, не попало в 1С {Money.Fmt(result.OnlyInRegistryCents)}", Ui.Warn);
        }
        catch (Exception ex)
        {
            Note("сверка не получилась: " + ex.Message, Ui.Bad);
        }
    }

    private void Export()
    {
        try
        {
            var folder = Path.Combine(Path.GetDirectoryName(_state.Settings.DatabasePath) ?? Folders.Data, "выгрузки");
            Directory.CreateDirectory(folder);
            var name = _state.Year > 0 ? $"реестр-{_state.Year}.xlsx" : "реестр-все-годы.xlsx";
            var result = Exporter.Build(_state.Db, Path.Combine(folder, name), _state.YearFilter, _state.Settings.Author);
            Note($"выгрузка: {Path.GetFileName(result.Path)}, листов {result.Sheets}, строк {result.Rows}", Ui.Good);
        }
        catch (Exception ex)
        {
            Note("выгрузка не получилась: " + ex.Message, Ui.Bad);
        }
    }

    private void MakeBackup(string? password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < 6)
        {
            Note("копия: нужен пароль не короче 6 символов — кубик пропущен", Ui.Warn);
            return;
        }

        try
        {
            var result = Backup.Create(_state.Settings.DatabasePath, password, null, _state.Settings.BackupKeep);
            Note($"копия: {Path.GetFileName(result.Path)}, {result.SizeText}, проверена: {result.Verified}", Ui.Good);
        }
        catch (Exception ex)
        {
            Note("копия не получилась: " + ex.Message, Ui.Bad);
        }
    }
}
