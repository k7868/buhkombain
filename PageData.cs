using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace BK;

/// <summary>
/// «Ввод данных» — то, ради чего люди обычно и держатся за Excel: возможность
/// дописать руками. Здесь можно завести счёт, менеджера и компанию, не трогая
/// никаких таблиц. Всё попадает в тот же журнал правок с автором и временем.
/// </summary>
public sealed class PageData
{
    private readonly AppState _state;
    private readonly ContentControl _managersHost = new();
    private readonly ContentControl _companiesHost = new();

    public PageData(AppState state) => _state = state;

    public Control Build()
    {
        var root = new StackPanel { Spacing = 14 };
        root.Children.Add(Ui.Title("Ввод данных",
            "добавить счёт, менеджера или компанию прямо здесь — без Excel"));

        root.Children.Add(InvoiceForm());
        root.Children.Add(Ui.Card(_managersHost));
        root.Children.Add(Ui.Card(_companiesHost));

        RefreshManagers();
        RefreshCompanies();
        return root;
    }

    // ---- новый счёт -------------------------------------------------------------

    private Control InvoiceForm()
    {
        var number = new TextBox { Watermark = "номер счёта", Width = 170 };
        var date = new TextBox { Watermark = "дд.мм.гггг", Width = 130, Text = DateTime.Today.ToString("dd.MM.yyyy") };
        var companyPick = new ComboBox { Width = 300, ItemsSource = _state.Store.Counterparties().Select(c => c.Name).ToList() };
        var company = new TextBox { Watermark = "или впишите новую компанию", Width = 300 };
        var managerPick = new ComboBox { Width = 200, ItemsSource = _state.Store.Managers() };
        var manager = new TextBox { Watermark = "или нового", Width = 200 };
        var sum = new TextBox { Watermark = "125 000,50", Width = 200 };
        var paid = new TextBox { Watermark = "0", Width = 160 };
        var status = new TextBox { Watermark = "например: оплачен", Width = 200 };
        var comment = new TextBox { Watermark = "примечание к счёту", Width = 420 };

        companyPick.SelectionChanged += (_, _) =>
        {
            if (companyPick.SelectedItem is string picked) company.Text = picked;
        };
        managerPick.SelectionChanged += (_, _) =>
        {
            if (managerPick.SelectedItem is string picked) manager.Text = picked;
        };

        var feedback = Ui.Wrap("", 12);

        var fields = new WrapPanel();
        fields.Children.Add(Labeled("счёт", number));
        fields.Children.Add(Labeled("дата", date));
        fields.Children.Add(Labeled("статус оплаты", status));

        var fields2 = new WrapPanel();
        fields2.Children.Add(Labeled("компания из списка", companyPick));
        fields2.Children.Add(Labeled("или новая", company));

        var fields3 = new WrapPanel();
        fields3.Children.Add(Labeled("менеджер из списка", managerPick));
        fields3.Children.Add(Labeled("или новый", manager));

        var fields4 = new WrapPanel();
        fields4.Children.Add(Labeled("сумма", sum));
        fields4.Children.Add(Labeled("оплачено", paid));
        fields4.Children.Add(Labeled("примечание", comment));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        buttons.Children.Add(Ui.Primary("добавить счёт", () => Guard.Run("ввод счёта", () =>
        {
            if (!Money.Parse(sum.Text, out var cents) || cents <= 0)
                throw new ArgumentException("сумму не понял — напишите, например, 125 000,50");

            long pay = 0;
            if (!string.IsNullOrWhiteSpace(paid.Text) && !Money.Parse(paid.Text, out pay))
                throw new ArgumentException("оплату не понял — оставьте пустой, если не оплачено");

            var day = ParseDate(date.Text);
            _state.Store.CreateInvoice(
                number.Text ?? "",
                day?.ToString("yyyy-MM-dd"),
                company.Text ?? "",
                manager.Text ?? "",
                cents, pay, null,
                status.Text ?? "",
                comment.Text ?? "");

            feedback.Text = $"готово: счёт {number.Text?.Trim()} на {Money.Fmt(cents)} добавлен";
            feedback.Foreground = Ui.Good;

            number.Text = "";
            sum.Text = "";
            paid.Text = "";
            comment.Text = "";
            _state.Refresh();

            Guard.Post("ввод: списки", () =>
            {
                companyPick.ItemsSource = _state.Store.Counterparties().Select(c => c.Name).ToList();
                managerPick.ItemsSource = _state.Store.Managers();
            });
        })));

        buttons.Children.Add(Ui.Ghost("очистить форму", () =>
        {
            number.Text = sum.Text = paid.Text = status.Text = comment.Text = company.Text = manager.Text = "";
            feedback.Text = "";
        }));

        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(Ui.Text("Новый счёт", 15, Ui.Ink, bold: true));
        body.Children.Add(Ui.Wrap("номер и дата вместе должны быть уникальны: если такой счёт уже есть, " +
                                  "программа не даст создать второй и попросит править существующий.", 12));
        body.Children.Add(fields);
        body.Children.Add(fields2);
        body.Children.Add(fields3);
        body.Children.Add(fields4);
        body.Children.Add(buttons);
        body.Children.Add(feedback);

        return Ui.Card(body);
    }

    private static Control Labeled(string title, Control control)
    {
        var stack = new StackPanel { Spacing = 3, Margin = new Thickness(0, 0, 12, 8) };
        stack.Children.Add(Ui.Text(title, 12, Ui.Muted));
        stack.Children.Add(control);
        return stack;
    }

