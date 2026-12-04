using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace BK;

public sealed class PageHome
{
    private readonly AppState _state;
    private readonly MainWindow _window;
    private readonly TextBlock _log = Ui.Wrap("здесь появится отчёт о загрузке", 12);

    public PageHome(AppState state, MainWindow window)
    {
        _state = state;
        _window = window;
    }

    public Control Build()
    {
        var root = new StackPanel { Spacing = 14 };
        root.Children.Add(Ui.Title("Главная", "всё считается на этом компьютере, данные никуда не уходят"));

        var actions = new WrapPanel();
        void Add(Control c)
        {
            c.Margin = new Thickness(0, 0, 8, 8);
            actions.Children.Add(c);
        }

        Add(Ui.Primary("Загрузить выгрузку 1С", () => _ = ImportOneC()));
        Add(Ui.Primary("Загрузить реестр счетов", () => _ = ImportRegistry()));
        Add(Ui.Primary("Выгрузить в Excel", () => _ = ExportExcel()));
        Add(Ui.Ghost("Сверка с 1С", () => _window.GoTo("Сверка с 1С")));
        Add(Ui.Ghost("Показатели", () => _window.GoTo("Показатели")));
        Add(Ui.Ghost("Резервная копия", () => _window.GoTo("Настройки")));
        root.Children.Add(Ui.Card(actions));

        var totals = _state.Store.Totals(_state.YearFilter);

        var first = new WrapPanel();
        first.Children.Add(Ui.Stat("Счетов за " + _state.YearText, totals["invoices"].ToString()));
        first.Children.Add(Ui.Stat("Сумма счетов", Money.Fmt(totals["sum"])));
        first.Children.Add(Ui.Stat("Оплачено", Money.Fmt(totals["paid"]), Ui.Good));
        first.Children.Add(Ui.Stat("Долг", Money.Fmt(totals["debt"]), Ui.Bad));
        root.Children.Add(first);

        var second = new WrapPanel();
        second.Children.Add(Ui.Stat("Отгрузок в 1С", totals["shipments"].ToString()));
        second.Children.Add(Ui.Stat("Сумма отгрузок 1С", Money.Fmt(totals["ship_sum"])));
        second.Children.Add(Ui.Stat("Клиентов", totals["clients"].ToString()));
        second.Children.Add(Ui.Stat("Менеджеров", totals["managers"].ToString()));
        root.Children.Add(second);

        root.Children.Add(ReconBox());
        root.Children.Add(NotesBox());
        root.Children.Add(SecurityBox());
        root.Children.Add(YearBox());
        root.Children.Add(Ui.Card(new StackPanel
        {
            Spacing = 8,
            Children = { Ui.Text("Что произошло", 13, Ui.Muted, bold: true), _log }
        }));

        return root;
    }

    /// <summary>
    /// Примечания раньше можно было написать, но негде увидеть. Теперь они на главной:
    /// перед обзвоном должников не надо лазить по счетам по одному.
    /// </summary>
    private Control NotesBox()
    {
        var notes = _state.Store.Notes(_state.YearFilter, 6);
        var total = _state.Store.NoteCount(_state.YearFilter);

        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(Ui.Text($"Примечания ({total})", 13, Ui.Muted, bold: true));

        if (total == 0)
        {
            body.Children.Add(Ui.Wrap("пока ни одного примечания. Откройте счёт в реестре и запишите, " +
                                      "что происходит с оплатой — заметка появится здесь.", 12));
            return Ui.Card(body);
        }

        foreach (var note in notes)
        {
            var line = new StackPanel { Spacing = 1 };
            line.Children.Add(Ui.Text($"№ {note.Number} от {note.Date} · {note.Client}", 12, Ui.Ink, bold: true));
            line.Children.Add(Ui.Wrap(note.Comment, 12));
            body.Children.Add(line);
        }

        if (total > notes.Count)
            body.Children.Add(Ui.Text($"…и ещё {total - notes.Count}", 12, Ui.Muted));

        body.Children.Add(Ui.Ghost("все примечания в реестре", () => _window.GoTo("Реестр счетов")));
        return Ui.Card(body);
    }

