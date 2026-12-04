using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace BK;

public sealed class PageFields
{
    private readonly AppState _state;
    private readonly MainWindow? _window;

    private sealed record FieldCard(long Id, string Code, string Title, string Header, bool IsRatio, bool Active,
        long TotalCents, long Count)
    {
        public string KindTitle => IsRatio ? "коэффициент" : "деньги";
        public string TotalText => IsRatio ? "—" : Money.Fmt(TotalCents);
        public string CountText => Count.ToString();
    }

    private sealed record CellRow(string Number, string Date, string Client, string Invoice, string Value);

    public PageFields(AppState state, MainWindow? window = null)
    {
        _state = state;
        _window = window;
    }

    public Control Build()
    {
        var root = new StackPanel { Spacing = 14 };
        root.Children.Add(Ui.Title("Показатели реестра", "дополнительные колонки, которые вы ведёте своими руками"));

        var cards = Load();
        var drill = new ContentControl();

        var money = cards.Where(c => !c.IsRatio && c.TotalCents > 0).ToList();
        if (money.Count > 0)
        {
            var stats = new WrapPanel();
            foreach (var card in money.Take(4))
                stats.Children.Add(Ui.Stat(card.Title, card.TotalText, Ui.Ink));
            root.Children.Add(stats);
        }

        var grid = new WrapPanel();
        foreach (var card in cards)
        {
            var block = new StackPanel { Spacing = 6, Width = 240 };
            var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            head.Children.Add(Ui.Text(card.Title, 14, Ui.Ink, bold: true));
            head.Children.Add(Ui.Chip(card.KindTitle, card.IsRatio ? Ui.AccentSoft : Ui.WarnSoft,
                card.IsRatio ? Ui.Accent : Ui.Warn, 11));
            block.Children.Add(head);
            block.Children.Add(Ui.Text(card.TotalText, 20, card.IsRatio ? Ui.Muted : Ui.Ink, bold: true));
            block.Children.Add(Ui.Wrap($"счетов: {card.CountText} · колонка «{card.Header}»", 12));
            if (!card.Active) continue;

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            buttons.Children.Add(Ui.Ghost("счета", () => Drill(card, drill)));
            buttons.Children.Add(Ui.Ghost(card.Active ? "в архив" : "вернуть", () =>
            {
                _state.Store.SetFieldActive(card.Id, !card.Active);
                drill.Content = Ui.Card(Ui.Wrap(card.Active
                    ? $"«{card.Title}» в архиве: суммы сохранены, в итоги не идут"
                    : $"«{card.Title}» снова в работе"));
            }));
            block.Children.Add(buttons);

            grid.Children.Add(new Border
            {
                Background = Ui.Surface,
                BorderBrush = Ui.Line,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14),
                Margin = new Thickness(0, 0, 12, 12),
                Child = block
            });
        }

