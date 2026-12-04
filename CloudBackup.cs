using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace BK;

public sealed record CopyResult(bool Ok, string Message, int Sent, int Failed);

/// <summary>
/// Резервные копии Excel-книг в Telegram через свой n8n: программа отправляет каждую книгу
/// на вебхук, n8n пересылает её ботом в чат. Файл передаётся байт в байт — макросы, VBA и
/// сводные остаются рабочими. Интервал и адрес задаёт пользователь в настройках.
/// </summary>
public static class CloudBackup
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(3) };
    private static System.Threading.Timer? _timer;

    /// <summary>Запускает расписание: проверяем раз в минуту, не пора ли отправлять копии.</summary>
    public static void StartSchedule()
    {
        _timer?.Dispose();
        _timer = new System.Threading.Timer(_ => Tick(), null, TimeSpan.FromSeconds(20), TimeSpan.FromMinutes(1));
    }

    private static void Tick()
    {
        try
        {
            var settings = Config.Load();
            if (!settings.CloudEnabled || string.IsNullOrWhiteSpace(settings.CloudUrl)) return;

            var interval = Math.Clamp(settings.CloudIntervalMinutes, 5, 24 * 60);
            var last = DateTime.TryParse(settings.CloudLastRun, out var when) ? when : DateTime.MinValue;
            if ((DateTime.Now - last).TotalMinutes < interval) return;

            var result = SendAll(settings, out _, manual: false);

            settings.CloudLastRun = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            settings.CloudLastResult = result.Message;
            settings.Save();
        }
        catch
        {
            // фоновая задача не должна ронять программу
        }
    }

    /// <summary>Книги, которые программа считает «своими таблицами».</summary>
    public static List<string> PickFiles(Config settings, IEnumerable<string>? also = null)
    {
        var list = new List<string>();
        if (also is not null) list.AddRange(also);

        var folder = settings.EffectiveExportFolder;
        if (Directory.Exists(folder))
            list.AddRange(Directory.EnumerateFiles(folder)
                .Where(f => f.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)
                            || f.EndsWith(".xlsm", StringComparison.OrdinalIgnoreCase)
                            || f.EndsWith(".xlsb", StringComparison.OrdinalIgnoreCase)
                            || f.EndsWith(".xls", StringComparison.OrdinalIgnoreCase)));

        // Сама база — тоже ценность: кладём рядом, чтобы из чата можно было восстановиться целиком.
        var db = settings.DatabasePath;
        if (File.Exists(db)) list.Add(db);

        return list.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static CopyResult SendAll(Config settings, out List<string> log, bool manual)
    {
        log = new List<string>();
        if (string.IsNullOrWhiteSpace(settings.CloudUrl))
            return new CopyResult(false, "не указан адрес n8n", 0, 0);

        var files = PickFiles(settings);
        if (files.Count == 0)
            return new CopyResult(false, "нет ни одной книги Excel для отправки", 0, 0);

        var sent = 0;
        var failed = 0;

        foreach (var file in files)
        {
            try
            {
                var (ok, message) = Send(settings, file);
                log.Add((ok ? "✓ " : "× ") + Path.GetFileName(file) + " — " + message);
                if (ok) sent++; else failed++;
            }
            catch (Exception ex)
            {
                failed++;
                log.Add("× " + Path.GetFileName(file) + " — " + ex.Message);
            }
        }

        var summary = failed == 0
            ? $"отправлено книг: {sent}"
            : $"отправлено {sent}, с ошибкой {failed}";

        return new CopyResult(failed == 0, summary, sent, failed);
    }

    private static (bool Ok, string Message) Send(Config settings, string path)
    {
        var info = new FileInfo(path);
        var format = info.Extension.TrimStart('.').ToLowerInvariant();

        using var form = new MultipartFormDataContent();
        foreach (var (key, value) in new[]
                 {
                     ("token", settings.CloudToken),
                     ("table", Path.GetFileNameWithoutExtension(info.Name)),
                     ("format", format),
                     ("saved", DateTime.Now.ToString("dd.MM.yyyy HH:mm")),
                     ("machine", Environment.MachineName),
                     ("sha256", TryHash(path))
                 })
            form.Add(new StringContent(value ?? "", Encoding.UTF8), key);

        var stream = File.OpenRead(path);
        var content = new StreamContent(stream);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(content, "file", info.Name);

        using var response = Http.PostAsync(settings.CloudUrl, form).GetAwaiter().GetResult();
        var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        stream.Dispose();

        if (!response.IsSuccessStatusCode)
            return (false, $"n8n ответил {(int)response.StatusCode}: {Trim(body)}");

        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.TryGetProperty("ok", out var okFlag) && okFlag.ValueKind == JsonValueKind.False)
                return (false, root.TryGetProperty("error", out var e) ? e.GetString() ?? "отказ" : "отказ n8n");
            if (root.TryGetProperty("file", out var file))
                return (true, "доставлено: " + file.GetString());
            return (true, "доставлено");
        }
        catch
        {
            return (true, "отправлено");
        }
    }

    private static string Trim(string text) =>
        string.IsNullOrWhiteSpace(text) ? "пустой ответ" : text.Length > 120 ? text[..120] + "…" : text;

    private static string TryHash(string path)
    {
        try
        {
            return TextNorm.Sha(path);
        }
        catch
        {
            return "";
        }
    }
}
