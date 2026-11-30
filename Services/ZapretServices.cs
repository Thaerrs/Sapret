using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace Zapret.Services;

public class ZapretService
{
    private Process? _currentProcess;
    private readonly string _zapretDir;

    public bool IsRunning
    {
        get
        {
            if (_currentProcess != null && !_currentProcess.HasExited)
                return true;
            return Process.GetProcessesByName("winws").Length > 0;
        }
    }

    public ZapretService(string zapretDir)
    {
        _zapretDir = zapretDir;
    }

    public List<string> GetAvailableStrategies()
    {
        if (!Directory.Exists(_zapretDir))
            return new List<string>();

        return Directory.GetFiles(_zapretDir, "*.bat")
            .Select(Path.GetFileName)
            .Where(name => name != null && !name.Equals("service.bat", StringComparison.OrdinalIgnoreCase))
            .Select(name => name!)
            .OrderBy(name => name)
            .ToList();
    }

    public void StartStrategy(string batFileName)
    {
        Stop();

        var batPath = Path.Combine(_zapretDir, batFileName);
        if (!File.Exists(batPath))
            throw new FileNotFoundException($"Файл стратегии не найден: {batFileName}");

        var winwsPath = Path.Combine(_zapretDir, "bin", "winws.exe");
        if (!File.Exists(winwsPath))
            throw new FileNotFoundException("Файл bin\\winws.exe не найден.");

        string arguments = ExtractWinwsArguments(batPath);

var listsDir = Path.Combine(_zapretDir, "lists");
Directory.CreateDirectory(listsDir);

string[] defaultUserLists =
{
    "list-general-user.txt",
    "list-exclude-user.txt",
    "ipset-all-user.txt",
    "ipset-exclude-user.txt"
};

foreach (var fileName in defaultUserLists)
{
    var fullPath = Path.Combine(listsDir, fileName);
    if (!File.Exists(fullPath))
        File.WriteAllText(fullPath, string.Empty);
}

// На случай если в аргументах упоминается любой другой отсутствующий .txt в папке lists
foreach (Match m in Regex.Matches(arguments, @"([A-Za-z]:\\[^""\s]+\.txt)", RegexOptions.IgnoreCase))
{
    string txtPath = m.Groups[1].Value;
    if (!File.Exists(txtPath))
    {
        var dir = Path.GetDirectoryName(txtPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(txtPath, string.Empty);
    }
}


        var startInfo = new ProcessStartInfo
        {
            FileName = winwsPath,
            Arguments = arguments,
            WorkingDirectory = Path.Combine(_zapretDir, "bin"),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };

        _currentProcess = Process.Start(startInfo);
        Thread.Sleep(400);

        if (_currentProcess == null || _currentProcess.HasExited)
        {
            string err = _currentProcess?.StandardError.ReadToEnd() ?? "Неизвестная ошибка запуска";
            throw new Exception($"winws.exe сразу закрылся: {err}");
        }
    }

    private string ExtractWinwsArguments(string batPath)
{
    var content = File.ReadAllText(batPath);

    content = Regex.Replace(content, @"\^\s*\r?\n\s*", " ");

    var line = content.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                      .FirstOrDefault(l => l.Contains("winws.exe", StringComparison.OrdinalIgnoreCase));

    if (line == null)
        throw new Exception("Не удалось найти строку запуска winws.exe в .bat файле.");

    var match = Regex.Match(line, @"winws\.exe""?\s+(.+)", RegexOptions.IgnoreCase);
    if (!match.Success)
        throw new Exception("Не удалось прочитать параметры запуска из .bat файла.");

    string args = match.Groups[1].Value.Trim();

    string binDir = Path.Combine(_zapretDir, "bin") + Path.DirectorySeparatorChar;
    string listsDir = Path.Combine(_zapretDir, "lists") + Path.DirectorySeparatorChar;
    string rootDir = _zapretDir + Path.DirectorySeparatorChar;

    bool isGameFilter = File.Exists(Path.Combine(_zapretDir, "lists", "game_filter.enabled"));
    string gameFilterPorts = isGameFilter ? "1024-65535" : "12";
    string gameFilterTcp = isGameFilter ? "1024-65535" : "12";
    string gameFilterUdp = isGameFilter ? "1024-65535" : "12";

    args = args.Replace("%BIN%", binDir, StringComparison.OrdinalIgnoreCase)
               .Replace("%LISTS%", listsDir, StringComparison.OrdinalIgnoreCase)
               .Replace("%~dp0", rootDir, StringComparison.OrdinalIgnoreCase)
               .Replace("%GameFilter%", gameFilterPorts, StringComparison.OrdinalIgnoreCase)
               .Replace("%GameFilterTCP%", gameFilterTcp, StringComparison.OrdinalIgnoreCase)
               .Replace("%GameFilterUDP%", gameFilterUdp, StringComparison.OrdinalIgnoreCase)
               .Replace("%WF%", "--wf-tcp=80,443 --wf-udp=443,50000-50100", StringComparison.OrdinalIgnoreCase);

    args = Regex.Replace(args, @"%[A-Za-z0-9_]+%", "12");

    // Оборачиваем пути с пробелами в кавычки
    args = Regex.Replace(args, @"(=)([^""\s]+\s+[^""\s]+(?:\.txt|\.bin))", "$1\"$2\"");

    return args;
}


    public void Stop()
    {
        if (_currentProcess != null)
        {
            try
            {
                if (!_currentProcess.HasExited)
                    _currentProcess.Kill(entireProcessTree: true);
            }
            catch { }
            finally
            {
                _currentProcess.Dispose();
                _currentProcess = null;
            }
        }

        foreach (var proc in Process.GetProcessesByName("winws"))
        {
            try { proc.Kill(); } catch { }
        }
    }
}
