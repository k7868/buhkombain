using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace BK;

/// <summary>
/// Фон «жидкое стекло»: несколько ярких цветных пятен медленно плывут по графитовой основе,
/// а сверху лежит мягкий блик — тот самый перелив, как у панелей macOS.
/// Рисуется вручную, без картинок и системного размытия, поэтому одинаково выглядит
/// на любой видеокарте и в любой версии Windows.
/// </summary>
public sealed class GlassBackground : Control
{
    private DispatcherTimer? _clock;
    private double _phase;

    // Цвет, положение (доли окна) и размер пятна. Ярче и плотнее, чем раньше:
    // иначе полупрозрачные панели давали серую кашу вместо стекла.
    private static readonly (Color Color, double X, double Y, double Radius, double Alpha)[] Blobs =
    {
        (Color.Parse("#3D6BFF"), 0.14, 0.12, 0.72, 0.80), // синий
        (Color.Parse("#B44BFF"), 0.80, 0.16, 0.66, 0.72), // фиолетовый
        (Color.Parse("#00D9BE"), 0.26, 0.92, 0.70, 0.66), // бирюза
        (Color.Parse("#FF4F8B"), 0.96, 0.74, 0.60, 0.62), // розовый
        (Color.Parse("#5F7CFF"), 0.52, 0.46, 0.86, 0.52), // индиго по центру
        (Color.Parse("#FFB63D"), 0.05, 0.58, 0.46, 0.34)  // тёплый блик
    };

    public GlassBackground()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
    }

    /// <summary>Запуск анимации: включается только в стеклянной теме, чтобы не жечь батарею зря.</summary>
    public void Start()
    {
        if (_clock is not null) return;
        _clock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        _clock.Tick += (_, _) =>
        {
            // Полный круг примерно за минуту — движение угадывается краем глаза, но не отвлекает.
            _phase += 0.0035;
            if (_phase > Math.PI * 2 * 100) _phase -= Math.PI * 2 * 100;
            InvalidateVisual();
        };
        _clock.Start();
    }

    public void Stop()
    {
        _clock?.Stop();
        _clock = null;
    }

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 0 || h <= 0) return;

        // Основа: графит с еле заметной глубиной, чтобы окно не выглядело чёрной дырой.
        var baseBrush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.9, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.Parse("#15171C"), 0),
                new GradientStop(Color.Parse("#1B1D26"), 0.55),
                new GradientStop(Color.Parse("#101115"), 1)
            }
        };
        context.FillRectangle(baseBrush, new Rect(0, 0, w, h));

        var diagonal = Math.Sqrt(w * w + h * h);
        for (var i = 0; i < Blobs.Length; i++)
        {
            var (color, bx, by, radius, alpha) = Blobs[i];
            var drift = _phase * (1 + i * 0.28) + i * 1.9;

            var cx = (bx + Math.Sin(drift) * 0.10) * w;
            var cy = (by + Math.Cos(drift * 0.77) * 0.09) * h;
            var rx = radius * w * (0.52 + 0.07 * Math.Sin(drift * 1.21));
            var ry = radius * h * (0.52 + 0.07 * Math.Cos(drift * 1.07));
            rx = Math.Max(rx, 80);
            ry = Math.Max(ry, 80);

            var blob = new RadialGradientBrush
            {
                Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(WithAlpha(color, alpha), 0),
                    new GradientStop(WithAlpha(color, alpha * 0.62), 0.38),
                    new GradientStop(WithAlpha(color, alpha * 0.24), 0.68),
                    new GradientStop(WithAlpha(color, 0), 1)
                }
            };

            context.DrawEllipse(blob, null, new Point(cx, cy), rx, ry);
        }

        // Тёмная вуаль поверх пятен: цвет остаётся, но фон уходит в глубину.
        // Без неё белый текст на панелях теряется на светлых участках перелива.
        context.FillRectangle(new SolidColorBrush(Color.Parse("#8C0A0C10")), new Rect(0, 0, w, h));

        // Блик: широкая белая полоса по диагонали. Именно он читается как «стекло», а не «градиент».
        var sheen = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.05, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.75, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.Parse("#00FFFFFF"), 0),
                new GradientStop(Color.Parse("#12FFFFFF"), 0.42),
                new GradientStop(Color.Parse("#05FFFFFF"), 0.58),
                new GradientStop(Color.Parse("#00FFFFFF"), 1)
            }
        };
        context.FillRectangle(sheen, new Rect(0, 0, w, h));

        // Виньетка по краям: центр остаётся светлее, периферия уходит в тень — картинка «сочнее».
        var vignette = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.45, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.45, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.78, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.78, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.Parse("#00000000"), 0),
                new GradientStop(Color.Parse("#00000000"), 0.62),
                new GradientStop(Color.Parse("#40000000"), 1)
            }
        };
        context.FillRectangle(vignette, new Rect(0, 0, w, h));

        _ = diagonal;
    }

    private static Color WithAlpha(Color color, double alpha) =>
        Color.FromArgb((byte)Math.Clamp(alpha * 255, 0, 255), color.R, color.G, color.B);
}