    private Control SecurityBox()
    {
        if (Auth.HasAccounts(_state.Db))
        {
            var stack = new StackPanel { Spacing = 6 };
            stack.Children.Add(Ui.Text("Защита включена", 13, Ui.Muted, bold: true));
            stack.Children.Add(Ui.Wrap(
                $"пароль спрашивается при запуске, автоблокировка через {_state.Settings.LockMinutes} мин. простоя " +
                $"(пользователь: {_state.Settings.Author})", 12));
            return Ui.Card(stack);
        }

        var body = new StackPanel { Spacing = 6 };
        body.Children.Add(Ui.Text("Пароль не заведён", 13, Ui.Muted, bold: true));
        body.Children.Add(Ui.Wrap(
            "сейчас программу может открыть любой, кто сядет за этот компьютер. Поставить пароль и " +
            "автоблокировку можно в Настройках — это две минуты.", 12));
        body.Children.Add(Ui.Ghost("завести пароль", () => _window.GoTo("Настройки")));
        return Ui.Card(body);
    }

    private Control ReconBox()
    {
        var recon = _state.Recon.Compare(_state.YearFilter);
        var chips = new WrapPanel();
        chips.Children.Add(Ui.Chip($"совпало {recon.Matched}", Ui.GoodSoft, Ui.Good));
        if (recon.Differ > 0) chips.Children.Add(Ui.Chip($"сумма расходится {recon.Differ}", Ui.WarnSoft, Ui.Warn));
        if (recon.DateShift > 0) chips.Children.Add(Ui.Chip($"даты расходятся {recon.DateShift}", Ui.WarnSoft, Ui.Warn));
        if (recon.OnlyInOneC > 0) chips.Children.Add(Ui.Chip($"только в 1С {recon.OnlyInOneC}", Ui.BadSoft, Ui.Bad));
        if (recon.OnlyInRegistry > 0) chips.Children.Add(Ui.Chip($"только в реестре {recon.OnlyInRegistry}", Ui.WarnSoft, Ui.Warn));

        return Ui.Card(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Ui.Text("Сверка 1С ↔ реестр", 13, Ui.Muted, bold: true),
                chips,
                Ui.Wrap(recon.Total == 0
                    ? "пока нечего сравнивать: нужны обе выгрузки"
                    : $"{recon.Verdict}. Разница по суммам: {Money.Fmt(recon.DiffCents)}.")
            }
        });
    }

    private Control YearBox()
    {
        var years = _state.Years;
        if (years.Count == 0)
            return Ui.Card(Ui.Wrap("В базе пока нет счетов — начните с загрузки реестра счетов."));

        var chips = new WrapPanel();
        foreach (var year in years)
        {
            var value = year;
            chips.Children.Add(YearButton(year.ToString(), year == _state.Year, () =>
            {
                _state.SetYear(value);
                _window.Reload();
            }));
        }

        chips.Children.Add(YearButton("все годы", _state.Year == 0, () =>
        {
            _state.SetYear(0);
            _window.Reload();
        }));

        return Ui.Card(new StackPanel
        {
            Spacing = 10,
            Children = { Ui.Text("Показать год", 13, Ui.Muted, bold: true), chips }
        });
    }

    private static Button YearButton(string text, bool active, Action click)
    {
        var button = new Button
        {
            Content = text,
            Margin = new Thickness(0, 0, 8, 8),
            Padding = new Thickness(16, 6),
            CornerRadius = new CornerRadius(20),
            Background = active ? Ui.Accent : Ui.AccentSoft,
            Foreground = active ? Ui.OnAccent : Ui.Accent,
            FontWeight = FontWeight.SemiBold
        };
        button.Click += (_, _) => click();
        return button;
    }

    private async Task ImportOneC()
    {
        var file = await Pick("Выгрузка из 1С", "*.xls", "*.xlsx", "*.xlsm");
        if (file is null) return;

        Write("читаю " + Path.GetFileName(file) + "…");
        var outcome = await Task.Run(() =>
        {
            try
            {
                var result = OneCImporter.Import(file);
                var saved = _state.Store.SaveOneC(file, result);
                return saved.Skipped
                    ? ("Внимание: " + Path.GetFileName(file) + " — этот файл уже загружали, дублей не создаю", false)
                    : ($"1С: загружено {result.Rows.Count} отгрузок на {Money.Fmt(result.Rows.Sum(r => r.Cents))}, лист «{result.Sheet}»", true);
            }
            catch (Exception ex)
            {
                return ("Ошибка чтения 1С: " + ex.Message, false);
            }
        });

        Write(outcome.Item1, outcome.Item2);
        _window.Reload();
    }

    private async Task ImportRegistry()
    {
        var file = await Pick("Реестр счетов", "*.xlsm", "*.xlsx", "*.xls");
        if (file is null) return;

        Write("читаю " + Path.GetFileName(file) + "…");
        var outcome = await Task.Run(() =>
        {
            try
            {
                var defs = _state.Store.ExtraFields().Select(f => new ExtraDef(f.Code, f.Title, f.Header, f.IsRatio)).ToList();
                var result = RegistryImporter.Import(file, defs);
                var saved = _state.Store.SaveRegistry(file, result);
                return saved.Skipped
                    ? ("Внимание: " + Path.GetFileName(file) + " — уже в базе", false)
                    : ($"Реестр: {saved.Message}, лист «{result.Sheet}»", true);
            }
            catch (Exception ex)
            {
                return ("Ошибка чтения реестра: " + ex.Message, false);
            }
        });

        Write(outcome.Item1, outcome.Item2);
        _window.Reload();
    }

    private async Task ExportExcel()
    {
        var name = _state.Year > 0 ? $"\u0440\u0435\u0435\u0441\u0442\u0440-{_state.Year}.xlsx" : "\u0440\u0435\u0435\u0441\u0442\u0440-\u0432\u0441\u0435-\u0433\u043e\u0434\u044b.xlsx";
        var file = await _window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "\u041a\u0443\u0434\u0430 \u0441\u043e\u0445\u0440\u0430\u043d\u0438\u0442\u044c \u0432\u044b\u0433\u0440\u0443\u0437\u043a\u0443",
            SuggestedFileName = name,
            DefaultExtension = "xlsx",
            FileTypeChoices = new[]
            {
                new FilePickerFileType("\u041a\u043d\u0438\u0433\u0430 Excel") { Patterns = new[] { "*.xlsx" } }
            }
        });
        if (file is null) return;

        var path = file.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path)) return;

        Write("\u0441\u043e\u0431\u0438\u0440\u0430\u044e \u043a\u043d\u0438\u0433\u0443\u2026");
        var outcome = await Task.Run(() =>
        {
            try
            {
                var result = Exporter.Build(_state.Db, path!, _state.YearFilter, _state.Settings.Author);
                return ($"\u0433\u043e\u0442\u043e\u0432\u043e: {Path.GetFileName(result.Path)} \u2014 \u043b\u0438\u0441\u0442\u043e\u0432 {result.Sheets}, \u0441\u0442\u0440\u043e\u043a {result.Rows}, {result.SizeBytes / 1024} \u041a\u0411", true);
            }
            catch (Exception ex)
            {
                return ("\u041d\u0435 \u0441\u043c\u043e\u0433 \u0432\u044b\u0433\u0440\u0443\u0437\u0438\u0442\u044c: " + ex.Message, false);
            }
        });

        Write(outcome.Item1, outcome.Item2);
    }

    private async Task<string?> Pick(string title, params string[] patterns)
    {
        var files = await _window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Таблицы Excel") { Patterns = patterns },
                FilePickerFileTypes.All
            }
        });
        return files.Count == 0 ? null : files[0].TryGetLocalPath();
    }

    private void Write(string text, bool ok = true)
    {
        _log.Text = $"{DateTime.Now:HH:mm}  {text}";
        _log.Foreground = ok ? Ui.Ink : Ui.Bad;
    }
}

