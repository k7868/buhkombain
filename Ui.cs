using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;

namespace BK;

public static class Ui
{
    // Палитра целиком меняется темой (см. Theme.Apply), поэтому свойства, а не readonly-поля.
    public static IBrush Page { get; set; } = new SolidColorBrush(Color.Parse("#F4F6FA"));
    public static IBrush Surface { get; set; } = new SolidColorBrush(Color.Parse("#FFFFFF"));
    public static IBrush CardBorder { get; set; } = new SolidColorBrush(Color.Parse("#E4E7EF"));
    public static IBrush Ink { get; set; } = new SolidColorBrush(Color.Parse("#1E2430"));
    public static IBrush Muted { get; set; } = new SolidColorBrush(Color.Parse("#7B8494"));
    public static IBrush Line { get; set; } = new SolidColorBrush(Color.Parse("#E4E7EF"));
    public static IBrush Accent { get; set; } = new SolidColorBrush(Color.Parse("#2C6BEF"));
    public static IBrush AccentSoft { get; set; } = new SolidColorBrush(Color.Parse("#E9F0FF"));
    public static IBrush Good { get; set; } = new SolidColorBrush(Color.Parse("#178F58"));
    public static IBrush GoodSoft { get; set; } = new SolidColorBrush(Color.Parse("#E3F6EC"));
    public static IBrush Warn { get; set; } = new SolidColorBrush(Color.Parse("#C98A00"));
    public static IBrush WarnSoft { get; set; } = new SolidColorBrush(Color.Parse("#FFF3D6"));
    public static IBrush Bad { get; set; } = new SolidColorBrush(Color.Parse("#CE3A44"));
    public static IBrush BadSoft { get; set; } = new SolidColorBrush(Color.Parse("#FDE8EA"));
    public static IBrush HeaderBg { get; set; } = new SolidColorBrush(Color.Parse("#EFF2F8"));
    public static IBrush Sidebar { get; set; } = new SolidColorBrush(Color.Parse("#FFFFFF"));
    public static IBrush OnAccent { get; set; } = new SolidColorBrush(Color.Parse("#FFFFFF"));

    /// <summary>Заливка главных кнопок: в стекле — градиент, в остальных темах тот же акцент.</summary>
    public static IBrush AccentFill { get; set; } = new SolidColorBrush(Color.Parse("#2C6BEF"));

    /// <summary>Цвета диаграмм под текущую тему: на тёмном фоне нужны светлее, иначе графики тускнеют.</summary>
    public static Color[] ChartColors { get; set; } =
    {
        Color.Parse("#2C6BEF"), Color.Parse("#178F58"), Color.Parse("#C98A00"), Color.Parse("#CE3A44"),
        Color.Parse("#7B4FD8"), Color.Parse("#0E9AA7"), Color.Parse("#B85C2E"), Color.Parse("#5A6B85")
    };

    /// <summary>Тень карточек: в светлой и тёмной еле заметна, в стекле даёт глубину.</summary>
    public static BoxShadows CardShadow { get; set; } = BoxShadows.Parse("0 1 2 0 #0F1E2430");

    /// <summary>Включено ли «жидкое стекло»: меняет прозрачность плоскостей и рамок.</summary>
    public static bool Glass { get; set; }

    public static TextBlock Text(string value, double size = 14, IBrush? color = null, bool bold = false) =>
        new()
        {
            Text = value,
            FontSize = size,
            Foreground = color ?? Ink,
            FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
            VerticalAlignment = VerticalAlignment.Center
        };

    public static TextBlock Wrap(string value, double size = 13, IBrush? color = null) =>
        new() { Text = value, FontSize = size, Foreground = color ?? Muted, TextWrapping = TextWrapping.Wrap };

    public static Border Card(Control child, double pad = 16) =>
        new()
        {
            Background = Surface,
            CornerRadius = new CornerRadius(Glass ? 14 : 12),
            Padding = new Thickness(pad),
            BorderBrush = Glass ? CardBorder : Line,
            BorderThickness = new Thickness(1),
            BoxShadow = CardShadow,
            Child = child
        };

    public static Button Primary(string text, Action click)
    {
        var b = new Button
        {
            Content = text,
            Background = AccentFill,
            Foreground = OnAccent,
            Padding = new Thickness(16, 8),
            CornerRadius = new CornerRadius(8),
            FontWeight = FontWeight.SemiBold
        };
        b.Click += (_, _) => click();
        return b;
    }

    public static Button Ghost(string text, Action click)
    {
        var b = new Button
        {
            Content = text,
            Background = AccentSoft,
            Foreground = Accent,
            Padding = new Thickness(14, 7),
            CornerRadius = new CornerRadius(8)
        };
        b.Click += (_, _) => click();
        return b;
    }

    public static Border Stat(string title, string value, IBrush? accent = null) =>
        new()
        {
            Background = Surface,
            BorderBrush = CardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(Glass ? 14 : 12),
            BoxShadow = CardShadow,
            Padding = new Thickness(14, 12),
            Margin = new Thickness(0, 0, 10, 10),
            MinWidth = 170,
            Child = new StackPanel
            {
                Spacing = 4,
                Children = { Text(title, 12, Muted), Text(value, 20, accent ?? Ink, bold: true) }
            }
        };

