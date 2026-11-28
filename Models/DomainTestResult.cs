using CommunityToolkit.Mvvm.ComponentModel;

namespace Zapret.Models;

public partial class DomainTestResult : ObservableObject
{
    public string Domain { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;

    [ObservableProperty]
    private string _statusIcon = "⏳"; // ⏳ - ждёт, ✅ - успех, ❌ - ошибка

    [ObservableProperty]
    private string _details = "Ожидание...";
}