        root.Children.Add(Ui.Card(new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Ui.Text("Что ведём сейчас", 13, Ui.Muted, bold: true),
                Ui.Wrap("это ваши дополнительные колонки из Excel; по ним считаются итоги на Главной", 12),
                grid
            }
        }));

        var hidden = cards.Where(c => !c.Active).ToList();
        var archive = new StackPanel { Spacing = 6 };
        archive.Children.Add(Ui.Text($"Скрытые показатели ({hidden.Count})", 13, Ui.Muted, bold: true));
        archive.Children.Add(Ui.Wrap(
            "Скрыть показатель — значит перестать считать его в итогах, но не удалить. " +
            "Сами суммы остаются в базе и в истории — вернуть можно в любой момент.", 12));

        if (hidden.Count == 0)
        {
            archive.Children.Add(Ui.Wrap("пока ничего не скрыто", 12));
        }
        else
        {
            foreach (var card in hidden)
            {
                var captured = card;
                var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                line.Children.Add(Ui.Text(card.Title, 13, Ui.Muted, bold: true));
                line.Children.Add(Ui.Text($"{card.CountText} счетов · колонка «{card.Header}»", 12, Ui.Muted));
                line.Children.Add(Ui.Ghost("вернуть в работу", () =>
                    Guard.Run("показатель: вернуть", () =>
                    {
                        _state.Store.SetFieldActive(captured.Id, true);
                        Guard.Post("показатели: обновление", () => _window.Reload());
                    })));
                archive.Children.Add(line);
            }
        }

        root.Children.Add(Ui.Card(archive));
        root.Children.Add(drill);
        root.Children.Add(AddBox());
        return root;
    }

    private List<FieldCard> Load()
    {
        var year = _state.Year > 0 ? _state.Year.ToString() : null;
        return _state.Db.Query("""
            SELECT f.id, f.code, f.title, f.header, f.is_ratio, f.is_active,
                   COALESCE(SUM(CASE WHEN i.is_active = 1 THEN x.amount_cents ELSE 0 END),0) AS total,
                   COALESCE(SUM(CASE WHEN i.is_active = 1 AND (x.amount_cents IS NOT NULL OR x.ratio IS NOT NULL)
                                     THEN 1 ELSE 0 END),0) AS cnt
            FROM extra_field f
            LEFT JOIN invoice_extra x ON x.field_id = f.id
            LEFT JOIN invoice i ON i.id = x.invoice_id AND ($y IS NULL OR substr(i.inv_date,1,4) = $y)
            GROUP BY f.id ORDER BY f.sort, f.id;
            """, ("$y", year))
            .Select(r => new FieldCard(
                Convert.ToInt64(r["id"]),
                r["code"]?.ToString() ?? "",
                r["title"]?.ToString() ?? "",
                r["header"]?.ToString() ?? "",
                Convert.ToInt64(r["is_ratio"]) == 1,
                Convert.ToInt64(r["is_active"]) == 1,
                Convert.ToInt64(r["total"]),
                Convert.ToInt64(r["cnt"])))
            .ToList();
    }

    private void Drill(FieldCard card, ContentControl drill)
    {
        var rows = _state.Db.Query("""
            SELECT i.number, i.inv_date, IFNULL(c.name,'') AS client, COALESCE(i.amount_cents,0) AS inv,
                   x.amount_cents, x.ratio
            FROM invoice_extra x JOIN invoice i ON i.id = x.invoice_id
            LEFT JOIN counterparty c ON c.id = i.counterparty_id
            WHERE x.field_id = $f AND i.is_active = 1
              AND ($y IS NULL OR substr(i.inv_date,1,4) = $y)
              AND (x.amount_cents IS NOT NULL OR x.ratio IS NOT NULL)
            ORDER BY i.inv_date DESC LIMIT 300;
            """, ("$f", card.Id), ("$y", _state.Year > 0 ? _state.Year.ToString() : null))
            .Select(r => new CellRow(
                r["number"]?.ToString() ?? "",
                (r["inv_date"]?.ToString() ?? "").Length >= 10 ? r["inv_date"]!.ToString()![..10] : r["inv_date"]?.ToString() ?? "",
                r["client"]?.ToString() ?? "",
                Money.Fmt(Convert.ToInt64(r["inv"])),
                r["ratio"] is null
                    ? Money.Fmt(Convert.ToInt64(r["amount_cents"] ?? 0))
                    : Convert.ToDouble(r["ratio"]).ToString("0.00") + " %"))
            .ToList();

        Control body = rows.Count == 0
            ? Ui.Wrap("по этому показателю пока нет ни одной суммы")
            : Table.Build(new[]
            {
                Col.Fix(135, "№ счёта", r => ((CellRow)r).Number),
                Col.Fix(100, "дата", r => ((CellRow)r).Date),
                Col.Star("клиент", r => ((CellRow)r).Client),
                Col.Fix(140, "сумма счёта", r => ((CellRow)r).Invoice, right: true),
                Col.Fix(140, card.IsRatio ? "коэффициент" : "показатель", r => ((CellRow)r).Value, right: true)
            }, rows.Cast<object>().ToList());

        drill.Content = Ui.Card(new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Ui.Text($"«{card.Title}» — по счетам", 15, Ui.Ink, bold: true),
                Ui.Wrap($"итого {card.TotalText} по {rows.Count} счетам"),
                body
            }
        });
    }

    private Control AddBox()
    {
        var name = new TextBox { Watermark = "например: Доставка", Width = 220 };
        var column = new TextBox { Watermark = "колонка в файле (если называется иначе)", Width = 260 };
        var kind = new ComboBox { Width = 150, SelectedIndex = 0, ItemsSource = new[] { "деньги", "коэффициент" } };
        var message = Ui.Wrap("", 12);

        void Add()
        {
            if (string.IsNullOrWhiteSpace(name.Text))
            {
                message.Text = "нужно название показателя";
                message.Foreground = Ui.Bad;
                return;
            }

            try
            {
                var added = _state.Store.AddField(name.Text!, column.Text, kind.SelectedIndex == 1);
                message.Text = $"«{added.Title}» добавлен: код {added.Code}, {(added.IsRatio ? "коэффициент" : "деньги")}";
                message.Foreground = Ui.Good;
            }
            catch (Exception ex)
            {
                message.Text = "не получилось: " + ex.Message;
                message.Foreground = Ui.Bad;
            }
        }

        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        line.Children.Add(name);
        line.Children.Add(column);
        line.Children.Add(kind);
        line.Children.Add(Ui.Primary("Добавить", Add));

        return Ui.Card(new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Ui.Text("Добавить свой показатель", 13, Ui.Muted, bold: true),
                Ui.Wrap("новый столбец подхватится при следующей загрузке реестра — ищите его по названию в шапке"),
                line, message
            }
        });
    }
}

