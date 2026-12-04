using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace BK;

public enum Look { Light, Dark, Glass }

/// <summary>
/// Оформление программы: светлое, тёмное серо-чёрное и жидкое стекло.
/// Все цвета интерфейса живут в <see cref="Ui"/>, поэтому смена темы — это замена палитры
/// и перерисовка разделов; перезапуск не нужен.
/// </summary>
public static class Theme
{
    public static Look Current { get; private set; } = Look.Light;

    public static string Title(Look look) => look switch
    {
        Look.Dark => "тёмная",
        Look.Glass => "жидкое стекло",
        _ => "светлая"
    };

    public static Look Parse(string? text) => (text ?? "").Trim().ToLowerInvariant() switch
    {
        "dark" or "тёмная" or "темная" => Look.Dark,
        "glass" or "стекло" or "жидкое стекло" => Look.Glass,
        _ => Look.Light
    };

    public static void Apply(Look look, Application? app = null)
    {
        Current = look;

        switch (look)
        {
            case Look.Dark:
                // Серо-чёрная, без синевы: фон 22-26 по яркости, чернила почти белые.
                // Контраст текста к фону держим не ниже 7:1 — читается на любом мониторе.
                Ui.Page = Brush("#151619");
                Ui.Surface = Brush("#1E1F23");
                Ui.CardBorder = Brush("#303237");
                Ui.Ink = Brush("#F0F1F3");
                Ui.Muted = Brush("#A9AEB6");
                Ui.Line = Brush("#303237");
                Ui.HeaderBg = Brush("#26282D");
                Ui.Accent = Brush("#6D9BFF");
                Ui.AccentFill = Brush("#3A6FD8");
                Ui.AccentSoft = Brush("#232833");
                Ui.Good = Brush("#5FD196");
                Ui.GoodSoft = Brush("#1B3327");
                Ui.Warn = Brush("#E7BC69");
                Ui.WarnSoft = Brush("#372C16");
                Ui.Bad = Brush("#FF8F97");
                Ui.BadSoft = Brush("#3A2126");
                Ui.Sidebar = Brush("#1A1B1E");
                Ui.OnAccent = Brush("#FFFFFF");
                Ui.ChartColors = new[]
                {
                    Color.Parse("#6D9BFF"), Color.Parse("#4FD08A"), Color.Parse("#E7BC69"), Color.Parse("#FF8F97"),
                    Color.Parse("#A98BFF"), Color.Parse("#39C6D2"), Color.Parse("#E0905F"), Color.Parse("#93A6C4")
                };
                Ui.CardShadow = BoxShadows.Parse("0 2 8 0 #33000000");
                Ui.Glass = false;
                break;

            case Look.Glass:
                // Жидкое стекло: панели — полупрозрачные слои белого над переливающимся фоном окна.
                // Чем меньше альфа, тем сильнее видно перелив; 10-14% — золотая середина, текст читается.
                Ui.Page = Brush("#00000000");
                Ui.Surface = new SolidColorBrush(Color.Parse("#1FFFFFFF"));
                Ui.CardBorder = Brush("#42FFFFFF");
                Ui.Ink = Brush("#FFFFFF");
                Ui.Muted = Brush("#C9D2DE");
                Ui.Line = Brush("#2EFFFFFF");
                Ui.HeaderBg = Brush("#1AFFFFFF");
                Ui.Accent = Brush("#A9C8FF");
                Ui.AccentFill = Gradient("#7FB0FF", "#9A7BFF");
                Ui.AccentSoft = Brush("#2BFFFFFF");
                Ui.Good = Brush("#8FF0BC");
                Ui.GoodSoft = Brush("#2AFFFFFF");
                Ui.Warn = Brush("#FFDC9B");
                Ui.WarnSoft = Brush("#2AFFFFFF");
                Ui.Bad = Brush("#FFB4BB");
                Ui.BadSoft = Brush("#33FF8F97");
                Ui.Sidebar = Brush("#14FFFFFF");
                Ui.OnAccent = Brush("#FFFFFF");
                Ui.ChartColors = new[]
                {
                    Color.Parse("#9CC4FF"), Color.Parse("#6BE8AC"), Color.Parse("#FFD98A"), Color.Parse("#FFA7B0"),
                    Color.Parse("#C4A6FF"), Color.Parse("#66E2EC"), Color.Parse("#FFB587"), Color.Parse("#B7C6DE")
                };
                Ui.CardShadow = BoxShadows.Parse("0 10 30 0 #66000000");
                Ui.Glass = true;
                break;

            default:
                Ui.Page = Brush("#F4F6FA");
                Ui.Surface = Brush("#FFFFFF");
                Ui.CardBorder = Brush("#E4E7EF");
                Ui.Ink = Brush("#1E2430");
                Ui.Muted = Brush("#6F7889");
                Ui.Line = Brush("#E4E7EF");
                Ui.HeaderBg = Brush("#EFF2F8");
                Ui.Accent = Brush("#2C6BEF");
                Ui.AccentFill = Brush("#2C6BEF");
                Ui.AccentSoft = Brush("#E9F0FF");
                Ui.Good = Brush("#178F58");
                Ui.GoodSoft = Brush("#E3F6EC");
                Ui.Warn = Brush("#B57C00");
                Ui.WarnSoft = Brush("#FFF3D6");
                Ui.Bad = Brush("#CE3A44");
                Ui.BadSoft = Brush("#FDE8EA");
                Ui.Sidebar = Brush("#FFFFFF");
                Ui.OnAccent = Brush("#FFFFFF");
                Ui.ChartColors = new[]
                {
                    Color.Parse("#2C6BEF"), Color.Parse("#178F58"), Color.Parse("#C98A00"), Color.Parse("#CE3A44"),
                    Color.Parse("#7B4FD8"), Color.Parse("#0E9AA7"), Color.Parse("#B85C2E"), Color.Parse("#5A6B85")
                };
                Ui.CardShadow = BoxShadows.Parse("0 1 2 0 #0F1E2430");
                Ui.Glass = false;
                break;
        }

        // Тёмная и стеклянная темы обе опираются на тёмный вариант Fluent: иначе поля ввода,
        // списки и полосы прокрутки остаются белыми и слепят. Стекло лишь подменяет фоны на полупрозрачные.
        if (app is not null)
            app.RequestedThemeVariant = look == Look.Light ? ThemeVariant.Light : ThemeVariant.Dark;

        if (app is { } a)
        {
            var res = a.Resources;
            switch (look)
            {
                case Look.Dark:
                    res["TextControlBackground"] = Brush("#26282C");
                    res["TextControlBackgroundPointerOver"] = Brush("#2C2E33");
                    res["TextControlBackgroundFocused"] = Brush("#282A2F");
                    res["TextControlForeground"] = Brush("#F0F1F3");
                    res["TextControlBorderBrush"] = Brush("#3A3D43");
                    res["TextControlPlaceholderForeground"] = Brush("#8E949D");
                    res["ComboBoxBackground"] = Brush("#26282C");
                    res["ComboBoxForeground"] = Brush("#F0F1F3");
                    res["ComboBoxDropDownBackground"] = Brush("#202226");
                    res["ListBoxBackground"] = Brush("#00000000");
                    res["ListBoxItemForeground"] = Brush("#F0F1F3");
                    res["ToolTipBackground"] = Brush("#2A2C31");
                    break;

                case Look.Glass:
                    res["TextControlBackground"] = Brush("#2AFFFFFF");
                    res["TextControlBackgroundPointerOver"] = Brush("#36FFFFFF");
                    res["TextControlBackgroundFocused"] = Brush("#3FFFFFFF");
                    res["TextControlForeground"] = Brush("#FFFFFF");
                    res["TextControlBorderBrush"] = Brush("#59FFFFFF");
                    res["TextControlPlaceholderForeground"] = Brush("#BFCCDC");
                    res["ComboBoxBackground"] = Brush("#2AFFFFFF");
                    res["ComboBoxForeground"] = Brush("#FFFFFF");
                    res["ComboBoxDropDownBackground"] = Brush("#33FFFFFF");
                    res["ListBoxBackground"] = Brush("#00000000");
                    res["ListBoxItemForeground"] = Brush("#FFFFFF");
                    res["ToolTipBackground"] = Brush("#4AFFFFFF");
                    break;

                default:
                    res.Remove("TextControlBackground");
                    res.Remove("TextControlBackgroundPointerOver");
                    res.Remove("TextControlBackgroundFocused");
                    res.Remove("TextControlForeground");
                    res.Remove("TextControlBorderBrush");
                    res.Remove("TextControlPlaceholderForeground");
                    res.Remove("ComboBoxBackground");
                    res.Remove("ComboBoxForeground");
                    res.Remove("ComboBoxDropDownBackground");
                    res.Remove("ListBoxBackground");
                    res.Remove("ListBoxItemForeground");
                    res.Remove("ToolTipBackground");
                    break;
            }
        }
    }

    private static IBrush Brush(string hex) => new SolidColorBrush(Color.Parse(hex));

    /// <summary>Мягкий градиент для залитых кнопок — в стекле он даёт тот самый «перелив».</summary>
    private static IBrush Gradient(string from, string to) => new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Color.Parse(from), 0),
            new GradientStop(Color.Parse(to), 1)
        }
    };
}
