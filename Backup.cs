using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace BK;

public sealed record BackupResult(string Path, long BackupBytes, int Invoices, bool Verified, string Message)
{
    public string SizeText => $"{BackupBytes / 1024.0 / 1024.0:0.00} МБ";
}

public static class Backup
{
    private static readonly byte[] Magic = "BKBAK1"u8.ToArray();
    private const int SaltSize = 16, NonceSize = 12, TagSize = 16, Iterations = 120_000;

    public static string DefaultFolder()
    {
        foreach (var dir in Candidates())
        {
            try
            {
                Directory.CreateDirectory(dir);
                return dir;
            }
            catch
            {
                // папка недоступна (нет прав, нет домашнего каталога) — пробуем следующую
            }
        }

        var fallback = Path.Combine(Path.GetTempPath(), "BuhKombain-backup");
        Directory.CreateDirectory(fallback);
        return fallback;
    }

    /// <summary>
    /// Куда складывать копии, по убыванию удобства: «Документы» пользователя,
    /// затем папка программы (портативный режим), затем временный каталог.
    /// Только абсолютные пути: относительный путь опасен, он может совпасть
    /// с именем самого исполняемого файла.
    /// </summary>
    private static IEnumerable<string> Candidates()
    {
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (IsUsableRoot(docs)) yield return Path.Combine(docs, "BuhKombain", "backup");

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (IsUsableRoot(home)) yield return Path.Combine(home, "Documents", "BuhKombain", "backup");

        yield return Path.Combine(Folders.Data, "backup");
    }

    private static bool IsUsableRoot(string? path) =>
        !string.IsNullOrWhiteSpace(path) && Path.IsPathRooted(path);

    public static BackupResult Create(string dbPath, string password, string? outputPath, int keep)
    {
        if (string.IsNullOrWhiteSpace(password)) throw new ArgumentException("пустой пароль");
        if (password.Length < 6) throw new ArgumentException("пароль короче 6 символов");
        if (!File.Exists(dbPath)) throw new FileNotFoundException("база не найдена", dbPath);

        var folder = outputPath is null ? DefaultFolder() : (Path.GetDirectoryName(outputPath) ?? DefaultFolder());
        Directory.CreateDirectory(folder);
        var name = Path.GetFileNameWithoutExtension(dbPath);
        outputPath ??= Path.Combine(folder, $"{name}-{DateTime.Now:yyyy-MM-dd_HH-mm}.bkbak");

        var snapshot = Path.Combine(Path.GetTempPath(), $"bk-{Guid.NewGuid():N}.bkdb");
        var zipped = Path.Combine(Path.GetTempPath(), $"bk-{Guid.NewGuid():N}.zip");
        try
        {
            if (File.Exists(snapshot)) File.Delete(snapshot);
            using (var db = new Db(dbPath))
                db.Exec($"VACUUM INTO '{snapshot.Replace("'", "''")}';");

            int invoices;
            using (var db = new Db(snapshot))
                invoices = (int)db.Num("SELECT COUNT(*) FROM invoice;");

            using (var zip = ZipFile.Open(zipped, ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(snapshot, Path.GetFileName(dbPath), CompressionLevel.Optimal);
                var meta = zip.CreateEntry("backup.txt", CompressionLevel.Optimal);
                using var writer = new StreamWriter(meta.Open(), Encoding.UTF8);
                writer.WriteLine($"база: {Path.GetFileName(dbPath)}");
                writer.WriteLine($"снимок: {DateTime.Now:yyyy-MM-dd HH:mm}");
                writer.WriteLine($"счетов: {invoices}");
                writer.WriteLine($"схема: v{Db.Version}");
            }

            Encrypt(zipped, outputPath, password);
            Purge(folder, name, keep);
            var verified = Verify(outputPath, password, out var count);

            return new BackupResult(outputPath, new FileInfo(outputPath).Length,
                verified ? count : invoices, verified,
                verified ? "копия проверена чтением" : "копия создана, проверка не прошла");
        }
        finally
        {
            TryDelete(snapshot);
            TryDelete(zipped);
        }
    }

    public static bool Verify(string backupPath, string password, out int invoices)
    {
        invoices = 0;
        var temp = Path.Combine(Path.GetTempPath(), $"bkv-{Guid.NewGuid():N}.bkdb");
        var zip = temp + ".zip";
        try
        {
            Decrypt(backupPath, zip, password);
            using (var archive = ZipFile.OpenRead(zip))
            {
                var entry = archive.Entries.FirstOrDefault(e => e.Name.EndsWith(".bkdb", StringComparison.OrdinalIgnoreCase));
                if (entry is null) return false;
                entry.ExtractToFile(temp, overwrite: true);
            }
            using var db = new Db(temp);
            invoices = (int)db.Num("SELECT COUNT(*) FROM invoice;");
            return db.Integrity() == "ok";
        }
        catch { return false; }
        finally { TryDelete(temp); TryDelete(zip); }
    }

    private static void Encrypt(string source, string target, string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        var plain = File.ReadAllBytes(source);

        using var output = File.Create(target);
        output.Write(Magic); output.Write(salt); output.Write(nonce);
        using var aes = new AesGcm(key, TagSize);
        var encrypted = new byte[plain.Length];
        var tag = new byte[TagSize];
        aes.Encrypt(nonce, plain, encrypted, tag);
        output.Write(encrypted); output.Write(tag);
    }

    private static void Decrypt(string source, string target, string password)
    {
        using var input = File.OpenRead(source);
        var header = new byte[Magic.Length];
        if (input.Read(header, 0, header.Length) != header.Length || !header.SequenceEqual(Magic))
            throw new InvalidDataException("это не файл резервной копии BuhKombain");

        var salt = ReadExactly(input, SaltSize);
        var nonce = ReadExactly(input, NonceSize);
        var rest = (int)(input.Length - input.Position);
        if (rest <= TagSize) throw new InvalidDataException("файл обрезан");
        var payload = ReadExactly(input, rest - TagSize);
        var tag = ReadExactly(input, TagSize);

        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        using var aes = new AesGcm(key, TagSize);
        var plain = new byte[payload.Length];
        aes.Decrypt(nonce, payload, tag, plain);
        File.WriteAllBytes(target, plain);
    }

    private static byte[] ReadExactly(Stream stream, int count)
    {
        var buffer = new byte[count];
        var offset = 0;
        while (offset < count)
        {
            var read = stream.Read(buffer, offset, count - offset);
            if (read <= 0) throw new EndOfStreamException("файл закончился");
            offset += read;
        }
        return buffer;
    }

    public static void Purge(string folder, string dbName, int keep)
    {
        if (keep <= 0 || !Directory.Exists(folder)) return;
        foreach (var file in new DirectoryInfo(folder).GetFiles($"{dbName}-*.bkbak")
                     .OrderByDescending(f => f.LastWriteTimeUtc).Skip(keep).ToList())
            TryDelete(file.FullName);
    }

    public static List<FileInfo> List(string folder) =>
        Directory.Exists(folder)
            ? new DirectoryInfo(folder).GetFiles("*.bkbak").OrderByDescending(f => f.LastWriteTimeUtc).ToList()
            : new List<FileInfo>();

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