public sealed class PageRegistry
{
    private readonly AppState _state;

    private sealed record Row(long Id, string Number, string Date, string Client, string Sum, string Pay,
        string Debt, string Manager, string Status, string Note, bool Hidden);

    private string _filter = "all";

    public PageRegistry(AppState state) => _state = state;

    public Control Build()
    {
        var root = new StackPanel { Spacing = 14 };
        root.Children.Add(Ui.Title("Реестр счетов", "как в вашем .xlsm, только без макросов — и с правкой руками"));

        var search = new TextBox { Watermark = "номер счёта, клиент или менеджер", Width = 340 };
        var counter = Ui.Text("", 13, Ui.Muted);
        var host = new ContentControl();
        var editor = new ContentControl { IsVisible = false };

        var columns = new[]
        {
            Col.Fix(130, "№ счёта", r => ((Row)r).Number),
            Col.Fix(92, "дата", r => ((Row)r).Date),
            Col.Star("клиент", r => ((Row)r).Client),
            Col.Fix(130, "сумма", r => ((Row)r).Sum, right: true),
            Col.Fix(120, "оплата", r => ((Row)r).Pay),
            Col.Fix(125, "долг", r => ((Row)r).Debt, right: true),
            Col.Fix(140, "менеджер", r => ((Row)r).Manager),
            Col.Fix(110, "статус", r => ((Row)r).Status),
            Col.Star("примечание", r => ((Row)r).Note)
        };

        void Open(Row row)
        {
            var invoice = InvoiceEditor.Load(_state.Db, row.Id);
            if (invoice is null) return;
            editor.IsVisible = true;
            editor.Content = Editor(invoice, () =>
            {
                editor.IsVisible = false;
                editor.Content = null;
                _state.Refresh();
                Refresh();
                _window?.Reload();
            });
        }

        void Refresh()
        {
            var rows = Load(search.Text, _filter);
            counter.Text = $"показано {rows.Count}";
            host.Content = rows.Count == 0
                ? Ui.Card(Ui.Wrap("ничего не нашлось — измените запрос или загрузите реестр на главной"))
                : Table.Build(columns, rows.Cast<object>().ToList(), onPick: item =>
                {
                    if (item is Row row) Open(row);
                });
        }

        search.TextChanged += (_, _) => Guard.Post("реестр: поиск", Refresh);

        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        line.Children.Add(search);
        line.Children.Add(counter);
        line.Children.Add(Ui.Chip(_state.YearText, Ui.AccentSoft, Ui.Accent));

        var filters = new WrapPanel();
        void Filter(string key, string title)
        {
            var active = _filter == key;
            var button = new Button
            {
                Content = title,
                Padding = new Thickness(14, 5),
                CornerRadius = new CornerRadius(20),
                Margin = new Thickness(0, 8, 8, 0),
                Background = active ? Ui.Accent : Ui.AccentSoft,
                Foreground = active ? Ui.OnAccent : Ui.Accent,
                FontWeight = FontWeight.SemiBold
            };
            var target = key;
            button.Click += (_, _) => Guard.Run("фильтр реестра", () =>
            {
                _filter = target;
                Guard.Post("реестр: фильтр", () =>
                {
                    RenderFilters();
                    Refresh();
                });
            });
            filters.Children.Add(button);
        }

        void RenderFilters()
        {
            filters.Children.Clear();
            var notes = _state.Store.NoteCount(_state.YearFilter);
            var hidden = _state.Store.HiddenCount();
            Filter("all", "все счета");
            Filter("notes", $"с примечаниями ({notes})");
            Filter("hidden", $"скрытые ({hidden})");
        }

        var bar = new StackPanel { Spacing = 0 };
        bar.Children.Add(line);
        bar.Children.Add(filters);
        RenderFilters();

        root.Children.Add(Ui.Card(bar));
        root.Children.Add(editor);
        root.Children.Add(host);
        Refresh();
        return root;
    }