    private static DateTime? ParseDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var formats = new[] { "dd.MM.yyyy", "d.M.yyyy", "yyyy-MM-dd", "dd/MM/yyyy" };
        if (DateTime.TryParseExact(text.Trim(), formats, null,
                System.Globalization.DateTimeStyles.None, out var parsed))
            return parsed;

        if (DateTime.TryParse(text.Trim(), out parsed)) return parsed;
        throw new ArgumentException("дату не понял — напишите дд.мм.гггг");
    }

    // ---- менеджеры --------------------------------------------------------------

    private void RefreshManagers()
    {
        Guard.Run("менеджеры", () =>
        {
            var body = new StackPanel { Spacing = 10 };
            body.Children.Add(Ui.Text("Менеджеры", 15, Ui.Ink, bold: true));
            body.Children.Add(Ui.Wrap(
                "Список нужен, чтобы в отчётах «Иванов», «Иванов И.И.» и «иванов» не считались тремя разными людьми. " +
                "Скрытый менеджер остаётся в старых счетах, но перестаёт предлагаться в выборе.", 12));

            var input = new TextBox { Watermark = "фамилия или имя", Width = 280 };
            var feedback = Ui.Wrap("", 12);

            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            row.Children.Add(input);
            row.Children.Add(Ui.Primary("добавить", () => Guard.Run("добавить менеджера", () =>
            {
                _state.Store.AddManager(input.Text ?? "");
                input.Text = "";
                feedback.Text = "менеджер добавлен";
                feedback.Foreground = Ui.Good;
                Guard.Post("менеджеры: обновление", RefreshManagers);
            })));
            body.Children.Add(row);
            body.Children.Add(feedback);

            var all = _state.Store.Managers(onlyActive: false);
            var active = _state.Store.Managers();

            if (all.Count == 0)
            {
                body.Children.Add(Ui.Wrap("пока ни одного менеджера — добавьте первого"));
            }
            else
            {
                var chips = new WrapPanel();
                foreach (var name in all)
                {
                    var isActive = active.Contains(name);
                    var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                    line.Children.Add(Ui.Text(name, 13, isActive ? Ui.Good : Ui.Muted, bold: true));

                    var toggle = Ui.Text(isActive ? "скрыть" : "вернуть", 11, Ui.Accent);
                    toggle.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);

                    var captured = name;
                    var wasActive = isActive;
                    toggle.PointerPressed += (_, _) => Guard.Run("менеджер: видимость", () =>
                    {
                        _state.Store.SetManagerActive(captured, !wasActive);
                        Guard.Post("менеджеры: обновление", RefreshManagers);
                    });

                    line.Children.Add(toggle);
                    chips.Children.Add(new Border
                    {
                        Background = isActive ? Ui.GoodSoft : Ui.HeaderBg,
                        CornerRadius = new CornerRadius(20),
                        Padding = new Thickness(12, 5),
                        Margin = new Thickness(0, 0, 8, 8),
                        Child = line
                    });
                }
                body.Children.Add(chips);
            }

            _managersHost.Content = body;
        });
    }

    // ---- компании ---------------------------------------------------------------

    private void RefreshCompanies()
    {
        Guard.Run("компании", () =>
        {
            var body = new StackPanel { Spacing = 10 };
            body.Children.Add(Ui.Text("Компании", 15, Ui.Ink, bold: true));
            body.Children.Add(Ui.Wrap(
                "Компания появляется сама, когда вы загружаете реестр или вводите счёт. " +
                "Здесь можно добавить её заранее или поправить название, если в Excel оно было с опечаткой — " +
                "переименование пройдёт по всем счетам сразу.", 12));

            var input = new TextBox { Watermark = "название компании", Width = 320 };
            var feedback = Ui.Wrap("", 12);
            var renameFrom = new TextBox { Watermark = "старое название", Width = 250 };
            var renameTo = new TextBox { Watermark = "новое название", Width = 250 };

            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            row.Children.Add(input);
            row.Children.Add(Ui.Primary("добавить", () => Guard.Run("добавить компанию", () =>
            {
                _state.Store.AddCounterparty(input.Text ?? "");
                input.Text = "";
                feedback.Text = "компания добавлена";
                feedback.Foreground = Ui.Good;
                Guard.Post("компании: обновление", RefreshCompanies);
            })));
            body.Children.Add(row);

            var renameRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            renameRow.Children.Add(renameFrom);
            renameRow.Children.Add(renameTo);
            renameRow.Children.Add(Ui.Ghost("переименовать", () => Guard.Run("переименовать компанию", () =>
            {
                _state.Store.RenameCounterparty(renameFrom.Text ?? "", renameTo.Text ?? "");
                feedback.Text = "переименовано во всех счетах";
                feedback.Foreground = Ui.Good;
                renameFrom.Text = renameTo.Text = "";
                Guard.Post("компании: обновление", RefreshCompanies);
            })));
            body.Children.Add(renameRow);
            body.Children.Add(feedback);

            var companies = _state.Store.Counterparties();
            if (companies.Count == 0)
            {
                body.Children.Add(Ui.Wrap("пока ни одной компании"));
            }
            else
            {
                body.Children.Add(Ui.Text($"всего компаний: {companies.Count} " +
                                          "(показаны первые 20)", 12, Ui.Muted, bold: true));

                var preview = new StackPanel { Spacing = 2 };
                foreach (var (name, _, invoices) in companies.Take(20))
                    preview.Children.Add(Ui.Text($"{name} — счетов {invoices}", 12, Ui.Ink));
                if (companies.Count > 20)
                    preview.Children.Add(Ui.Text($"…и ещё {companies.Count - 20}", 12, Ui.Muted));
                body.Children.Add(preview);
            }

            _companiesHost.Content = body;
        });
    }
}
