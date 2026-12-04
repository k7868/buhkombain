using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BK;

public sealed record FreshBuild(string Version, string Notes, string AssetName, string AssetUrl, long Size);

/// <summary>
/// Обновления из GitHub: в настройках указывается ссылка на репозиторий, программа в фоне
/// спрашивает последний релиз, а по кнопке скачивает архив и подменяет файлы программы.
/// Данные при этом не трогаются: база, config.json, журналы и выгрузки лежат рядом с exe
/// и в список замены не попадают.
/// </summary>
public static class UpdateCenter
{
    private static readonly HttpClient Http = Create();

    public static FreshBuild? Available { get; private set; }
    public static string Status { get; private set; } = "проверка ещё не запускалась";
    public static DateTime CheckedAt { get; private set; }

    public static event Action? Changed;

    /// <summary>Файлы и папки, которые обновление не должно перезаписывать.</summary>
    private static readonly string[] Keep =
    {
        "kombain.bkdb", "kombain.bkdb-shm", "kombain.bkdb-wal", "config.json", "backups", "logs", "выгрузки"
    };

    public static string CurrentVersion =>
        typeof(UpdateCenter).Assembly.GetName().Version is { } v
            ? $"{v.Major}.{v.Minor}.{v.Build}"
            : "0.0.0";