    private MainWindow? _window;

    public PageRegistry With(MainWindow window)
    {
        _window = window;
        return this;
    }

    /// <summary>
    /// Карточка правки: слева то, что было, справа то, что будет. Ничего не сохраняется,
    /// пока бухгалтер не нажмёт «Сохранить», — и каждое изменение попадает в журнал.
    /// </summary>
    private Control Editor(InvoiceEdit invoice, Action done)
    {
        var sum = new TextBox { Text = (invoice.Cents / 100m).ToString("0.00"), Width = 140 };
        var pay = new TextBox { Text = (invoice.PayCents / 100m).ToString("0.00"), Width = 140 };
        var debt = new TextBox { Text = (invoice.DebtCents / 100m).ToString("0.00"), Width = 140 };
        var status = new ComboBox
        {
            Width = 170,
            ItemsSource = new[] { "не оплачен", "частично", "оплачен", "взаимозачёт", "списан" },
            SelectedIndex = 0
        };
        var manager = new TextBox { Text = invoice.Manager, Width = 170 };
        var comment = new TextBox { Text = invoice.Comment, Watermark = "примечание", MinWidth = 260 };
        var verdict = Ui.Text("", 12, Ui.Muted);

        var known = new[] { "не оплачен", "частично", "оплачен", "взаимозачёт", "списан" };
        var at = Array.FindIndex(known, k => string.Equals(k, invoice.PayStatus.Trim(), StringComparison.OrdinalIgnoreCase));
        if (at >= 0) status.SelectedIndex = at;
        else if (!string.IsNullOrWhiteSpace(invoice.PayStatus))
        {
            var list = known.ToList();
            list.Insert(0, invoice.PayStatus.Trim());
            status.ItemsSource = list;
            status.SelectedIndex = 0;
        }

        Control Line(string label, Control control)
        {
            var stack = new StackPanel { Spacing = 4 };
            stack.Children.Add(Ui.Text(label, 12, Ui.Muted));
            stack.Children.Add(control);
            return stack;
        }

        var form = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        form.Children.Add(Line("сумма, ₽", sum));
        form.Children.Add(Line("оплачено, ₽", pay));
        form.Children.Add(Line("долг, ₽ (пусто — посчитаю)", debt));
        form.Children.Add(Line("статус", status));
        form.Children.Add(Line("менеджер", manager));
        form.Children.Add(Line("примечание", comment));

        var body = new StackPanel { Spacing = 12 };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        head.Children.Add(Ui.Text($"счёт {invoice.Number} от {invoice.Date ?? "—"}", 16, Ui.Ink, bold: true));
        head.Children.Add(Ui.Chip(invoice.Client, Ui.AccentSoft, Ui.Accent));
        body.Children.Add(head);
        body.Children.Add(Ui.Wrap("правка не меняет исходный файл — она живёт в базе и в журнале, поэтому при следующей загрузке того же реестра сумма вернётся. Постоянные правки делайте в своём .xlsm.", 12));
        body.Children.Add(form);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        buttons.Children.Add(Ui.Primary("Сохранить", () =>
        {
            try
            {
                var before = InvoiceEditor.Load(_state.Db, invoice.Id) ?? invoice;
                long Parse(TextBox box, long fallback) =>
                    Money.Parse(box.Text, out var cents) ? cents : fallback;

                var cents = Parse(sum, before.Cents);
                var paid = Parse(pay, before.PayCents);
                var debtCents = string.IsNullOrWhiteSpace(debt.Text) ? InvoiceEditor.AutoDebt : Parse(debt, before.DebtCents);
                var changed = InvoiceEditor.Save(_state.Db, _state.Store, before, cents, paid, debtCents,
                    status.SelectedItem?.ToString() ?? "", comment.Text ?? "", manager.Text ?? "");

                verdict.Text = changed.Count == 0
                    ? "ничего не изменилось"
                    : "записано в журнал: " + string.Join(", ", changed);
                verdict.Foreground = changed.Count == 0 ? Ui.Muted : Ui.Good;
            }
            catch (Exception ex)
            {
                verdict.Text = "не сохранил: " + ex.Message;
                verdict.Foreground = Ui.Bad;
            }
        }));
        buttons.Children.Add(Ui.Ghost("скрыть счёт (в архив)", () =>
        {
            Guard.Run("скрыть счёт", () =>
            {
                _state.Store.SetInvoiceActive(invoice.Id, false, "скрыт из реестра");
                done();
            });
        }));
        buttons.Children.Add(Ui.Ghost("Закрыть", done));
        body.Children.Add(buttons);
        body.Children.Add(verdict);

        var history = InvoiceEditor.History(_state.Db, invoice.Id);
        if (history.Count > 0)
        {
            var log = new StackPanel { Spacing = 2 };
            log.Children.Add(Ui.Text("что уже правили", 12, Ui.Muted, bold: true));
            foreach (var note in history) log.Children.Add(Ui.Wrap(note, 11));
            body.Children.Add(log);
        }

        return Ui.Card(body);
    }