    public static Border Chip(string text, IBrush background, IBrush foreground, double size = 12) =>
        new()
        {
            Background = background,
            CornerRadius = new CornerRadius(20),
            Padding = new Thickness(10, 4),
            Margin = new Thickness(0, 0, 8, 8),
            Child = Text(text, size, foreground, bold: true)
        };

    public static Control Title(string text, string? subtitle = null)
    {
        var stack = new StackPanel { Spacing = 2 };
        stack.Children.Add(Text(text, 22, Ink, bold: true));
        if (!string.IsNullOrWhiteSpace(subtitle)) stack.Children.Add(Wrap(subtitle!, 13));
        return stack;
    }

    public static Control Field(string label, string value)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("210,*") };
        var left = Text(label, 13, Muted);
        var right = Text(value, 13, Ink);
        Grid.SetColumn(left, 0);
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }
}

public sealed class Col
{
    public Col(string header, GridLength width, Func<object, string> value, bool right = false)
    {
        Header = header;
        Width = width;
        Value = value;
        Right = right;
    }

    public string Header { get; }
    public GridLength Width { get; }
    public Func<object, string> Value { get; }
    public bool Right { get; }

    public static Col Star(string header, Func<object, string> value) =>
        new(header, new GridLength(1, GridUnitType.Star), value);

    public static Col Fix(double width, string header, Func<object, string> value, bool right = false) =>
        new(header, new GridLength(width), value, right);
}

public static class Table
{
    private static Grid Row(IReadOnlyList<Col> columns, Func<Col, Control> cell)
    {
        var defs = string.Join(",", columns.Select(c => c.Width.IsStar ? "*" : c.Width.Value.ToString("0")));
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(defs) };
        for (var i = 0; i < columns.Count; i++)
        {
            var control = cell(columns[i]);
            control.Margin = new Thickness(8, 0, 8, 0);
            Grid.SetColumn(control, i);
            grid.Children.Add(control);
        }
        return grid;
    }

    public static Control Build(IReadOnlyList<Col> columns, IReadOnlyList<object> rows, double height = 30,
        double maxHeight = 520, Action<object>? onPick = null)
    {
        var header = Row(columns, c => Ui.Text(c.Header, 12, Ui.Muted, bold: true));
        header.Height = 34;

        var list = new ListBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            MaxHeight = maxHeight,
            ItemsSource = rows,
            ItemTemplate = new FuncDataTemplate<object>((item, _) =>
            {
                var grid = Row(columns, c =>
                {
                    var text = Ui.Text(c.Value(item), 13, Ui.Ink);
                    if (c.Right) text.TextAlignment = TextAlignment.Right;
                    return text;
                });
                grid.Height = height;
                return new Border
                {
                    Child = grid,
                    BorderBrush = Ui.Line,
                    BorderThickness = new Thickness(0, 0, 0, 1)
                };
            })
        };

        if (onPick is not null)
            list.SelectionChanged += (_, _) =>
            {
                if (list.SelectedItem is not { } picked) return;
                // Отложенно: обработчик клика обычно перестраивает таблицу, а удалять
                // список прямо из его же события — верный способ уронить окно.
                Guard.Post("выбор строки", () => onPick(picked));
            };

        return new Border
        {
            Background = Ui.Surface,
            BorderBrush = Ui.CardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(Ui.Glass ? 14 : 12),
            BoxShadow = Ui.CardShadow,
            Padding = new Thickness(8),
            Child = new StackPanel
            {
                Children =
                {
                    new Border { Background = Ui.HeaderBg, CornerRadius = new CornerRadius(8), Child = header },
                    list
                }
            }
        };
    }
}

public sealed class CrashWindow : Window
{
    public CrashWindow(Exception error)
    {
        Title = "BuhKombain — не удалось запуститься";
        Width = 760;
        Height = 480;
        Background = Ui.Page;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var box = new Border
        {
            Background = Ui.Surface,
            BorderBrush = Ui.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14),
            Child = new ScrollViewer
            {
                MaxHeight = 250,
                Content = Ui.Wrap(error.GetType().Name + ": " + error.Message + "\n\n" + error.StackTrace, 12, Ui.Ink)
            }
        };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        buttons.Children.Add(Ui.Primary("Открыть папку с логом", () => Open(Folders.LogDir)));
        buttons.Children.Add(Ui.Ghost("Закрыть", Close));

        Content = new StackPanel
        {
            Spacing = 12,
            Margin = new Thickness(24),
            Children =
            {
                Ui.Text("Программа не смогла запуститься", 20, Ui.Bad, bold: true),
                Ui.Wrap("Подробности записаны в файл: " + Program.LogPath, 13),
                box,
                buttons
            }
        };
    }

    public static void Open(string folder)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = folder,
                UseShellExecute = true
            });
        }
        catch
        {
        }
    }
}
