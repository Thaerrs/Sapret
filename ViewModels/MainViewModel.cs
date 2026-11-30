using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Zapret.Models;
using Zapret.Services;

namespace Zapret.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private readonly GitHubService _archiveService;
    private readonly ZapretService _zapretService;
    private readonly SettingsService _settingsService;
    private readonly TestService _testService;
    private readonly TelegramProxyService _tgProxyService;
     private readonly DiscordRpcService _discordRpc = new();
     private AppConfig _config;


    [ObservableProperty] private int _selectedTabIndex;


    [ObservableProperty] private bool _isInstalled;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _mainButtonText = "Install";
    [ObservableProperty] private string _statusText = "Zapret не установлен";


    [ObservableProperty] private string _selectedArchivePath = string.Empty;
    [ObservableProperty] private string _selectedArchiveName = "Файл не выбран";


    public ObservableCollection<string> Strategies { get; } = new();
    [ObservableProperty] private string? _selectedStrategy;


    public ObservableCollection<DomainTestResult> TestResults { get; } = new();
    [ObservableProperty] private bool _isTesting;
    [ObservableProperty] private string _testProgressText = string.Empty;


    [ObservableProperty] private bool _telegramBypassEnabled;
    [ObservableProperty] private string _mtprotoIp = "127.0.0.1";
    [ObservableProperty] private string _mtprotoPort = "1443";
    [ObservableProperty] private string _mtprotoSecret = string.Empty;


    [ObservableProperty] private bool _gameFilterEnabled;
    [ObservableProperty] private bool _ipSetEnabled;
    [ObservableProperty] private bool _windowsAutoStartEnabled;
    [ObservableProperty] private bool _autoStartBypassEnabled;
    [ObservableProperty] private bool _minimizeToTrayEnabled;
    [ObservableProperty] private string _settingsStatus = string.Empty;

    public MainViewModel()
    {
        _archiveService = new GitHubService();
        _zapretService = new ZapretService(_archiveService.InstallDirectory);
        _settingsService = new SettingsService(_archiveService.InstallDirectory);
        _testService = new TestService();
        _tgProxyService = new TelegramProxyService();
        _tgProxyService.OnLog += msg => Avalonia.Threading.Dispatcher.UIThread.Post(() => SettingsStatus = msg);
        _config = _settingsService.LoadConfig();
        _discordRpc.Initialize();

                MtprotoIp = string.IsNullOrWhiteSpace(_config.MtprotoIp) ? "127.0.0.1" : _config.MtprotoIp;
        MtprotoPort = string.IsNullOrWhiteSpace(_config.MtprotoPort) ? "1443" : _config.MtprotoPort;

        if (!string.IsNullOrWhiteSpace(_config.MtprotoSecret))
        {
            MtprotoSecret = _config.MtprotoSecret;
            _tgProxyService.SetCustomSecret(MtprotoSecret);
        }
        else
        {
            MtprotoSecret = _tgProxyService.SecretHex;
            _config.MtprotoSecret = MtprotoSecret;
            _settingsService.SaveConfig(_config);
        }

        if (_config.AutoStartTelegramProxy)
        {
            TelegramBypassEnabled = true;
        }



        foreach (var domain in _testService.GetDefaultDomains())
            TestResults.Add(domain);

        RefreshState();

        if (IsInstalled && AutoStartBypassEnabled && !string.IsNullOrEmpty(SelectedStrategy))
        {
            StartSelectedStrategy();
        }
    }

    private void RefreshState()
    {
        IsInstalled = _archiveService.IsInstalled();
        WindowsAutoStartEnabled = _settingsService.IsWindowsAutoStartEnabled();
        AutoStartBypassEnabled = _config.AutoStartBypass;
        MinimizeToTrayEnabled = _config.MinimizeToTrayOnClose;

        if (!IsInstalled)
        {
            MainButtonText = "Install";
            StatusText = "Нажмите Install, чтобы выбрать архив";
            return;
        }

        Strategies.Clear();
        foreach (var bat in _zapretService.GetAvailableStrategies())
            Strategies.Add(bat);

        SelectedStrategy = Strategies.FirstOrDefault(s => s == _config.LastSelectedStrategy)
                           ?? Strategies.FirstOrDefault();

        GameFilterEnabled = _settingsService.IsGameFilterEnabled();
        IpSetEnabled = _settingsService.IsIpSetEnabled();

        UpdateButtonAppearance();
    }

        private void UpdateButtonAppearance()
    {
        if (!IsInstalled)
        {
            MainButtonText = "Install";
            StatusText = "Сборка не установлена";
        }
        else if (IsRunning)
        {
            MainButtonText = "Stop";
            StatusText = $"Работает: {SelectedStrategy}";
            _discordRpc.SetRunningStatus(SelectedStrategy ?? "Bypass");
        }
        else
        {
            MainButtonText = "Start";
            StatusText = "Готов к запуску";
            _discordRpc.SetIdleStatus();
        }
    }


    private void StartSelectedStrategy()
    {
        if (string.IsNullOrEmpty(SelectedStrategy)) return;

        try
        {
            _config.LastSelectedStrategy = SelectedStrategy;
            _settingsService.SaveConfig(_config);

            _zapretService.StartStrategy(SelectedStrategy);
            IsRunning = true;
            UpdateButtonAppearance();
        }
        catch (Exception ex)
        {
            StatusText = $"Ошибка: {ex.Message}";
        }
    }

    [RelayCommand]
    private void MainAction()
    {
        if (IsBusy) return;

        if (!IsInstalled)
        {
            SelectedTabIndex = 2;
            return;
        }

        if (IsRunning)
        {
            _zapretService.Stop();
            IsRunning = false;
            UpdateButtonAppearance();
        }
        else
        {
            StartSelectedStrategy();
        }
    }

    [RelayCommand]
    private async Task InstallFromArchiveAsync()
    {
        if (IsBusy) return;

        if (string.IsNullOrWhiteSpace(SelectedArchivePath) || !File.Exists(SelectedArchivePath))
        {
            SettingsStatus = "Сначала выберите .zip или .rar архив!";
            return;
        }

        IsBusy = true;
        SettingsStatus = "Остановка служб и распаковка...";

        try
        {
            if (IsRunning)
            {
                _zapretService.Stop();
                IsRunning = false;
            }

            _settingsService.RemoveWinDivertService();
            await _archiveService.InstallFromArchiveAsync(SelectedArchivePath);

            SettingsStatus = "Сборка успешно установлена!";
            RefreshState();
            SelectedTabIndex = 0;
        }
        catch (Exception ex)
        {
            SettingsStatus = $"Ошибка распаковки: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RunTestsAsync()
    {
        if (IsTesting) return;
        IsTesting = true;
        TestProgressText = "Проверка текущей стратегии...";
        try
        {
            await _testService.RunTestsAsync(TestResults);
            int passed = TestResults.Count(r => r.StatusIcon == "✅");
            TestProgressText = $"Готово: доступно {passed} из {TestResults.Count}";
        }
        finally
        {
            IsTesting = false;
        }
    }

    [RelayCommand]
    private async Task FindBestStrategyAsync()
    {
        if (IsTesting || !IsInstalled || Strategies.Count == 0) return;

        IsTesting = true;
        string? bestStrategy = null;
        int bestScore = -1;

        try
        {
            for (int i = 0; i < Strategies.Count; i++)
            {
                var strategy = Strategies[i];
                TestProgressText = $"Тест [{i + 1}/{Strategies.Count}]: {strategy}...";

                SelectedStrategy = strategy;
                _zapretService.StartStrategy(strategy);
                IsRunning = true;
                UpdateButtonAppearance();

                await Task.Delay(1500);
                await _testService.RunTestsAsync(TestResults);

                int score = TestResults.Count(r => r.StatusIcon == "✅");
                if (score > bestScore)
                {
                    bestScore = score;
                    bestStrategy = strategy;
                }

                if (score == TestResults.Count)
                    break;
            }

            if (bestStrategy != null)
            {
                SelectedStrategy = bestStrategy;
                _config.LastSelectedStrategy = bestStrategy;
                _settingsService.SaveConfig(_config);

                _zapretService.StartStrategy(bestStrategy);
                IsRunning = true;
                UpdateButtonAppearance();
                TestProgressText = $"Выбрана лучшая: {bestStrategy} ({bestScore}/{TestResults.Count})";
            }
        }
        catch (Exception ex)
        {
            TestProgressText = $"Ошибка подбора: {ex.Message}";
        }
        finally
        {
            IsTesting = false;
        }
    }

        private void RestartMtprotoIfEnabled()
    {
        if (!int.TryParse(MtprotoPort, out int port) || port <= 0 || port > 65535)
        {
            port = 1443;
            MtprotoPort = "1443";
        }

        _config.MtprotoIp = MtprotoIp;
        _config.MtprotoPort = MtprotoPort;
        _config.MtprotoSecret = MtprotoSecret;
        _settingsService.SaveConfig(_config);

        if (!TelegramBypassEnabled) return;

        _tgProxyService.SetCustomSecret(MtprotoSecret);
        _tgProxyService.Start(MtprotoIp, port);
        SettingsStatus = $"MTProto Proxy запущен на {MtprotoIp}:{port}";
    }

        partial void OnTelegramBypassEnabledChanged(bool value)
{
    _config.AutoStartTelegramProxy = value;
    _settingsService.SaveConfig(_config);

    if (value)
    {
        try
        {
            RestartMtprotoIfEnabled();
            if (IsInstalled)
            {
                _settingsService.SetTelegramBypass(true);
                if (IsRunning && !string.IsNullOrEmpty(SelectedStrategy))
                {
                    _zapretService.StartStrategy(SelectedStrategy);
                }
            }
        }
        catch (Exception ex)
        {
            SettingsStatus = $"Ошибка запуска MTProto: {ex.Message}";
        }
    }
    else
    {
        _tgProxyService.Stop();
        if (IsInstalled)
        {
            _settingsService.SetTelegramBypass(false);
            if (IsRunning && !string.IsNullOrEmpty(SelectedStrategy))
            {
                _zapretService.StartStrategy(SelectedStrategy);
            }
        }
        SettingsStatus = "MTProto Proxy остановлен";
    }
}



    partial void OnMtprotoIpChanged(string value) => RestartMtprotoIfEnabled();
    partial void OnMtprotoPortChanged(string value) => RestartMtprotoIfEnabled();
    partial void OnMtprotoSecretChanged(string value) => RestartMtprotoIfEnabled();

    [RelayCommand]
    private void RegenerateMtprotoSecret()
    {
        _tgProxyService.GenerateNewSecret();
        MtprotoSecret = _tgProxyService.SecretHex;
SettingsStatus = "Сгенерирован новый ключ MTProto!";
}
[RelayCommand]
private void ApplyProxyInTelegram()
{
try
{
if (!TelegramBypassEnabled)
TelegramBypassEnabled = true;
Process.Start(new ProcessStartInfo
{
FileName = _tgProxyService.ProxyLink,
UseShellExecute = true
});
}
catch
{
SettingsStatus = "Не удалось открыть Telegram. Введите IP, порт и ключ вручную.";
}
}
partial void OnGameFilterEnabledChanged(bool value)
{
    if (IsInstalled)
    {
        _settingsService.SetGameFilter(value);
        if (IsRunning && !string.IsNullOrEmpty(SelectedStrategy))
            _zapretService.StartStrategy(SelectedStrategy);
    }
}

partial void OnIpSetEnabledChanged(bool value)
{
    if (IsInstalled)
    {
        _settingsService.SetIpSetFilter(value);
        if (IsRunning && !string.IsNullOrEmpty(SelectedStrategy))
            _zapretService.StartStrategy(SelectedStrategy);
    }
}
partial void OnWindowsAutoStartEnabledChanged(bool value)
{
_settingsService.SetWindowsAutoStart(value);
}
partial void OnAutoStartBypassEnabledChanged(bool value)
{
_config.AutoStartBypass = value;
_settingsService.SaveConfig(_config);
}
partial void OnMinimizeToTrayEnabledChanged(bool value)
{
_config.MinimizeToTrayOnClose = value;
_settingsService.SaveConfig(_config);
}
public void FullShutdown()
{
_discordRpc.Dispose();
_tgProxyService.Stop();
_zapretService.Stop();
}
}