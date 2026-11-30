using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Zapret.Models;
using System.Linq;

namespace Zapret.Services;

public class SettingsService
{
    private readonly string _zapretDir;
    private readonly string _configPath;
    private readonly HttpClient _http = new();

    public SettingsService(string zapretDir)
    {
        _zapretDir = zapretDir;
        var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ZapretLauncher");
        Directory.CreateDirectory(appData);
        _configPath = Path.Combine(appData, "config.json");
    }

    // Сохранение и загрузка конфига лаунчера (версия сборки, выбранная стратегия)
    public AppConfig LoadConfig()
    {
        if (!File.Exists(_configPath))
            return new AppConfig();

        try
        {
            var json = File.ReadAllText(_configPath);
            return JsonSerializer.Deserialize<AppConfig>(json) ?? new AppConfig();
        }
        catch
        {
            return new AppConfig();
        }
    }

    public void SaveConfig(AppConfig config)
    {
        var json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(_configPath, json);
    }

    // В Flowseal Game Filter включается наличием файла lists\game_filter.enabled (или аналогичного флага)
    private string GameFilterFlagPath => Path.Combine(_zapretDir, "lists", "game_filter.enabled");
    private string IpSetFilePath => Path.Combine(_zapretDir, "lists", "ipset-all.txt");
    private string IpSetBackupPath => Path.Combine(_zapretDir, "lists", "ipset-all.txt.backup");

    public bool IsGameFilterEnabled() => File.Exists(GameFilterFlagPath);

    public void SetGameFilter(bool enabled)
    {
        var listsDir = Path.Combine(_zapretDir, "lists");
        if (!Directory.Exists(listsDir)) return;

        if (enabled)
            File.WriteAllText(GameFilterFlagPath, "enabled");
        else if (File.Exists(GameFilterFlagPath))
            File.Delete(GameFilterFlagPath);
    }

    // IPSet Filter: если файл ipset-all.txt не пустой — фильтр включён
    public bool IsIpSetEnabled()
    {
        if (!File.Exists(IpSetFilePath)) return false;
        return new FileInfo(IpSetFilePath).Length > 10;
    }

    public void SetIpSetFilter(bool enabled)
    {
        if (!File.Exists(IpSetFilePath)) return;

        if (!enabled)
        {
            // Сохраняем копию и очищаем файл (как делает service.bat в режиме none)
            File.Copy(IpSetFilePath, IpSetBackupPath, true);
            File.WriteAllText(IpSetFilePath, string.Empty);
        }
        else if (File.Exists(IpSetBackupPath))
        {
            File.Copy(IpSetBackupPath, IpSetFilePath, true);
        }
    }

    // Обновление списка IPSet из репозитория Flowseal
    public async Task UpdateIpSetAsync()
    {
        const string url = "https://githubusercontent.com";
        var content = await _http.GetStringAsync(url);
        if (!string.IsNullOrWhiteSpace(content))
        {
            await File.WriteAllTextAsync(IpSetFilePath, content);
            File.Copy(IpSetFilePath, IpSetBackupPath, true);
        }
    }

    // Остановка и удаление драйвера WinDivert (нужно перед обновлением сборки)
    public void RemoveWinDivertService()
    {
        RunHiddenCmd("sc stop WinDivert");
        RunHiddenCmd("sc delete WinDivert");
        RunHiddenCmd("sc stop zapret");
        RunHiddenCmd("sc delete zapret");
    }

    private void RunHiddenCmd(string command)
    {
        try
        {
            var psi = new ProcessStartInfo("cmd.exe", $"/c {command}")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            Process.Start(psi)?.WaitForExit(3000);
        }
        catch { }
    }

        private const string TaskName = "ZapretLauncherAutoStart";

    public bool IsWindowsAutoStartEnabled()
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks", $"/query /tn \"{TaskName}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            var proc = Process.Start(psi);
            proc?.WaitForExit(2000);
            return proc?.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public void SetWindowsAutoStart(bool enabled)
    {
        if (enabled)
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exePath)) return;

            // Создаём задачу на запуск от имени администратора при входе пользователя
            RunHiddenCmd($"schtasks /create /tn \"{TaskName}\" /tr \"\\\"{exePath}\\\" --minimized\" /sc onlogon /rl highest /f");
        }
        else
        {
            RunHiddenCmd($"schtasks /delete /tn \"{TaskName}\" /f");
        }
    }
        private string UserDomainsPath => Path.Combine(_zapretDir, "lists", "list-general-user.txt");
    private string UserIpSetPath => Path.Combine(_zapretDir, "lists", "ipset-all-user.txt");

     private static readonly string[] TelegramDomains =
    [
        "telegram.org",
        "t.me",
        "tdesktop.com",
        "telegra.ph",
        "telesco.pe",
        "telegram.me",
        "web.telegram.org",
        "kws1.web.telegram.org",
        "kws2.web.telegram.org",
        "kws3.web.telegram.org",
        "kws4.web.telegram.org",
        "kws5.web.telegram.org"
    ];


    private static readonly string[] TelegramSubnets =
    [
        "149.154.160.0/20",
        "91.108.4.0/22",
        "91.108.8.0/22",
        "91.108.12.0/22",
        "91.108.16.0/22",
        "91.108.56.0/22",
        "185.76.151.0/24"
    ];

    public bool IsTelegramBypassEnabled()
    {
        if (!File.Exists(UserDomainsPath)) return false;
        var content = File.ReadAllText(UserDomainsPath);
        return content.Contains("telegram.org", StringComparison.OrdinalIgnoreCase);
    }

    public void SetTelegramBypass(bool enabled)
    {
        var listsDir = Path.Combine(_zapretDir, "lists");
        if (!Directory.Exists(listsDir)) return;

        // Обновляем пользовательский список доменов
        var domains = File.Exists(UserDomainsPath)
            ? File.ReadAllLines(UserDomainsPath).ToList()
            : new System.Collections.Generic.List<string>();

        domains.RemoveAll(line => TelegramDomains.Contains(line.Trim(), StringComparer.OrdinalIgnoreCase));
        if (enabled)
            domains.AddRange(TelegramDomains);

        File.WriteAllLines(UserDomainsPath, domains);

        // Обновляем пользовательский список IP-подсетей дата-центров Telegram
        var ips = File.Exists(UserIpSetPath)
            ? File.ReadAllLines(UserIpSetPath).ToList()
            : new System.Collections.Generic.List<string>();

        ips.RemoveAll(line => TelegramSubnets.Contains(line.Trim(), StringComparer.OrdinalIgnoreCase));
        if (enabled)
            ips.AddRange(TelegramSubnets);

        File.WriteAllLines(UserIpSetPath, ips);
    }
}
