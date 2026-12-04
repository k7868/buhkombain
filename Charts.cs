using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace BK;

public enum ChartKind
{
    Bars,
    Pies,
    Lines
}

public sealed record ChartItem(string Label, double Value);

public sealed record ChartSeries(string Name, Color Color, List<ChartItem> Items);

/// <summary>
/// Диаграмма, нарисованная своими руками — без внешних библиотек, чтобы сборка
/// оставалась одним файлом и ничего не тянула из интернета.
/// Полосы — сравнить значения; круги — увидеть доли; линии — увидеть, как менялось по годам.
/// </summary>
public sealed class ChartView : Control
{
    /// <summary>Цвета берём из палитры текущей темы: на тёмном фоне светлые, на светлом — насыщенные.</summary>
    public static Color ColorFor(int index)
    {
        var palette = Ui.ChartColors;
        return palette[Math.Abs(index) % palette.Length];
    }

    public ChartKind Kind { get; set; } = ChartKind.Bars;
    public List<ChartSeries> Series { get; set; } = new();
    public string Unit { get; set; } = "₽";
    public bool IsMoney { get; set; } = true;

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) || availableSize.Width < 200 ? 640 : availableSize.Width;
        return new Size(width, 340);
    }

    public override void Render(DrawingContext ctx)
    {
        var w = Bounds.Width <= 0 ? 640 : Bounds.Width;
        var h = 340.0;
        var pad = 18.0;

        if (Series.Count == 0 || Series.All(s => s.Items.Count == 0))
        {
            Draw(ctx, "нечего рисовать: выберите, что сравнивать", 13, Ui.Muted, new Point(pad, h / 2 - 8));
            return;
        }

        var plot = new Rect(pad, pad + 26, Math.Max(60, w - pad * 2), Math.Max(80, h - pad * 2 - 26 - 34));
        DrawLegend(ctx, pad, pad);

        switch (Kind)
        {
            case ChartKind.Pies: DrawPies(ctx, plot); break;
            case ChartKind.Lines: DrawLines(ctx, plot); break;
            default: DrawBars(ctx, plot); break;
        }
    }

    private void DrawLegend(DrawingContext ctx, double x, double y)
    {
        var cursor = x;
        foreach (var series in Series)
        {
            var name = series.Items.Count == 0 ? series.Name : series.Name;
            ctx.DrawRectangle(new SolidColorBrush(series.Color), null, new Rect(cursor, y + 5, 10, 10));
            var text = Fmt(name, 11, Ui.Ink);
            ctx.DrawText(text, new Point(cursor + 14, y + 2));
            cursor += 14 + text.Width + 16;
        }
    }

    private void DrawBars(DrawingContext ctx, Rect plot)
    {
        var labels = Series.SelectMany(s => s.Items.Select(i => i.Label)).Distinct().ToList();
        if (labels.Count == 0) return;

        var max = Series.SelectMany(s => s.Items).Select(i => i.Value).DefaultIfEmpty(0).Max();
        var min = Math.Min(0, Series.SelectMany(s => s.Items).Select(i => i.Value).DefaultIfEmpty(0).Min());
        if (Math.Abs(max - min) < 1e-9) max = min + 1;

        var zeroY = plot.Bottom - (0 - min) / (max - min) * plot.Height;
        ctx.DrawLine(new Pen(Ui.Line, 1), new Point(plot.Left, zeroY), new Point(plot.Right, zeroY));

        var groupWidth = plot.Width / labels.Count;
        var barWidth = Math.Max(3, Math.Min(26, (groupWidth - 10) / Math.Max(1, Series.Count)));

        for (var g = 0; g < labels.Count; g++)
        {
            var groupLeft = plot.Left + g * groupWidth;
            for (var s = 0; s < Series.Count; s++)
            {
                var item = Series[s].Items.FirstOrDefault(i => i.Label == labels[g]);
                if (item is null) continue;

                var value = item.Value;
                var top = plot.Bottom - (Math.Max(value, 0) - min) / (max - min) * plot.Height;
                var bottom = plot.Bottom - (Math.Min(value, 0) - min) / (max - min) * plot.Height;
                if (Math.Abs(bottom - top) < 1) top = bottom - 1;

                var left = groupLeft + (groupWidth - barWidth * Series.Count) / 2 + s * barWidth;
                var brush = new SolidColorBrush(Series[s].Color);
                ctx.DrawRectangle(brush, null, new Rect(left, top, Math.Max(2, barWidth - 2), Math.Max(1, bottom - top)));

                if (labels.Count <= 10)
                {
                    var caption = Compact(value);
                    var text = Fmt(caption, 10, Ui.Muted);
                    ctx.DrawText(text, new Point(left + (barWidth - 2) / 2 - text.Width / 2, top - 14));
                }
            }

            var label = labels[g].Length > 14 ? labels[g][..13] + "…" : labels[g];
            var labelText = Fmt(label, 10, Ui.Muted);
            ctx.DrawText(labelText, new Point(groupLeft + groupWidth / 2 - labelText.Width / 2, plot.Bottom + 6));
        }
    }

    private void DrawLines(DrawingContext ctx, Rect plot)
    {
        var labels = Series.SelectMany(s => s.Items.Select(i => i.Label)).Distinct().ToList();
        if (labels.Count < 2) return;

        var max = Series.SelectMany(s => s.Items).Select(i => i.Value).DefaultIfEmpty(0).Max();
        var min = Math.Min(0, Series.SelectMany(s => s.Items).Select(i => i.Value).DefaultIfEmpty(0).Min());
        if (Math.Abs(max - min) < 1e-9) max = min + 1;

        double X(int index) => plot.Left + plot.Width * index / Math.Max(1, labels.Count - 1);
        double Y(double value) => plot.Bottom - (value - min) / (max - min) * plot.Height;

        ctx.DrawLine(new Pen(Ui.Line, 1), new Point(plot.Left, Y(0)), new Point(plot.Right, Y(0)));

        foreach (var series in Series)
        {
            var points = new List<Point>();
            for (var i = 0; i < labels.Count; i++)
            {
                var item = series.Items.FirstOrDefault(x => x.Label == labels[i]);
                if (item is null) continue;
                points.Add(new Point(X(i), Y(item.Value)));
            }

            var pen = new Pen(new SolidColorBrush(series.Color), 2);
            for (var i = 1; i < points.Count; i++) ctx.DrawLine(pen, points[i - 1], points[i]);
            foreach (var point in points)
                ctx.DrawEllipse(new SolidColorBrush(series.Color), null, point, 3.5, 3.5);
        }

        for (var i = 0; i < labels.Count; i++)
        {
            var text = Fmt(labels[i], 10, Ui.Muted);
            ctx.DrawText(text, new Point(X(i) - text.Width / 2, plot.Bottom + 6));
        }
    }

    private void DrawPies(DrawingContext ctx, Rect plot)
    {
        var source = Series[0];
        var items = source.Items.Where(i => i.Value > 0).ToList();
        if (items.Count == 0) return;

        var total = items.Sum(i => i.Value);
        var radius = Math.Min(plot.Height, plot.Width * 0.45) / 2;
        var center = new Point(plot.Left + radius + 10, plot.Top + plot.Height / 2);

        var angle = -Math.PI / 2;
        var legendX = center.X + radius + 40;
        var legendY = plot.Top + 6;

        for (var i = 0; i < items.Count; i++)
        {
            var sweep = items[i].Value / total * Math.PI * 2;
            var color = ColorFor(i);
            DrawSlice(ctx, center, radius, angle, sweep, new SolidColorBrush(color));
            angle += sweep;

            ctx.DrawRectangle(new SolidColorBrush(color), null, new Rect(legendX, legendY + 3, 10, 10));
            var label = items[i].Label.Length > 26 ? items[i].Label[..25] + "…" : items[i].Label;
            var text = Fmt($"{label} — {Compact(items[i].Value)} ({items[i].Value / total * 100:0.#}%)", 11, Ui.Ink);
            ctx.DrawText(text, new Point(legendX + 16, legendY));
            legendY += 18;
        }
    }

    private static void DrawSlice(DrawingContext ctx, Point center, double radius, double start, double sweep, IBrush brush)
    {
        if (sweep >= Math.PI * 2 - 0.001)
        {
            ctx.DrawEllipse(brush, new Pen(Brushes.White, 1), center, radius, radius);
            return;
        }

        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            var from = new Point(center.X + radius * Math.Cos(start), center.Y + radius * Math.Sin(start));
            var to = new Point(center.X + radius * Math.Cos(start + sweep), center.Y + radius * Math.Sin(start + sweep));
            g.BeginFigure(center, true);
            g.LineTo(from);
            g.ArcTo(to, new Size(radius, radius), 0, sweep > Math.PI, SweepDirection.Clockwise);
            g.LineTo(center);
            g.EndFigure(true);
        }
        ctx.DrawGeometry(brush, new Pen(Brushes.White, 1), geometry);
    }

    private FormattedText Fmt(string text, double size, IBrush brush) =>
        new(text ?? "", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily.Default), size, brush);

    private void Draw(DrawingContext ctx, string text, double size, IBrush brush, Point at) =>
        ctx.DrawText(Fmt(text, size, brush), at);

    /// <summary>Короткая подпись числа: 1,24 млн вместо 1243456,78.</summary>
    public static string Compact(double value)
    {
        var abs = Math.Abs(value);
        var sign = value < 0 ? "−" : "";
        if (abs >= 1_000_000_000) return sign + (abs / 1_000_000_000).ToString("0.##", CultureInfo.GetCultureInfo("ru-RU")) + " млрд";
        if (abs >= 1_000_000) return sign + (abs / 1_000_000).ToString("0.##", CultureInfo.GetCultureInfo("ru-RU")) + " млн";
        if (abs >= 1_000) return sign + (abs / 1_000).ToString("0.#", CultureInfo.GetCultureInfo("ru-RU")) + " тыс";
        return sign + abs.ToString("0", CultureInfo.GetCultureInfo("ru-RU"));
    }
}
