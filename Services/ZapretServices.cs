using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Zapret.Services;

public class ZapretService
{
    private Process? _currentProcess;
    private readonly string _zapretDir;

    public bool IsRunning => _currentProcess != null && !_currentProcess.HasExited;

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

        var startInfo = new ProcessStartInfo
        {
            FileName = winwsPath,
            Arguments = arguments,
            WorkingDirectory = Path.Combine(_zapretDir, "bin"),
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };

        _currentProcess = Process.Start(startInfo);
    }

    private string ExtractWinwsArguments(string batPath)
    {
        var content = File.ReadAllText(batPath);


        content = Regex.Replace(content, @"\^\s*\r?\n\s*", " ");

        var match = Regex.Match(content, @"winws\.exe""?\s+(.+)", RegexOptions.IgnoreCase);
        if (!match.Success)
            throw new Exception("Не удалось прочитать параметры запуска из .bat файла.");

        string args = match.Groups[1].Value.Trim();


        string binDir = Path.Combine(_zapretDir, "bin") + Path.DirectorySeparatorChar;
        string listsDir = Path.Combine(_zapretDir, "lists") + Path.DirectorySeparatorChar;
        string rootDir = _zapretDir + Path.DirectorySeparatorChar;


        bool isGameFilter = File.Exists(Path.Combine(_zapretDir, "lists", "game_filter.enabled"));
        string gameFilterPorts = isGameFilter ? "1024-65535" : "12";

        args = args.Replace("%BIN%", binDir, StringComparison.OrdinalIgnoreCase)
                   .Replace("%LISTS%", listsDir, StringComparison.OrdinalIgnoreCase)
                   .Replace("%~dp0", rootDir, StringComparison.OrdinalIgnoreCase)
                   .Replace("%GameFilter%", gameFilterPorts, StringComparison.OrdinalIgnoreCase);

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
