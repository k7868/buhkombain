using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace BK;

/// <summary>Карточки настроек: оформление, обновления из GitHub и копии в Telegram через n8n.</summary>
public static class SettingsCards
{
    // ---- оформление ------------------------------------------------------------

    public static Control Appearance(AppState state, MainWindow window)
    {
        var stack = new StackPanel { Spacing = 10 };
        stack.Children.Add(Ui.Text("Оформление", 14, Ui.Ink, bold: true));
        stack.Children.Add(Ui.Wrap("тема меняется сразу, перезапускать программу не нужно", 12));

        var line = new WrapPanel();
        foreach (var look in new[] { Look.Light, Look.Dark, Look.Glass })
        {
            var active = Theme.Parse(state.Settings.Look) == look;

            var button = new Button
            {
                Content = Theme.Title(look),
                Padding = new Thickness(16, 8),
                CornerRadius = new CornerRadius(8),
                Background = active ? Ui.Accent : Ui.AccentSoft,
                Foreground = active ? Ui.OnAccent : Ui.Accent,
                FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal,
                Margin = new Thickness(0, 0, 8, 8)
            };
            button.Click += (_, _) => Guard.Run("смена темы", () =>
            {
                state.Settings.Look = look.ToString();
                state.Settings.Save();
                window.ApplyLook();
            });
            line.Children.Add(button);
        }

        stack.Children.Add(line);
        stack.Children.Add(Ui.Wrap(
            "тёмная — серо-чёрная, без синевы: приглушённый фон и светлый читаемый текст. " +
            "жидкое стекло — полупрозрачные панели поверх медленно переливающегося фона", 12));

        return stack;
    }

    // ---- обновления -------------------------------------------------------------

