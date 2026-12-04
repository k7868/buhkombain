using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace BK;

/// <summary>
/// «Отчёты и сравнение»: пользователь сам выбирает, что с чем сравнивать и как
/// это показать. Одна и та же цифра нужна в разных видах: бухгалтеру — таблица,
/// директору — полосы или круги, а иногда — несколько лет сразу на одном графике.
/// </summary>
public sealed class PageCompare
{
    private readonly AppState _state;
    private readonly ContentControl _host = new();
    private readonly StackPanel _years = new();
    private readonly StackPanel _controls = new();

    private static readonly (string Key, string Title)[] Dimensions =
    {
        ("менеджеры", "по менеджерам"),
        ("компании", "по компаниям"),
        ("месяцы", "по месяцам"),
        ("статусы", "по статусам оплаты")
    };

    private static readonly (string Key, string Title)[] Metrics =
    {
        ("сумма", "сумма счетов"),
        ("оплачено", "оплачено"),
        ("долг", "долг"),
        ("счетов", "количество счетов"),
        ("средний", "средний счёт")
    };

    private static readonly (string Key, string Title)[] Kinds =
    {
        ("Bars", "полосы"),
        ("Pies", "круги"),
        ("Lines", "линии")
    };

    public PageCompare(AppState state) => _state = state;

    public Control Build()
    {
        var root = new StackPanel { Spacing = 14 };
        root.Children.Add(Ui.Title("Отчёты и сравнение",
            "выберите, что сравниваем, за какие годы и как показать — таблица, полосы, круги или линии"));

        root.Children.Add(Ui.Card(_controls));
        root.Children.Add(Ui.Card(_years));
        root.Children.Add(_host);

        RenderControls();
        RenderYears();
        Refresh();
        return root;
    }

    // ---- панель выбора ---------------------------------------------------------

    private void RenderControls()
    {
        _controls.Children.Clear();
        _controls.Spacing = 10;

        var line = new WrapPanel();
        line.Children.Add(Label("что сравниваем"));
        line.Children.Add(Combo(Dimensions, Dim, pick =>
        {
            _state.Settings.CompareDim = pick;
            _state.Settings.Save();
            Refresh();
        }, 210));

        line.Children.Add(Label("что считаем"));
        line.Children.Add(Combo(Metrics, Metric, pick =>
        {
            _state.Settings.CompareMetric = pick;
            _state.Settings.Save();
            Refresh();
        }, 200));

        line.Children.Add(Label("вид"));
        line.Children.Add(Combo(Kinds, _state.Settings.CompareKind, pick =>
        {
            _state.Settings.CompareKind = pick;
            _state.Settings.Save();
            Refresh();
        }, 150));

        var showAll = new CheckBox
        {
            Content = "показать все строки (не только 15 крупнейших)",
            IsChecked = _state.Settings.CompareAll,
            Margin = new Thickness(12, 6, 0, 0)
        };
        showAll.IsCheckedChanged += (_, _) =>
        {
            _state.Settings.CompareAll = showAll.IsChecked == true;
            _state.Settings.Save();
            Guard.Post("отчёты: строки", Refresh);
        };
        line.Children.Add(showAll);

        _controls.Children.Add(line);
        _controls.Children.Add(Ui.Wrap(
            "Подсказка: круги показывают доли и работают для одного года — берётся первый выбранный. " +
            "Линии и полосы показывают несколько лет сразу. Что вы выберете, программа запомнит.", 12));
    }

    private static Control Label(string text) =>
        new Border { Child = Ui.Text(text, 12, Ui.Muted), Margin = new Thickness(0, 8, 6, 0) };