public sealed class PageReports
{
    private readonly AppState _state;
    private readonly ContentControl _host = new();
    private readonly StackPanel _tabs = new();
    private string _current = "менеджеры";

    private static readonly (string Key, string Title)[] Tabs =
    {
        ("менеджеры", "По менеджерам"),
        ("оплата", "По статусам оплаты"),
        ("месяцы", "По месяцам"),
        ("должники", "Должники"),
        ("годы", "По годам")
    };

    public PageReports(AppState state) => _state = state;

    public Control Build()
    {
        var root = new StackPanel { Spacing = 14 };
        root.Children.Add(Ui.Title("Отчёты", "менеджеры, оплата, месяцы, должники и сравнение по годам"));
        root.Children.Add(Ui.Card(_tabs));
        root.Children.Add(_host);

        RenderTabs();
        Render();
        return root;
    }

    private void RenderTabs()
    {
        _tabs.Children.Clear();
        _tabs.Orientation = Orientation.Horizontal;
        _tabs.Spacing = 8;

        foreach (var (key, title) in Tabs)
        {
            var active = key == _current;
            var button = new Button
            {
                Content = title,
                Padding = new Thickness(14, 7),
                CornerRadius = new CornerRadius(8),
                Background = active ? Ui.Accent : Ui.AccentSoft,
                Foreground = active ? Ui.OnAccent : Ui.Accent,
                FontWeight = FontWeight.SemiBold
            };
            var target = key;
            button.Click += (_, _) =>
            {
                _current = target;
                RenderTabs();
                Render();
            };
            _tabs.Children.Add(button);
        }
    }

    private void Render()
    {
        var year = _state.YearFilter;
        _host.Content = _current switch
        {
            "менеджеры" => Lines(_state.Reports.ByManager(year), "выручка и долг по менеджерам"),
            "оплата" => Lines(_state.Reports.ByPayStatus(year), "сколько денег в каком статусе оплаты"),
            "месяцы" => Months(),
            "должники" => Lines(_state.Reports.TopDebtors(25, year), "кому звонить в первую очередь"),
            "годы" => Years(),
            _ => Ui.Wrap("раздел не выбран")
        };
    }

    private static Control Lines(List<ReportLine> lines, string subtitle)
    {
        if (lines.Count == 0)
            return Ui.Card(Ui.Wrap("за выбранный период данных нет"));

        var body = Table.Build(new[]
        {
            Col.Star("название", r => ((ReportLine)r).Title),
            Col.Fix(85, "счетов", r => ((ReportLine)r).CountText, right: true),
            Col.Fix(145, "сумма", r => ((ReportLine)r).SumText, right: true),
            Col.Fix(145, "долг", r => ((ReportLine)r).DebtText, right: true),
            Col.Fix(80, "доля", r => ((ReportLine)r).ShareText, right: true)
        }, lines.Cast<object>().ToList());

        return Ui.Card(new StackPanel
        {
            Spacing = 10,
            Children = { Ui.Text(subtitle, 13, Ui.Muted, bold: true), body }
        });
    }