    public static Control Updates(AppState state, MainWindow window)
    {
        var stack = new StackPanel { Spacing = 10 };
        stack.Children.Add(Ui.Text("Обновления программы", 14, Ui.Ink, bold: true));
        stack.Children.Add(Ui.Wrap(
            "укажите ссылку на репозиторий GitHub — программа сама проверит последний релиз, " +
            "покажет кнопку «обновление» в подвале и обновится по нажатию. " +
            "База, учётные записи и настройки при обновлении остаются на месте", 12));

        var repo = new TextBox
        {
            Text = state.Settings.RepoUrl,
            Watermark = "https://github.com/владелец/репозиторий",
            Width = 420
        };
        stack.Children.Add(Ui.Field("ссылка на репозиторий", ""));
        stack.Children.Add(repo);

        var auto = new CheckBox
        {
            Content = "проверять при запуске (в фоне)",
            IsChecked = state.Settings.UpdateCheckOnStart,
            Foreground = Ui.Ink
        };
        stack.Children.Add(auto);

        var status = Ui.Wrap("версия " + UpdateCenter.CurrentVersion + " · " + UpdateCenter.Status, 12);

        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        line.Children.Add(Ui.Primary("Проверить сейчас", () => _ = Check()));
        line.Children.Add(Ui.Ghost("Скачать и установить", () => _ = Install()));
        stack.Children.Add(line);
        stack.Children.Add(status);

        async Task Check()
        {
            var url = repo.Text?.Trim() ?? "";
            state.Settings.RepoUrl = url;
            state.Settings.UpdateCheckOnStart = auto.IsChecked != false;
            state.Settings.Save();

            if (string.IsNullOrWhiteSpace(url))
            {
                status.Text = "сначала вставьте ссылку на репозиторий";
                status.Foreground = Ui.Bad;
                return;
            }

            status.Text = "спрашиваю GitHub…";
            status.Foreground = Ui.Muted;

            var found = await UpdateCenter.Check(url);
            status.Text = found is null
                ? UpdateCenter.Status
                : $"доступна версия {found.Version} · {found.Size / 1024.0 / 1024.0:0.0} МБ · сейчас {UpdateCenter.CurrentVersion}";
            status.Foreground = found is null ? Ui.Muted : Ui.Good;
            window.RefreshFooterPublic();
        }

        async Task Install()
        {
            var fresh = UpdateCenter.Available;
            if (fresh is null)
            {
                status.Text = "сначала проверьте обновления — устанавливать пока нечего";
                status.Foreground = Ui.Warn;
                return;
            }

            status.Text = "скачиваю…";
            status.Foreground = Ui.Muted;

            try
            {
                var archive = await UpdateCenter.Download(fresh);
                var script = UpdateCenter.Prepare(archive);
                status.Text = "скачано. Сейчас программа закроется, обновится и откроется заново.";
                status.Foreground = Ui.Good;

                await Task.Delay(1200);
                UpdateCenter.Launch(script);
                if (Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
                    desktop.Shutdown();
            }
            catch (Exception ex)
            {
                status.Text = "не удалось обновиться: " + ex.Message;
                status.Foreground = Ui.Bad;
            }
        }

        return stack;
    }

    // ---- копии в Telegram -------------------------------------------------------

    public static Control Cloud(AppState state, MainWindow window)
    {
        var stack = new StackPanel { Spacing = 10 };
        stack.Children.Add(Ui.Text("Резервные копии в Telegram", 14, Ui.Ink, bold: true));
        stack.Children.Add(Ui.Wrap(
            "программа отправляет все свои книги Excel на ваш сервер n8n, а бот складывает их в чат " +
            "подписанными копиями. Файл идёт байт в байт, поэтому макросы и VBA приходят целыми", 12));

        var enabled = new CheckBox
        {
            Content = "включить резервное копирование",
            IsChecked = state.Settings.CloudEnabled,
            Foreground = Ui.Ink
        };

        var url = new TextBox
        {
            Text = state.Settings.CloudUrl,
            Watermark = "https://ваш-впс/webhook/bk-backup",
            Width = 420
        };

        var token = new TextBox
        {
            Text = state.Settings.CloudToken,
            Watermark = "токен из воркфлоу n8n",
            PasswordChar = '•',
            Width = 300
        };

        var every = new TextBox
        {
            Text = state.Settings.CloudIntervalMinutes.ToString(),
            Width = 90
        };

        stack.Children.Add(enabled);
        stack.Children.Add(Ui.Wrap("адрес вебхука n8n", 12));
        stack.Children.Add(url);
        stack.Children.Add(Ui.Wrap("токен", 12));
        stack.Children.Add(token);

        var intervalLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        intervalLine.Children.Add(every);
        intervalLine.Children.Add(Ui.Text("минут между копиями", 12, Ui.Muted));
        stack.Children.Add(intervalLine);

        var status = Ui.Wrap(
            string.IsNullOrWhiteSpace(state.Settings.CloudLastResult)
                ? "копии ещё не отправлялись"
                : $"последняя отправка: {state.Settings.CloudLastRun} · {state.Settings.CloudLastResult}", 12);

        void Save()
        {
            state.Settings.CloudEnabled = enabled.IsChecked != false;
            state.Settings.CloudUrl = url.Text?.Trim() ?? "";
            state.Settings.CloudToken = token.Text?.Trim() ?? "";
            state.Settings.CloudIntervalMinutes = int.TryParse(every.Text, out var minutes) ? Math.Clamp(minutes, 5, 1440) : 60;
            state.Settings.Save();
            CloudBackup.StartSchedule();
        }

        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        line.Children.Add(Ui.Primary("Сохранить", () =>
        {
            Save();
            status.Text = "сохранено. Копии уходят по расписанию.";
            status.Foreground = Ui.Good;
        }));
        line.Children.Add(Ui.Ghost("Отправить сейчас", () =>
        {
            Save();
            status.Text = "отправляю…";
            status.Foreground = Ui.Muted;

            var settings = state.Settings;
            Task.Run(() =>
                {
                    var result = CloudBackup.SendAll(settings, out var lines, manual: true);
                    return (Result: result, Lines: lines);
                })
                .ContinueWith(task =>
                {
                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        if (task.IsFaulted)
                        {
                            status.Text = "ошибка: " + (task.Exception?.GetBaseException().Message ?? "неизвестно");
                            status.Foreground = Ui.Bad;
                            return;
                        }

                        var result = task.Result.Result;
                        var lines = task.Result.Lines;
                        status.Text = result.Message + (lines.Count > 0 ? " · " + string.Join(" · ", lines.Take(3)) : "");
                        status.Foreground = result.Ok ? Ui.Good : Ui.Bad;

                        state.Settings.CloudLastRun = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                        state.Settings.CloudLastResult = result.Message;
                        state.Settings.Save();
                    });
                });
        }));
        line.Children.Add(Ui.Ghost("Открыть папку выгрузок", () =>
        {
            var folder = state.Settings.EffectiveExportFolder;
            Directory.CreateDirectory(folder);
            CrashWindow.Open(folder);
        }));

        stack.Children.Add(line);
        stack.Children.Add(status);
        stack.Children.Add(Ui.Wrap(
            "в воркфлоу n8n должны совпадать токен и chat id. Готовый воркфлоу лежит в архиве программы: n8n/buhkombain-backup-telegram.json", 12));

        return stack;
    }
}
