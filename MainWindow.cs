using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;

namespace BK;

public sealed class MainWindow : Window
{
    private readonly AppState _state;
    private readonly ContentControl _content = new();
    private readonly ListBox _nav = new();
    private readonly StackPanel _footer = new();
    private readonly List<(string Title, Func<Control> Build)> _pages = new();

    private readonly Border _banner;
    private readonly TextBlock _bannerText;
    private readonly Grid _root;
    private readonly StackPanel _sidebarFooter;
    private readonly GlassBackground _glass = new();
    private Border _side = null!;
    private Border _host = null!;

    private DateTime _lastActivity = DateTime.UtcNow;
    private DispatcherTimer? _idle;
    private bool _locked;

    public MainWindow(AppState state)
    {
        _state = state;
        BK.Theme.Apply(BK.Theme.Parse(state.Settings.Look), Application.Current);
        Title = "BuhKombain — комбайн бухгалтера";
        Width = 1360;
        Height = 880;

        // Ярлык в заголовке окна и на панели задач — тот же рисунок, что у exe.
        try { Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://BuhKombain/app-icon.png"))); }
        catch { }
        MinWidth = 1040;
        MinHeight = 640;
        Background = Ui.Page;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _pages.Add(("Главная", () => new PageHome(_state, this).Build()));
        _pages.Add(("Реестр счетов", () => new PageRegistry(_state).With(this).Build()));
        _pages.Add(("Сверка с 1С", () => new PageRecon(_state).Build()));
        _pages.Add(("Показатели", () => new PageFields(_state, this).Build()));
        _pages.Add(("Отчёты и сравнение", () => new PageCompare(_state).Build()));
        _pages.Add(("Ввод данных", () => new PageData(_state).Build()));
        _pages.Add(("Сценарии", () => new PageScenario(_state, this).Build()));
        _pages.Add(("Обезличиватель", () => new PageAnonym(_state, this).Build()));
        _pages.Add(("Обмен с 1С", () => new PageExchange(_state, this).Build()));
        _pages.Add(("Справка", () => new PageHelp(_state).Build()));
        _pages.Add(("Настройки", () => new PageSettings(_state, this).Build()));

        _root = new Grid
        {
            Background = Ui.Page,
            ColumnDefinitions = new ColumnDefinitions("228,*"),
            RowDefinitions = new RowDefinitions("Auto,*")
        };

        // Слой «жидкого стекла» лежит под всеми панелями: в обычных темах он просто скрыт.
        Grid.SetColumn(_glass, 0);
        Grid.SetColumnSpan(_glass, 2);
        Grid.SetRow(_glass, 0);
        Grid.SetRowSpan(_glass, 2);
        _root.Children.Add(_glass);

        _side = new Border { Background = Ui.Sidebar, Child = Sidebar(out _sidebarFooter) };
        Grid.SetColumn(_side, 0);
        Grid.SetRowSpan(_side, 2);
        _root.Children.Add(_side);

        _bannerText = Ui.Wrap("", 12, Ui.Bad);
        _banner = new Border
        {
            Background = Ui.BadSoft,
            Padding = new Thickness(14, 10),
            IsVisible = false,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 12,
                Children = { _bannerText, Guard.DetailsButton() }
            }
        };
        _bannerText.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_banner, 1);
        Grid.SetRow(_banner, 0);
        _root.Children.Add(_banner);

        _host = new Border
        {
            Padding = new Thickness(22, 18),
            Child = new ScrollViewer { Content = _content }
        };
        Grid.SetColumn(_host, 1);
        Grid.SetRow(_host, 1);
        _root.Children.Add(_host);

        Content = _root;

        Guard.Install(this, _banner, _bannerText);

        _nav.ItemsSource = _pages.Select(p => p.Title).ToList();
        _nav.SelectionChanged += (_, _) => Guard.Run("меню", () =>
        {
            if (_nav.SelectedIndex >= 0 && _nav.SelectedIndex < _pages.Count)
                Show(_nav.SelectedIndex);
        });

        _nav.SelectedIndex = 0;
        Guard.Run("первый экран", () => Show(0));