    private List<Row> Load(string? query, string filter)
    {
        var text = string.IsNullOrWhiteSpace(query) ? null : "%" + query.Trim().ToLowerInvariant() + "%";
        return _state.Db.Query("""
            SELECT i.id, i.number, i.inv_date, IFNULL(c.name,'') AS client, COALESCE(i.amount_cents,0) AS amt,
                   COALESCE(i.pay_cents,0) AS paid, IFNULL(i.pay_status,'') AS pay,
                   COALESCE(i.debt_cents,0) AS debt, IFNULL(i.manager,'') AS manager,
                   IFNULL(i.comment,'') AS note, i.is_active
            FROM invoice i LEFT JOIN counterparty c ON c.id = i.counterparty_id
            WHERE (($h = 'hidden' AND i.is_active = 0) OR ($h <> 'hidden' AND i.is_active = 1))
              AND ($h <> 'notes' OR IFNULL(TRIM(i.comment),'') <> '')
              AND ($y IS NULL OR substr(i.inv_date,1,4) = $y)
              AND ($q IS NULL OR lower(IFNULL(i.number,'')) LIKE $q OR lower(IFNULL(c.name,'')) LIKE $q
                   OR lower(IFNULL(i.manager,'')) LIKE $q)
            ORDER BY i.inv_date DESC, i.number LIMIT 1500;
            """,
            ("$y", _state.Year > 0 ? _state.Year.ToString() : null), ("$q", text), ("$h", filter))
            .Select(r => new Row(
                Convert.ToInt64(r["id"]),
                r["number"]?.ToString() ?? "",
                Short(r["inv_date"]?.ToString(), 10),
                Short(r["client"]?.ToString(), 44),
                Money.Fmt(Convert.ToInt64(r["amt"])),
                Convert.ToInt64(r["paid"]) == 0 ? "—" : Money.Fmt(Convert.ToInt64(r["paid"])),
                Convert.ToInt64(r["debt"]) == 0 ? "—" : Money.Fmt(Convert.ToInt64(r["debt"])),
                Short(r["manager"]?.ToString(), 24),
                Short(r["pay"]?.ToString(), 20),
                Short(r["note"]?.ToString(), 60),
                Convert.ToInt64(r["is_active"]) == 0))
            .ToList();
    }

