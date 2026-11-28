using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Http;
using System.Threading.Tasks;
using Zapret.Models;

namespace Zapret.Services;

public class TestService
{
    private readonly HttpClient _http;

    public TestService()
    {
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true
        };

        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(4)
        };
        _http.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
    }

    public List<DomainTestResult> GetDefaultDomains()
    {
        return new List<DomainTestResult>
        {

            new() { Domain = "YouTube (Главная)", Url = "https://youtube.com" },
            new() { Domain = "YouTube Видео (googlevideo 1)", Url = "https://googlevideo.com" },
            new() { Domain = "YouTube Видео (googlevideo 2)", Url = "https://googlevideo.com" },
            new() { Domain = "YouTube Превью (://ytimg.com)", Url = "https://://ytimg.com/vi/dQw4w9WgXcQ/hqdefault.jpg" },
            new() { Domain = "YouTube API (youtubei)", Url = "https://googleapis.com" },


            new() { Domain = "Discord (Основной)", Url = "https://discord.com" },
            new() { Domain = "Discord Gateway", Url = "https://discord.gg" },
            new() { Domain = "Discord CDN (Медиа)", Url = "https://discordapp.com" },
            new() { Domain = "Discord Media Proxy", Url = "https://discordapp.net" },


            new() { Domain = "Telegram Web", Url = "https://telegram.org" },
            new() { Domain = "Telegram (t.me)", Url = "https://t.me" },
            new() { Domain = "Telegram API", Url = "https://telegram.org" },


            new() { Domain = "Cloudflare (Сеть)", Url = "https://1.1.1" }
        };
    }

    public async Task RunTestsAsync(IEnumerable<DomainTestResult> domains)
    {
        foreach (var item in domains)
        {
            item.StatusIcon = "⏳";
            item.Details = "Проверка...";

            var sw = Stopwatch.StartNew();
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, item.Url);
                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
                sw.Stop();

                item.StatusIcon = "✅";
                item.Details = $"{(int)response.StatusCode} ({sw.ElapsedMilliseconds} мс)";
            }
            catch (TaskCanceledException)
            {
                item.StatusIcon = "❌";
                item.Details = "Таймаут";
            }
            catch
            {
                item.StatusIcon = "❌";
                item.Details = "Недоступен";
            }
        }
    }
}