    private static Control Combo((string Key, string Title)[] options, string current, Action<string> pick, double width)
    {
        var box = new ComboBox
        {
            Width = width,
            ItemsSource = options.Select(o => o.Title).ToList(),
            SelectedIndex = Math.Max(0, Array.FindIndex(options, o => o.Key == current)),
            Margin = new Thickness(0, 0, 18, 0)
        };
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex < 0) return;
            var key = options[box.SelectedIndex].Key;
            if (key == current) return;
            current = key;
            // Меню ещё держит фокус — перестраиваем экран следующим проходом.
            Guard.Post("отчёты: выбор", () => pick(key));
        };
        return box;
    }

    // ---- годы ------------------------------------------------------------------

    private void RenderYears()
    {
        _years.Children.Clear();
        _years.Spacing = 8;
        _years.Children.Add(Ui.Text("какие годы сравниваем", 13, Ui.Muted, bold: true));

        var all = _state.Years;
        if (all.Count == 0)
        {
            _years.Children.Add(Ui.Wrap("в базе пока нет счетов — сначала загрузите реестр или добавьте счёт вручную"));
            return;
        }

        var selected = SelectedYears();
        var chips = new WrapPanel();

        foreach (var year in all)
        {
            var value = year;
            var active = selected.Contains(value);
            var button = new Button
            {
                Content = value.ToString(),
                Margin = new Thickness(0, 0, 8, 8),
                Padding = new Thickness(16, 6),
                CornerRadius = new CornerRadius(20),
                Background = active ? Ui.Accent : Ui.AccentSoft,
                Foreground = active ? Ui.OnAccent : Ui.Accent,
                FontWeight = FontWeight.SemiBold
            };
            button.Click += (_, _) =>
            {
                var now = SelectedYears();
                if (now.Contains(value)) now.Remove(value); else now.Add(value);
                if (now.Count == 0) return;
                _state.Settings.CompareYears = string.Join(",", now.OrderBy(y => y));
                _state.Settings.Save();
                Guard.Post("отчёты: годы", () =>
                {
                    RenderYears();
                    Refresh();
                });
            };
            chips.Children.Add(button);
        }

        chips.Children.Add(Ui.Ghost("сбросить (все годы)", () =>
        {
            _state.Settings.CompareYears = "";
            _state.Settings.Save();
            Guard.Post("отчёты: сброс лет", () =>
            {
                RenderYears();
                Refresh();
            });
        }));

        _years.Children.Add(chips);
    }

    private List<int> SelectedYears()
    {
        var all = _state.Years;
        var raw = _state.Settings.CompareYears;
        if (string.IsNullOrWhiteSpace(raw)) return all.ToList();

        var picked = raw.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => int.TryParse(s.Trim(), out var y) ? y : 0)
            .Where(y => y > 0 && all.Contains(y))
            .Distinct()
            .OrderByDescending(y => y)
            .ToList();

        return picked.Count > 0 ? picked : all.ToList();
    }

    // ---- данные и отрисовка ----------------------------------------------------

    private sealed record Row(string Label, Dictionary<int, double> ByYear)
    {
        public double Total => ByYear.Values.Sum();
    }

    private string Dim => string.IsNullOrWhiteSpace(_state.Settings.CompareDim) ? "менеджеры" : _state.Settings.CompareDim;
    private string Metric => string.IsNullOrWhiteSpace(_state.Settings.CompareMetric) ? "сумма" : _state.Settings.CompareMetric;
    private string KindKey => string.IsNullOrWhiteSpace(_state.Settings.CompareKind) ? "Bars" : _state.Settings.CompareKind;
    private ChartKind Kind => KindKey switch
    {
        "Pies" => ChartKind.Pies,
        "Lines" => ChartKind.Lines,
        _ => ChartKind.Bars
    };
    private bool IsMoney => Metric != "счетов";

    private void Refresh()
    {
        Guard.Run("отчёты", () =>
        {
            var years = SelectedYears();
            if (years.Count == 0)
            {
                _host.Content = Ui.Card(Ui.Wrap("нет данных за выбранные годы"));
                return;
            }

            var rows = Load(years);
            if (rows.Count == 0)
            {
                _host.Content = Ui.Card(Ui.Wrap("за выбранные годы данных нет"));
                return;
            }

            var parts = new StackPanel { Spacing = 14 };
            parts.Children.Add(Chart(rows, years));
            parts.Children.Add(TableBlock(rows, years));
            parts.Children.Add(Footer(rows, years));
            _host.Content = parts;
        });
    }

    private List<Row> Load(List<int> years)
    {
        var group = Dim switch
        {
            "компании" => "IFNULL(NULLIF(TRIM(c.name),''),'(без компании)')",
            "месяцы" => "substr(i.inv_date,6,2)",
            "статусы" => "IFNULL(NULLIF(TRIM(i.pay_status),''),'(статус не указан)')",
            _ => "IFNULL(NULLIF(TRIM(i.manager),''),'(менеджер не указан)')"
        };

        var measure = Metric switch
        {
            "оплачено" => "COALESCE(SUM(i.pay_cents),0)",
            "долг" => "COALESCE(SUM(i.debt_cents),0)",
            "счетов" => "COUNT(*)",
            "средний" => "COALESCE(AVG(i.amount_cents),0)",
            _ => "COALESCE(SUM(i.amount_cents),0)"
        };

        var inList = string.Join(",", years.Select(y => "'" + y.ToString(CultureInfo.InvariantCulture) + "'"));
        var sql = $"""
            SELECT {group} AS label, substr(i.inv_date,1,4) AS y, {measure} AS v
            FROM invoice i LEFT JOIN counterparty c ON c.id = i.counterparty_id
            WHERE i.is_active = 1 AND substr(i.inv_date,1,4) IN ({inList})
            GROUP BY label, y;
            """;

        var raw = _state.Db.Query(sql);
        var map = new Dictionary<string, Dictionary<int, double>>();

        foreach (var line in raw)
        {
            var label = line["label"]?.ToString() ?? "";
            if (label.Length == 0) label = "(пусто)";
            if (!map.TryGetValue(label, out var yearsMap))
                map[label] = yearsMap = new Dictionary<int, double>();

            var year = int.TryParse(line["y"]?.ToString(), out var parsed) ? parsed : 0;
            var value = Convert.ToDouble(line["v"], CultureInfo.InvariantCulture);
            if (IsMoney) value /= 100.0;          // копейки → рубли
            yearsMap[year] = value;
        }

        var rows = map.Select(kv => new Row(kv.Key, kv.Value)).ToList();
        rows = Dim == "месяцы"
            ? rows.OrderBy(r => r.Label).ToList()
            : rows.OrderByDescending(r => r.Total).ToList();

        if (!_state.Settings.CompareAll && Dim != "месяцы") rows = rows.Take(15).ToList();
        return rows;
    }

    private Control Chart(List<Row> rows, List<int> years)
    {
        var order = rows.Select(r => r.Label).ToList();
        var source = Kind == ChartKind.Pies ? years.Take(1).ToList() : years;
        var series = new List<ChartSeries>();

        for (var i = 0; i < source.Count; i++)
        {
            var year = source[i];
            var items = order.Select(label =>
            {
                var row = rows.First(r => r.Label == label);
                return new ChartItem(label, row.ByYear.TryGetValue(year, out var v) ? v : 0);
            }).ToList();

            series.Add(new ChartSeries(year.ToString(), ChartView.ColorFor(i), items));
        }

        var chart = new ChartView
        {
            Kind = Kind,
            Series = series,
            IsMoney = IsMoney,
            Unit = IsMoney ? "₽" : "шт"
        };

        var head = new StackPanel { Spacing = 2 };
        head.Children.Add(Ui.Text($"«{MetricTitle(Metric)}» {DimTitle(Dim)}", 14, Ui.Ink, bold: true));
        head.Children.Add(Ui.Wrap(Kind == ChartKind.Pies
            ? $"доли за {source[0]} год"
            : $"{string.Join(", ", source.OrderByDescending(y => y))} — на одной картинке", 12));

        return Ui.Card(new StackPanel { Spacing = 10, Children = { head, chart } });
    }

    private Control TableBlock(List<Row> rows, List<int> years)
    {
        var columns = new List<Col> { Col.Star("название", r => ((Row)r).Label) };

        foreach (var year in years.OrderByDescending(y => y))
        {
            var value = year;
            columns.Add(Col.Fix(130, value.ToString(), r =>
            {
                var row = (Row)r;
                return row.ByYear.TryGetValue(value, out var v) ? Show(v) : "—";
            }, right: true));
        }

        if (years.Count > 1)
        {
            columns.Add(Col.Fix(130, "изменение", r =>
            {
                var row = (Row)r;
                var newest = years.Max();
                var oldest = years.Min();
                var a = row.ByYear.TryGetValue(oldest, out var va) ? va : 0;
                var b = row.ByYear.TryGetValue(newest, out var vb) ? vb : 0;
                if (Math.Abs(a) < 0.01) return b > 0 ? "было 0" : "—";
                var delta = (b - a) / Math.Abs(a) * 100;
                return (delta >= 0 ? "+" : "−") + Math.Abs(delta).ToString("0.#", CultureInfo.GetCultureInfo("ru-RU")) + "%";
            }, right: true));
        }

        columns.Add(Col.Fix(140, "итого", r => Show(((Row)r).Total), right: true));

        return Ui.Card(new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Ui.Text("таблица", 13, Ui.Muted, bold: true),
                Table.Build(columns, rows.Cast<object>().ToList(), height: 28, maxHeight: 460)
            }
        });
    }

    private Control Footer(List<Row> rows, List<int> years)
    {
        var stats = new WrapPanel();
        foreach (var year in years.OrderByDescending(y => y))
        {
            var total = rows.Sum(r => r.ByYear.TryGetValue(year, out var v) ? v : 0);
            stats.Children.Add(Ui.Stat(year.ToString(), Show(total), Ui.Accent));
        }
        stats.Children.Add(Ui.Stat("строк в отчёте", rows.Count.ToString()));

        return Ui.Card(new StackPanel
        {
            Spacing = 10,
            Children =
            {
                stats,
                Ui.Wrap("«Изменение» считается между самым старым и самым новым выбранным годом. " +
                        "Если год выбран один, колонка не показывается.", 12)
            }
        });
    }

    private string Show(double value) =>
        Metric == "счетов"
            ? value.ToString("0", CultureInfo.GetCultureInfo("ru-RU"))
            : Money.Fmt((long)Math.Round(value * 100));

    private static string MetricTitle(string key) => Metrics.FirstOrDefault(m => m.Key == key).Title ?? key;
    private static string DimTitle(string key) => Dimensions.FirstOrDefault(d => d.Key == key).Title ?? key;
}