    private static string Short(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? "" : value.Length <= max ? value : value[..(max - 1)] + "…";
}

public sealed class PageRecon
{
    private readonly AppState _state;

    public PageRecon(AppState state) => _state = state;

    public Control Build()
    {
        var root = new StackPanel { Spacing = 14 };
        root.Children.Add(Ui.Title("Сверка с 1С", "ключ — номер счёта; даты в двух файлах расходятся законно"));

        var result = _state.Recon.Compare(_state.YearFilter);

        var stats = new WrapPanel();
        stats.Children.Add(Ui.Stat("Совпало", result.Matched.ToString(), Ui.Good));
        stats.Children.Add(Ui.Stat("Сумма расходится", result.Differ.ToString(), Ui.Warn));
        stats.Children.Add(Ui.Stat("Даты расходятся", result.DateShift.ToString(), Ui.Warn));
        stats.Children.Add(Ui.Stat("Только в 1С", result.OnlyInOneC.ToString(), Ui.Bad));
        stats.Children.Add(Ui.Stat("Только в реестре", result.OnlyInRegistry.ToString(), Ui.Warn));
        root.Children.Add(stats);

        var money = new WrapPanel();
        money.Children.Add(Ui.Stat("Не попало в реестр", Money.Fmt(result.OnlyInOneCCents), Ui.Bad));
        money.Children.Add(Ui.Stat("Не попало в 1С", Money.Fmt(result.OnlyInRegistryCents)));
        money.Children.Add(Ui.Stat("Разница по суммам", Money.Fmt(result.DiffCents), Ui.Warn));
        root.Children.Add(money);

        var onlyProblems = new CheckBox { Content = "только расхождения", IsChecked = false };
        var note = Ui.Wrap(result.Verdict, 13, result.Problems == 0 ? Ui.Good : Ui.Warn);
        var host = new ContentControl();

        var columns = new[]
        {
            Col.Fix(135, "№ счёта", r => ((ReconRow)r).Number),
            Col.Fix(100, "дата", r => ((ReconRow)r).DateText),
            Col.Star("клиент", r => ((ReconRow)r).Counterparty),
            Col.Fix(130, "в 1С", r => ((ReconRow)r).OneCText, right: true),
            Col.Fix(130, "в реестре", r => ((ReconRow)r).RegistryText, right: true),
            Col.Fix(115, "разница", r => ((ReconRow)r).DiffText, right: true),
            Col.Star("статус", r => ((ReconRow)r).StatusTitle +
                (string.IsNullOrEmpty(((ReconRow)r).Note) ? "" : " · " + ((ReconRow)r).Note))
        };

        void Refresh()
        {
            var rows = (onlyProblems.IsChecked == true ? result.ProblemRows() : result.Rows)
                .Cast<object>().ToList();
            host.Content = rows.Count == 0
                ? Ui.Card(Ui.Wrap(result.Total == 0
                    ? "нечего сравнивать — нужны обе выгрузки: из 1С и реестр"
                    : "расхождений нет: все номера сошлись по сумме"))
                : Table.Build(columns, rows);
        }

        onlyProblems.IsCheckedChanged += (_, _) => Refresh();

        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        line.Children.Add(onlyProblems);
        line.Children.Add(note);

        root.Children.Add(Ui.Card(line));
        root.Children.Add(host);
        Refresh();
        return root;
    }
}