    private Control Months()
    {
        var year = _state.Year > 0 ? _state.Year : DateTime.Now.Year;
        var months = _state.Reports.Monthly(year);
        var max = months.Max(m => m.SumCents);
        if (max == 0)
            return Ui.Card(Ui.Wrap($"за {year} год счетов нет"));

        var chart = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*,*,*,*,*,*,*,*,*,*"), Height = 210 };

        for (var i = 0; i < months.Count; i++)
        {
            var month = months[i];
            var bar = new Border
            {
                Height = Math.Max(3, 165.0 * month.SumCents / max),
                Width = 32,
                CornerRadius = new CornerRadius(6, 6, 0, 0),
                Background = Ui.AccentSoft,
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            if (month.SumCents > 0) bar.Background = Ui.Accent;

            var column = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Bottom };
            column.Children.Add(bar);
            column.Children.Add(new TextBlock
            {
                Text = month.MonthTitle,
                FontSize = 11,
                Foreground = Ui.Muted,
                HorizontalAlignment = HorizontalAlignment.Center
            });

            Grid.SetColumn(column, i);
            chart.Children.Add(column);
        }

        var table = Table.Build(new[]
        {
            Col.Star("месяц", r => ((MonthLine)r).MonthTitle),
            Col.Fix(150, "сумма счетов", r => ((MonthLine)r).SumText, right: true),
            Col.Fix(150, "оплачено", r => ((MonthLine)r).PaidText, right: true),
            Col.Fix(150, "долг", r => ((MonthLine)r).DebtText, right: true)
        }, months.Cast<object>().ToList(), maxHeight: 400);

        return Ui.Card(new StackPanel
        {
            Spacing = 14,
            Children =
            {
                Ui.Text($"Выручка по месяцам, {year} год", 13, Ui.Muted, bold: true),
                chart,
                table
            }
        });
    }

    private Control Years()
    {
        var years = _state.Reports.ByYear();
        if (years.Count == 0)
            return Ui.Card(Ui.Wrap("в базе нет счетов с датами"));

        var stack = new StackPanel { Spacing = 14 };
        stack.Children.Add(Ui.Text("Сравнение по годам", 13, Ui.Muted, bold: true));

        if (years.Count >= 2)
        {
            var first = years[^2];
            var last = years[^1];
            var delta = last.SumCents - first.SumCents;
            var percent = first.SumCents == 0 ? 0 : (double)delta / first.SumCents * 100;

            var line = new WrapPanel();
            line.Children.Add(Ui.Stat(first.Year.ToString(), Money.Fmt(first.SumCents)));
            line.Children.Add(Ui.Stat(last.Year.ToString(), Money.Fmt(last.SumCents)));
            line.Children.Add(Ui.Stat("изменение",
                $"{(delta >= 0 ? "+" : "−")}{Money.Fmt(Math.Abs(delta))} ({percent:+0.0;-0.0}%)",
                delta >= 0 ? Ui.Good : Ui.Bad));
            stack.Children.Add(line);
        }

        stack.Children.Add(Table.Build(new[]
        {
            Col.Fix(90, "год", r => ((YearLine)r).Year.ToString()),
            Col.Fix(95, "счетов", r => ((YearLine)r).CountText, right: true),
            Col.Fix(170, "сумма", r => ((YearLine)r).SumText, right: true),
            Col.Fix(170, "долг", r => ((YearLine)r).DebtText, right: true),
            Col.Fix(150, "средний счёт", r => ((YearLine)r).AverageText, right: true)
        }, years.Cast<object>().ToList()));

        return Ui.Card(stack);
    }
}

public sealed class PageSettings
{
    private readonly AppState _state;
    private readonly MainWindow _window;
    private readonly ContentControl _backupList = new();

    private sealed record BackupRow(string Name, string Size, string Created);
    private sealed record AuditRow(string When, string Entity, string Field, string Change, string Actor);

    public PageSettings(AppState state, MainWindow window)
    {
        _state = state;
        _window = window;
    }

