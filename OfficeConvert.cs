using System.Diagnostics;

namespace BK;

/// <summary>
/// Перевод книги Excel между форматами силами установленного на компьютере Excel (или LibreOffice).
/// Нужен для старых .xls и двоичных .xlsb: их нельзя переписать «как есть», поэтому обезличиватель
/// временно переводит книгу в .xlsx/.xlsm, чистит её с сохранением всего оформления и возвращает
/// в исходный формат. Макросы при открытии принудительно отключены — ничего не исполняется.
/// </summary>
public static class OfficeConvert
{
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(3);

    /// <summary>Коды форматов Excel для Workbook.SaveAs.</summary>
    private static int? ExcelFormat(string ext) => ext switch
    {
        ".xlsx" => 51,
        ".xlsm" => 52,
        ".xlsb" => 50,
        ".xls" => 56,
        _ => null
    };

    public static bool TryConvert(string source, string target, out string via)
    {
        via = "";
        var ext = Path.GetExtension(target).ToLowerInvariant();
        try
        {
            if (File.Exists(target)) File.Delete(target);
        }
        catch
        {
            return false;
        }

        if (OperatingSystem.IsWindows() && ExcelFormat(ext) is { } format && ViaExcel(source, target, format))
        {
            via = "Microsoft Excel";
            return true;
        }

        if (ext != ".xlsb" && ViaLibreOffice(source, target, ext))
        {
            via = "LibreOffice";
            return true;
        }

        return false;
    }

    private static bool ViaExcel(string source, string target, int format)
    {
        var shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!File.Exists(shell)) return false;

        // Пути передаются через переменные окружения — так кавычки и кириллица в именах не ломают команду.
        const string script =
            "$ErrorActionPreference='Stop';" +
            "$x=$null;$wb=$null;" +
            "try{" +
            "$x=New-Object -ComObject Excel.Application;" +
            "$x.Visible=$false;$x.DisplayAlerts=$false;$x.ScreenUpdating=$false;" +
            "$x.AutomationSecurity=3;" + // msoAutomationSecurityForceDisable: макросы не запускаются
            "$wb=$x.Workbooks.Open($env:BK_SRC,0,$true);" +
            "$wb.SaveAs($env:BK_DST,[int]$env:BK_FMT);" +
            "$wb.Close($false);$wb=$null;exit 0" +
            "}catch{[Console]::Error.WriteLine($_.Exception.Message);exit 1}" +
            "finally{" +
            "if($wb){try{$wb.Close($false)}catch{}};" +
            "if($x){try{$x.Quit()}catch{};[void][Runtime.InteropServices.Marshal]::ReleaseComObject($x)}" +
            "}";

        var info = new ProcessStartInfo(shell)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", script })
            info.ArgumentList.Add(arg);
        info.Environment["BK_SRC"] = Path.GetFullPath(source);
        info.Environment["BK_DST"] = Path.GetFullPath(target);
        info.Environment["BK_FMT"] = format.ToString();

        return RunAndCheck(info, target);
    }

    private static bool ViaLibreOffice(string source, string target, string ext)
    {
        var office = FindSoffice();
        if (office is null) return false;

        var filter = ext switch
        {
            ".xlsx" => "xlsx:Calc MS Excel 2007 XML",
            ".xlsm" => "xlsm:Calc MS Excel 2007 VBA XML",
            ".xls" => "xls:MS Excel 97",
            _ => null
        };
        if (filter is null) return false;

        var temp = Path.Combine(Path.GetTempPath(), "bk-lo-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        try
        {
            var info = new ProcessStartInfo(office)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
            foreach (var arg in new[] { "--headless", "--norestore", "--convert-to", filter, "--outdir", temp, Path.GetFullPath(source) })
                info.ArgumentList.Add(arg);

            var produced = Path.Combine(temp, Path.GetFileNameWithoutExtension(source) + ext);
            if (!RunAndCheck(info, produced)) return false;

            File.Move(produced, target, true);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { /* временная папка */ }
        }
    }

    private static string? FindSoffice()
    {
        var names = OperatingSystem.IsWindows() ? new[] { "soffice.exe" } : new[] { "soffice", "libreoffice" };
        var places = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).ToList();
        if (OperatingSystem.IsWindows())
        {
            places.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LibreOffice", "program"));
            places.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "LibreOffice", "program"));
        }

        foreach (var place in places)
        foreach (var name in names)
        {
            try
            {
                var path = Path.Combine(place, name);
                if (File.Exists(path)) return path;
            }
            catch
            {
                // кривой элемент PATH
            }
        }

        return null;
    }

    private static bool RunAndCheck(ProcessStartInfo info, string expected)
    {
        try
        {
            using var process = Process.Start(info);
            if (process is null) return false;
            _ = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit((int)Limit.TotalMilliseconds))
            {
                try { process.Kill(true); } catch { /* уже завершился */ }
                return false;
            }

            return process.ExitCode == 0 && File.Exists(expected) && new FileInfo(expected).Length > 0;
        }
        catch
        {
            return false;
        }
    }
}