    private static HttpClient Create()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("BuhKombain", CurrentVersion));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    /// <summary>Проверка в фоне при старте: не мешает работе и не показывает ошибок, если интернета нет.</summary>
    public static void StartWatch(MainWindow window)
    {
        var settings = Config.Load();
        if (!settings.UpdateCheckOnStart || string.IsNullOrWhiteSpace(settings.RepoUrl)) return;

        var last = DateTime.TryParse(settings.LastUpdateCheck, out var when) ? when : DateTime.MinValue;
        if ((DateTime.Now - last).TotalMinutes < 30) return;

        Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(4));
            var found = await Check(settings.RepoUrl, silent: true);
            if (found is not null)
                Avalonia.Threading.Dispatcher.UIThread.Post(window.RefreshFooterPublic);
        });
    }

    /// <summary>
    /// Спрашивает последний релиз. Возвращает null, если обновляться некуда или версия не новее.
    /// </summary>
    public static async Task<FreshBuild?> Check(string repoUrl, bool silent = false)
    {
        var repo = ParseRepo(repoUrl);
        if (repo is null)
        {
            if (!silent) Status = "ссылка на репозиторий непонятна — нужен вид github.com/владелец/проект";
            Changed?.Invoke();
            return null;
        }

        try
        {
            using var response = await Http.GetAsync($"https://api.github.com/repos/{repo}/releases/latest");
            CheckedAt = DateTime.Now;
            SaveCheckTime();

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                Status = "в репозитории нет ни одного релиза";
                Changed?.Invoke();
                return null;
            }

            response.EnsureSuccessStatusCode();

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = doc.RootElement;

            var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
            var notes = root.TryGetProperty("body", out var b) ? (b.GetString() ?? "") : "";
            var version = Clean(tag);

            if (Compare(version, CurrentVersion) <= 0)
            {
                Available = null;
                Status = $"установлена последняя версия {CurrentVersion}";
                Changed?.Invoke();
                return null;
            }

            var asset = PickAsset(root);
            if (asset is null)
            {
                Status = $"релиз {version} есть, но в нём нет архива для Windows";
                Changed?.Invoke();
                return null;
            }

            var found = new FreshBuild(version, notes.Trim(), asset.Value.Name, asset.Value.Url, asset.Value.Size);
            Available = found;
            Status = $"доступна версия {version}";
            Changed?.Invoke();
            return found;
        }
        catch (Exception ex)
        {
            if (!silent) Status = "не удалось проверить: " + ex.Message;
            Changed?.Invoke();
            return null;
        }
    }

    private static (string Name, string Url, long Size)? PickAsset(JsonElement root)
    {
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;

        (string Name, string Url, long Size)? best = null;
        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
            var size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out var bytes) ? bytes : 0;
            if (url.Length == 0) continue;

            var lower = name.ToLowerInvariant();
            var isZip = lower.EndsWith(".zip");
            var isWin = lower.Contains("win") || lower.Contains("windows");
            var isSource = lower.Contains("src") || lower.Contains("source");

            if (isZip && isWin && !isSource) return (name, url, size);
            if (isZip && !isSource) best ??= (name, url, size);
        }

        return best;
    }

    /// <summary>Скачивает архив обновления во временную папку.</summary>
    public static async Task<string> Download(FreshBuild build, IProgress<string>? progress = null)
    {
        var dir = Path.Combine(Path.GetTempPath(), "buhkombain-update-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, build.AssetName);

        progress?.Report("скачиваю " + build.AssetName);
        using (var response = await Http.GetAsync(build.AssetUrl, HttpCompletionOption.ResponseHeadersRead))
        {
            response.EnsureSuccessStatusCode();
            await using var from = await response.Content.ReadAsStreamAsync();
            await using var to = File.Create(file);
            await from.CopyToAsync(to);
        }

        var length = new FileInfo(file).Length;
        if (build.Size > 0 && length < build.Size / 2)
            throw new InvalidOperationException($"архив скачался не целиком ({length} из {build.Size} байт)");

        progress?.Report($"скачано {length / 1024.0 / 1024.0:0.0} МБ");
        return file;
    }

    /// <summary>
    /// Готовит обновление: распаковывает архив рядом и пишет командный файл, который
    /// дождётся закрытия программы, наложит файлы и запустит новую версию.
    /// </summary>
    public static string Prepare(string archive)
    {
        var dir = Path.GetDirectoryName(archive)!;
        var unpack = Path.Combine(dir, "unpack");
        if (Directory.Exists(unpack)) Directory.Delete(unpack, true);
        Directory.CreateDirectory(unpack);

        System.IO.Compression.ZipFile.ExtractToDirectory(archive, unpack);

        // В архиве может быть одна вложенная папка — поднимаем её содержимое наверх.
        var root = unpack;
        var entries = Directory.GetFileSystemEntries(unpack);
        if (entries.Length == 1 && Directory.Exists(entries[0])) root = entries[0];

        var target = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        var exe = Path.Combine(target, "BuhKombain.exe");
        var script = Path.Combine(dir, "обновить.cmd");

        var keep = string.Join(" ", Keep.Select(k => $"/XF \"{k}\""));

        File.WriteAllText(script, $"""
            @echo off
            chcp 65001 >nul
            title Обновление BuhKombain
            echo Жду закрытия программы...
            :wait
            taskkill /IM BuhKombain.exe /F >nul 2>&1
            if exist "{exe}" (
              "%SystemRoot%\System32\timeout.exe" /t 2 /nobreak >nul
              tasklist /FI "IMAGENAME eq BuhKombain.exe" | find /I "BuhKombain.exe" >nul && goto wait
            )
            echo Копирую новую версию...
            xcopy "{root}\*" "{target}\" /E /Y /I /Q {keep} >nul
            echo Готово. Открываю программу.
            start "" "{exe}"
            exit
            """);

        return script;
    }

    public static void Launch(string script) =>
        Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c \"\"{script}\"\"",
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Normal
        });

    // ---- вспомогательное -------------------------------------------------------

    /// <summary>Достаёт «владелец/проект» из любой ссылки на GitHub.</summary>
    public static string? ParseRepo(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;

        var text = url.Trim().TrimEnd('/');
        if (text.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) text = text[..^4];

        var match = Regex.Match(text, @"github\.com[/:]+([\w.\-]+)/([\w.\-]+)", RegexOptions.IgnoreCase);
        if (match.Success) return match.Groups[1].Value + "/" + match.Groups[2].Value;

        // Разрешаем короткую запись «владелец/проект».
        var shortForm = Regex.Match(text, @"^([\w.\-]+)/([\w.\-]+)$");
        return shortForm.Success ? shortForm.Groups[1].Value + "/" + shortForm.Groups[2].Value : null;
    }

    private static string Clean(string tag) => tag.Trim().TrimStart('v', 'V').Trim();

    /// <summary>Сравнение версий по числам: 0.10 больше 0.9.</summary>
    public static int Compare(string left, string right)
    {
        static int[] Parts(string text) =>
            Regex.Match(text, @"[\d.]+").Value.Split('.', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => int.TryParse(p, out var n) ? n : 0).ToArray();

        var a = Parts(left);
        var b = Parts(right);
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var x = i < a.Length ? a[i] : 0;
            var y = i < b.Length ? b[i] : 0;
            if (x != y) return x > y ? 1 : -1;
        }

        return 0;
    }

    private static void SaveCheckTime()
    {
        try
        {
            var config = Config.Load();
            config.LastUpdateCheck = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            config.Save();
        }
        catch
        {
            // не критично
        }
    }
}