    public Control Build()
    {
        var root = new StackPanel { Spacing = 14 };
        root.Children.Add(Ui.Title("Настройки", "база, автор правок, резервные копии и журнал"));

        root.Children.Add(Ui.Card(SettingsCards.Appearance(_state, _window)));
        root.Children.Add(Ui.Card(AboutDb()));
        root.Children.Add(Ui.Card(AuthorBox()));
        root.Children.Add(Ui.Card(AccountsBox()));
        root.Children.Add(Ui.Card(LockBox()));
        root.Children.Add(Ui.Card(BackupBox()));
        root.Children.Add(Ui.Card(SettingsCards.Cloud(_state, _window)));
        root.Children.Add(Ui.Card(SettingsCards.Updates(_state, _window)));
        _backupList.Content = BackupTable();
        root.Children.Add(_backupList);
        root.Children.Add(AuditBox());
        return root;
    }

    private Control AboutDb()
    {
        var path = _state.Settings.DatabasePath;
        var size = File.Exists(path) ? new FileInfo(path).Length : 0;

        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(Ui.Text("Рабочая база", 14, Ui.Ink, bold: true));
        stack.Children.Add(Ui.Wrap(path, 13, Ui.Ink));
        stack.Children.Add(Ui.Wrap(
            $"размер {size / 1024.0 / 1024.0:0.00} МБ · схема v{_state.Db.SchemaVersion} · целостность: {_state.Db.Integrity()}", 12));
        stack.Children.Add(Ui.Ghost("Открыть папку с базой", () =>
        {
            var folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(folder)) CrashWindow.Open(folder!);
        }));
        return stack;
    }

    private Control AuthorBox()
    {
        var input = new TextBox { Text = _state.Settings.Author, Width = 260 };
        var message = Ui.Wrap("этим именем подписываются правки в журнале", 12);

        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        line.Children.Add(input);
        line.Children.Add(Ui.Primary("Сохранить", () =>
        {
            var name = input.Text?.Trim();
            _state.Rename(string.IsNullOrWhiteSpace(name) ? Environment.UserName : name!);
            message.Text = "сохранено";
            message.Foreground = Ui.Good;
            _window.Reload();
        }));

        return new StackPanel
        {
            Spacing = 8,
            Children = { Ui.Text("Кто работает", 14, Ui.Ink, bold: true), line, message }
        };
    }

    // ---- учётные записи ---------------------------------------------------------

    private Control AccountsBox()
    {
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(Ui.Text("Пароль и учётные записи", 14, Ui.Ink, bold: true));

        var accounts = Auth.List(_state.Db, onlyActive: false);
        if (accounts.Count == 0)
        {
            body.Children.Add(Ui.Wrap(
                "Пароля пока нет — программа открывается сразу. Заведите учётную запись, если за компьютером " +
                "бывает кто-то ещё: тогда при запуске и после простоя будет спрашиваться пароль.", 12));
        }
        else
        {
            body.Children.Add(Ui.Wrap(
                "Пароль спрашивается при запуске и после простоя. Забыли пароль — запись можно удалить, " +
                "но тогда пропадёт и защита: данные от этого не пострадают.", 12));

            foreach (var account in accounts)
            {
                var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                line.Children.Add(Ui.Text(account.Login, 13, account.Active ? Ui.Ink : Ui.Muted, bold: true));
                line.Children.Add(Ui.Text(account.RoleTitle, 12, Ui.Muted));
                if (!account.Active) line.Children.Add(Ui.Chip("отключена", Ui.HeaderBg, Ui.Muted, 11));

                var captured = account;
                line.Children.Add(Ui.Ghost(account.Active ? "скрыть" : "вернуть", () =>
                    Guard.Run("учётка: видимость", () =>
                    {
                        Auth.SetActive(_state.Db, captured.Id, !captured.Active);
                        Guard.Post("учётки: обновление", () => _window.Reload());
                    })));

                body.Children.Add(line);
            }
        }

        var login = new TextBox { Watermark = "логин латиницей", Width = 170 };
        var display = new TextBox { Watermark = "имя для журнала", Width = 190 };
        var password = new TextBox { Watermark = "пароль", PasswordChar = '·', Width = 170 };
        var again = new TextBox { Watermark = "ещё раз", PasswordChar = '·', Width = 150 };
        var message = Ui.Wrap("", 12);

        var row = new WrapPanel();
        row.Children.Add(login);
        row.Children.Add(display);
        row.Children.Add(password);
        row.Children.Add(again);
        body.Children.Add(row);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        buttons.Children.Add(Ui.Primary("создать учётную запись", () => Guard.Run("создать учётку", () =>
        {
            if ((password.Text ?? "") != (again.Text ?? ""))
                throw new ArgumentException("пароли не совпадают");

            Auth.Create(_state.Db, login.Text ?? "", string.IsNullOrWhiteSpace(display.Text) ? login.Text ?? "" : display.Text!, password.Text ?? "");
            _state.Settings.LockEnabled = true;
            _state.Settings.Save();

            message.Text = "учётная запись создана — теперь пароль спросят при следующем запуске";
            message.Foreground = Ui.Good;
            Guard.Post("учётки: обновление", () => _window.Reload());
        })));

        buttons.Children.Add(Ui.Ghost("сменить пароль", () => Guard.Run("сменить пароль", () =>
        {
            var target = Auth.Find(_state.Db, login.Text ?? "");
            if (target is null) throw new ArgumentException("нет такой учётной записи");
            if ((password.Text ?? "") != (again.Text ?? "")) throw new ArgumentException("пароли не совпадают");
            Auth.ChangePassword(_state.Db, target.Id, password.Text ?? "");
            message.Text = "пароль изменён";
            message.Foreground = Ui.Good;
            Guard.Post("учётки: обновление", () => _window.Reload());
        })));

        body.Children.Add(buttons);
        body.Children.Add(message);
        return body;
    }

    // ---- автоблокировка ---------------------------------------------------------

    private Control LockBox()
    {
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(Ui.Text("Автоблокировка", 14, Ui.Ink, bold: true));
        body.Children.Add(Ui.Wrap(
            "Если вы отошли от ноутбука, программа закроется экраном пароля. " +
            "Отсчёт начинается заново при любом движении мыши или нажатии клавиши.", 12));

        var enabled = new CheckBox
        {
            Content = "блокировать при простое",
            IsChecked = _state.Settings.LockEnabled
        };
        var minutes = new TextBox
        {
            Text = _state.Settings.LockMinutes.ToString(),
            Width = 70
        };
        var onStart = new CheckBox
        {
            Content = "спрашивать пароль при запуске",
            IsChecked = _state.Settings.LockOnStart
        };
        var message = Ui.Wrap("", 12);

        var line = new WrapPanel();
        line.Children.Add(enabled);
        line.Children.Add(new Border
        {
            Child = Ui.Text("через, минут:", 12, Ui.Muted),
            Margin = new Thickness(10, 4, 6, 0)
        });
        line.Children.Add(minutes);
        line.Children.Add(onStart);
        body.Children.Add(line);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        buttons.Children.Add(Ui.Primary("сохранить", () => Guard.Run("автоблокировка", () =>
        {
            var parsed = int.TryParse((minutes.Text ?? "").Trim(), out var m) ? m : 0;
            if (m < 0) m = 0;
            _state.Settings.LockEnabled = enabled.IsChecked == true;
            _state.Settings.LockOnStart = onStart.IsChecked == true;
            _state.Settings.LockMinutes = m == 0 ? 15 : m;
            _state.Settings.Save();
            message.Text = _state.Settings.LockEnabled
                ? $"готово: блокировка через {_state.Settings.LockMinutes} мин. простоя"
                : "готово: автоблокировка выключена";
            message.Foreground = Ui.Good;
        })));

        buttons.Children.Add(Ui.Ghost("заблокировать сейчас", () => Guard.Run("блокировка", () => _window.Lock())));
        body.Children.Add(buttons);
        body.Children.Add(message);

        if (!Auth.HasAccounts(_state.Db))
            body.Children.Add(Ui.Wrap("пока нет ни одной учётной записи — блокировка не включится, " +
                                      "сначала создайте пароль выше", 12, Ui.Warn));
        return body;
    }

    private Control BackupBox()
    {
        var password = new TextBox { Watermark = "пароль от копии", PasswordChar = '•', Width = 240 };
        var status = Ui.Wrap("копия шифруется: на диске и в облаке лежит неразборчивый файл", 12);

        void Create()
        {
            if (string.IsNullOrWhiteSpace(password.Text) || password.Text!.Length < 6)
            {
                status.Text = "пароль должен быть не короче 6 символов";
                status.Foreground = Ui.Bad;
                return;
            }

            var pass = password.Text!;
            status.Text = "делаю снимок базы и шифрую…";
            status.Foreground = Ui.Muted;

            Task.Run(() => Backup.Create(_state.Settings.DatabasePath, pass, null, _state.Settings.BackupKeep))
                .ContinueWith(task =>
                {
                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        if (task.IsFaulted)
                        {
                            var error = task.Exception?.GetBaseException() ?? new Exception("неизвестная ошибка");
                            Program.Crash(error, "Резервная копия");
                            status.Text = "не получилось: " + error.Message;
                            status.Foreground = Ui.Bad;
                            return;
                        }

                        var result = task.Result;
                        status.Text = $"копия готова: {Path.GetFileName(result.Path)} · {result.SizeText} · " +
                                      $"счетов {result.Invoices} · {(result.Verified ? "проверена чтением" : "проверка не прошла")}";
                        status.Foreground = result.Verified ? Ui.Good : Ui.Warn;
                        password.Text = "";
                        _backupList.Content = BackupTable();
                    });
                });
        }

        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        line.Children.Add(password);
        line.Children.Add(Ui.Primary("Сделать копию", Create));
        line.Children.Add(Ui.Ghost("Открыть папку копий", () =>
        {
            Directory.CreateDirectory(_state.Settings.EffectiveBackupFolder);
            CrashWindow.Open(_state.Settings.EffectiveBackupFolder);
        }));

        return new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Ui.Text("Резервная копия", 14, Ui.Ink, bold: true),
                Ui.Wrap($"папка: {_state.Settings.EffectiveBackupFolder} · храним последние {_state.Settings.BackupKeep}", 12),
                line,
                status
            }
        };
    }

    private Control BackupTable()
    {
        var files = Backup.List(_state.Settings.EffectiveBackupFolder);
        if (files.Count == 0)
            return Ui.Card(Ui.Wrap("копий пока нет — сделайте первую, пока база новая"));

        var rows = files.Select(f => (object)new BackupRow(
            f.Name,
            $"{f.Length / 1024.0 / 1024.0:0.00} МБ",
            f.LastWriteTime.ToString("dd.MM.yyyy HH:mm"))).ToList();

        return Ui.Card(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Ui.Text($"Резервные копии ({files.Count})", 13, Ui.Muted, bold: true),
                Table.Build(new[]
                {
                    Col.Star("файл", r => ((BackupRow)r).Name),
                    Col.Fix(110, "размер", r => ((BackupRow)r).Size, right: true),
                    Col.Fix(170, "создана", r => ((BackupRow)r).Created)
                }, rows, maxHeight: 260)
            }
        });
    }

    private Control AuditBox()
    {
        var rows = _state.Db.Query("""
            SELECT at, IFNULL(actor,'') AS actor, IFNULL(entity,'') AS entity, IFNULL(field,'') AS field,
                   IFNULL(old_value,'') AS old_value, IFNULL(new_value,'') AS new_value
            FROM audit ORDER BY id DESC LIMIT 40;
            """).Select(r => (object)new AuditRow(
            r["at"]?.ToString() ?? "",
            r["entity"]?.ToString() ?? "",
            r["field"]?.ToString() ?? "",
            string.IsNullOrEmpty(r["old_value"]?.ToString())
                ? r["new_value"]?.ToString() ?? ""
                : $"{r["old_value"]} → {r["new_value"]}",
            r["actor"]?.ToString() ?? "")).ToList();

        Control body = rows.Count == 0
            ? Ui.Wrap("правок ещё не было")
            : Table.Build(new[]
            {
                Col.Fix(160, "когда", r => ((AuditRow)r).When),
                Col.Fix(140, "что", r => ((AuditRow)r).Entity),
                Col.Fix(120, "поле", r => ((AuditRow)r).Field),
                Col.Star("изменение", r => ((AuditRow)r).Change),
                Col.Fix(130, "автор", r => ((AuditRow)r).Actor)
            }, rows, maxHeight: 340);

        return Ui.Card(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Ui.Text("Журнал правок", 14, Ui.Ink, bold: true),
                Ui.Wrap("кто, когда и что поменял в суммах, показателях и справочниках", 12),
                body
            }
        });
    }
}