        ListenActivity();
        StartIdleWatch();
        CheckLastRun();
        ApplyLook();
        UpdateCenter.StartWatch(this);

        if (Auth.HasAccounts(_state.Db) && _state.Settings.LockOnStart)
            Lock();
    }

    // ---- оформление ---------------------------------------------------------------

    /// <summary>Переключение темы на лету: перекрасить палитру и перерисовать текущий раздел.</summary>
    public void ApplyLook()
    {
        var look = BK.Theme.Parse(_state.Settings.Look);
        BK.Theme.Apply(look, Application.Current);

        // Стекло рисуем сами, целиком и непрозрачно: окно не зависит от версии Windows,
        // от системного размытия и от драйвера. Панели полупрозрачные — перелив виден сквозь них.
        Background = Ui.Page;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.None };

        _glass.IsVisible = look == Look.Glass;
        if (look == Look.Glass) _glass.Start(); else _glass.Stop();

        _root.Background = look == Look.Glass ? Brushes.Transparent : Ui.Page;
        _side.Background = Ui.Sidebar;
        _side.BorderBrush = look == Look.Glass ? Ui.CardBorder : Brushes.Transparent;
        _side.BorderThickness = look == Look.Glass ? new Thickness(0, 0, 1, 0) : new Thickness(0);
        _host.Background = Brushes.Transparent;

        if (_banner is not null) _banner.Background = Ui.BadSoft;
        _nav.Foreground = Ui.Ink;
        _nav.SelectedItem = _nav.SelectedItem;
        RefreshFooter();
        if (_nav.SelectedIndex >= 0) Show(_nav.SelectedIndex);
    }

    public void SetLook(Look look)
    {
        _state.Settings.Look = look.ToString();
        _state.Settings.Save();
        ApplyLook();
    }

    // ---- меню и страницы --------------------------------------------------------

    private Control Sidebar(out StackPanel footer)
    {
        var head = new StackPanel { Margin = new Thickness(18, 22, 18, 10), Spacing = 2 };
        head.Children.Add(Ui.Text("BuhKombain", 18, Ui.Ink, bold: true));
        head.Children.Add(Ui.Text("комбайн бухгалтера", 11, Ui.Muted));

        _nav.Background = Brushes.Transparent;
        _nav.BorderThickness = new Thickness(0);
        _nav.Margin = new Thickness(8, 6, 8, 0);

        footer = _footer;
        _footer.Margin = new Thickness(16, 0, 16, 18);
        _footer.Spacing = 4;
        RefreshFooter();

        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        Grid.SetRow(head, 0);
        Grid.SetRow(_nav, 1);
        Grid.SetRow(_footer, 2);
        grid.Children.Add(head);
        grid.Children.Add(_nav);
        grid.Children.Add(_footer);
        return grid;
    }

    private void RefreshFooter()
    {
        _footer.Children.Clear();
        _footer.Children.Add(new Border { Height = 1, Background = Ui.Line, Margin = new Thickness(0, 0, 0, 8) });
        _footer.Children.Add(Ui.Text("год: " + _state.YearText, 12, Ui.Muted));
        _footer.Children.Add(Ui.Text("правки: " + _state.Settings.Author, 12, Ui.Muted));

        if (UpdateCenter.Available is { } fresh)
        {
            var badge = new Button
            {
                Content = "обновление " + fresh.Version,
                Background = Ui.Accent,
                Foreground = Ui.OnAccent,
                CornerRadius = new CornerRadius(20),
                Padding = new Thickness(10, 4),
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 6)
            };
            badge.Click += (_, _) => GoTo("Настройки");
            _footer.Children.Add(badge);
        }

        var lockButton = Ui.Text("заблокировать", 11, Ui.Accent);
        lockButton.Cursor = new Cursor(StandardCursorType.Hand);
        lockButton.PointerPressed += (_, _) => Guard.Run("блокировка", Lock);
        _footer.Children.Add(lockButton);
    }

    public void Show(int index)
    {
        if (index < 0 || index >= _pages.Count) return;
        var page = _pages[index];

        try
        {
            _content.Content = page.Build();
        }
        catch (Exception ex)
        {
            Guard.Report(ex, page.Title);
            _content.Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    Ui.Text("Раздел не открылся", 18, Ui.Bad, bold: true),
                    Ui.Wrap(ex.Message, 13),
                    Ui.Wrap("Остальные разделы работают. Подробности: " + Program.LogPath, 12)
                }
            };
        }

        RefreshFooter();
    }

    /// <summary>
    /// Перерисовать текущий раздел. Всегда через очередь интерфейса: если вызвать
    /// это прямо из обработчика клика, мы уничтожим кнопку, которая этот клик
    /// обрабатывает, — и окно закроется.
    /// </summary>
    public void Reload() =>
        Guard.Post("перерисовка", () =>
        {
            _state.Refresh();
            if (_nav.SelectedIndex >= 0) Show(_nav.SelectedIndex);
        });

    public void GoTo(string title)
    {
        var index = _pages.FindIndex(p => p.Title == title);
        if (index >= 0 && index != _nav.SelectedIndex) _nav.SelectedIndex = index;
        else if (index >= 0) Show(index);
    }

    public string PageTitle(int index) =>
        index >= 0 && index < _pages.Count ? _pages[index].Title : "раздел";

    public int PageCount => _pages.Count;

    public AppState State => _state;

    /// <summary>Обновляет подвал из фоновой проверки обновлений (вызывается из другого потока).</summary>
    public void RefreshFooterPublic() => Guard.Post("значок обновления", RefreshFooter);

    // ---- блокировка -------------------------------------------------------------

    private void ListenActivity()
    {
        void Touch(object? _, EventArgs __) => _lastActivity = DateTime.UtcNow;
        AddHandler(PointerMovedEvent, (_, e) => Touch(null, e), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, (_, e) => Touch(null, e), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, (_, e) => Touch(null, e), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(PointerWheelChangedEvent, (_, e) => Touch(null, e), Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private void StartIdleWatch()
    {
        _idle?.Stop();
        _idle = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _idle.Tick += (_, _) => Guard.Run("автоблокировка", () =>
        {
            if (_locked) return;

            var minutes = _state.Settings.LockMinutes;
            if (!_state.Settings.LockEnabled || minutes <= 0) return;
            if (!Auth.HasAccounts(_state.Db)) return;

            if (DateTime.UtcNow - _lastActivity >= TimeSpan.FromMinutes(minutes))
                Lock();
        });
        _idle.Start();
    }

    public void Lock()
    {
        if (_locked) return;
        if (!Auth.HasAccounts(_state.Db))
        {
            _state.Settings.LockEnabled = false;
            _state.Settings.Save();
            Show(8);
            return;
        }

        _locked = true;
        Content = new LockScreen(_state, _state.Settings.LastLogin, name =>
        {
            _state.Settings.LastLogin = name;
            _state.Settings.Save();
            Unlock();
        });
    }

    private void Unlock()
    {
        _locked = false;
        _lastActivity = DateTime.UtcNow;
        Content = _root;
        RefreshFooter();
        Guard.Post("после разблокировки", () => Show(Math.Max(0, _nav.SelectedIndex)));
    }

    // ---- аварийное завершение ----------------------------------------------------

    private static string FlagPath => Path.Combine(Folders.LogDir, "running.flag");

    private void CheckLastRun()
    {
        try
        {
            if (File.Exists(FlagPath))
            {
                var when = File.GetLastWriteTime(FlagPath);
                _bannerText.Text =
                    $"в прошлый раз ({when:dd.MM HH:mm}) программа закрылась аварийно — возможно, из-за ошибки. " +
                    "Данные целы, но текст ошибки стоит показать разработчику.";
                _banner.IsVisible = true;
            }

            File.WriteAllText(FlagPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        }
        catch
        {
            // журнал может быть недоступен — это не повод не запускаться
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        try
        {
            if (File.Exists(FlagPath)) File.Delete(FlagPath);
        }
        catch { }
        base.OnClosed(e);
    }
}
