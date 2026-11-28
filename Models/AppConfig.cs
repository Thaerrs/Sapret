namespace Zapret.Models;

public class AppConfig
{
    public string InstalledVersion { get; set; } = string.Empty;
    public string LastSelectedStrategy { get; set; } = string.Empty;
    public bool AutoStartBypass { get; set; } = false;
    public bool MinimizeToTrayOnClose { get; set; } = true;

    // Сохранение настроек MTProto Proxy
    public bool AutoStartTelegramProxy { get; set; } = false;
    public string MtprotoIp { get; set; } = "127.0.0.1";
    public string MtprotoPort { get; set; } = "1443";
    public string MtprotoSecret { get; set; } = string.Empty;
}
