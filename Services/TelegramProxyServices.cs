using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Zapret.Services;

public class TelegramProxyService
{
    private const int SecretLen = 16;
    private const int HeaderLen = 64;
    private const int BufLen = 16384;

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private byte[] _rawSecret = new byte[SecretLen];

    public event Action<string>? OnLog;

    public bool IsRunning { get; private set; }
    public string BindIp { get; private set; } = "127.0.0.1";
    public int Port { get; private set; } = 1443;
    public string SecretHex { get; private set; } = string.Empty;

    public string ProxyLink => $"tg://proxy?server={BindIp}&port={Port}&secret={SecretHex}";

    private static string GetKwsIp(int dc) => dc switch
    {
        1 => "149.154.175.53",
        2 => "149.154.167.220",
        3 => "149.154.175.100",
        4 => "149.154.167.92",
        5 => "91.108.56.100",
        _ => "149.154.167.220"
    };

    public TelegramProxyService()
    {
        GenerateNewSecret();
    }

    public void GenerateNewSecret()
    {
        RandomNumberGenerator.Fill(_rawSecret);
        SecretHex = Convert.ToHexString(_rawSecret).ToLowerInvariant();
    }

    public void SetCustomSecret(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return;
        var clean = hex.Trim().ToLowerInvariant();
        if (clean.StartsWith("dd") || clean.StartsWith("ee"))
            clean = clean.Substring(2);

        if (clean.Length >= 32)
        {
            try
            {
                _rawSecret = Convert.FromHexString(clean.Substring(0, 32));
                SecretHex = clean.Substring(0, 32);
            }
            catch { }
        }
    }

    public void Start(string ip = "127.0.0.1", int port = 1443)
    {
        Stop();
        BindIp = string.IsNullOrWhiteSpace(ip) ? "127.0.0.1" : ip.Trim();
        Port = port > 0 ? port : 1443;

        var parsedIp = IPAddress.TryParse(BindIp, out var addr) ? addr : IPAddress.Loopback;
        _cts = new CancellationTokenSource();
        _listener = new TcpListener(parsedIp, Port);
        _listener.Start();
        IsRunning = true;

        _ = AcceptClientsAsync(_cts.Token);
    }

    public void Stop()
    {
        IsRunning = false;
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _listener = null;
    }

    private async Task AcceptClientsAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested && _listener != null)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(token);
                _ = HandleClientAsync(client, token);
            }
            catch
            {
                break;
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken token)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                var clientStream = client.GetStream();

                // 1. Читаем 64-байтный заголовок от Telegram
                var header64 = new byte[HeaderLen];
                int totalRead = 0;
                while (totalRead < HeaderLen)
                {
                    int r = await clientStream.ReadAsync(header64, totalRead, HeaderLen - totalRead, token);
                    if (r <= 0) return;
                    totalRead += r;
                }

                // 2. Расшифровываем заголовок клиента
                GetClientCiphers(header64, out byte[] cliDecKey, out byte[] cliDecIv, out byte[] cliEncKey, out byte[] cliEncIv);
                var cliDecState = new CtrState(cliDecKey, cliDecIv);
                var cliEncState = new CtrState(cliEncKey, cliEncIv);

                byte[] decryptedHeader = cliDecState.Transform(header64, 0, HeaderLen);

                short rawDcId = BitConverter.ToInt16(decryptedHeader, 60);
                int absDc = Math.Abs((int)rawDcId);
                if (absDc > 10000) absDc -= 10000;
                if (absDc < 1 || absDc > 5) absDc = 2;

                // 3. Формируем заголовок Obfuscated2 для WebSocket Telegram
                byte[] upstreamHeader = new byte[HeaderLen];
                RandomNumberGenerator.Fill(upstreamHeader);
                Array.Copy(decryptedHeader, 56, upstreamHeader, 56, 8);

                byte[] upEncKey = upstreamHeader.Skip(8).Take(32).ToArray();
                byte[] upEncIv = upstreamHeader.Skip(40).Take(16).ToArray();
                byte[] revUp = upstreamHeader.Skip(8).Take(48).Reverse().ToArray();
                byte[] upDecKey = revUp.Take(32).ToArray();
                byte[] upDecIv = revUp.Skip(32).Take(16).ToArray();

                var upEncState = new CtrState(upEncKey, upEncIv);
                var upDecState = new CtrState(upDecKey, upDecIv);

                byte[] encryptedFull = upEncState.Transform(upstreamHeader, 0, HeaderLen);
                Array.Copy(encryptedFull, 56, upstreamHeader, 56, 8);

                OnLog?.Invoke($"Подключение к DC{absDc}...");

                // 4. Подключаемся напрямую по IP kws-шлюза + режем TLS ClientHello по 1 байту
                using var handler = new SocketsHttpHandler
                {
                    ConnectTimeout = TimeSpan.FromSeconds(5),
                    ConnectCallback = async (context, ct) =>
                    {
                        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
                        {
                            NoDelay = true
                        };

                        await socket.ConnectAsync(IPAddress.Parse(GetKwsIp(absDc)), 443, ct);

                        return new TlsFragmentStream(new NetworkStream(socket, ownsSocket: true));
                    }
                };

                using var invoker = new HttpMessageInvoker(handler);
                using var ws = new ClientWebSocket();
                ws.Options.AddSubProtocol("binary");
                ws.Options.SetRequestHeader("Origin", "https://telegram.org");
                ws.Options.SetRequestHeader("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");

                var wsUri = new Uri($"wss://kws{absDc}.web.telegram.org/apiws");
                await ws.ConnectAsync(wsUri, invoker, token);

                OnLog?.Invoke($"MTProto Proxy активен (DC{absDc})");

                await ws.SendAsync(new ArraySegment<byte>(upstreamHeader), WebSocketMessageType.Binary, true, token);

                // 5. Пересылаем трафик в обе стороны
                var c2s = Task.Run(async () =>
                {
                    var buf = new byte[BufLen];
                    while (!token.IsCancellationRequested && ws.State == WebSocketState.Open)
                    {
                        int read = await clientStream.ReadAsync(buf, 0, buf.Length, token);
                        if (read <= 0) break;

                        var plain = cliDecState.Transform(buf, 0, read);
                        var reEncrypted = upEncState.Transform(plain, 0, read);
                        await ws.SendAsync(new ArraySegment<byte>(reEncrypted, 0, read), WebSocketMessageType.Binary, true, token);
                    }
                }, token);

                var s2c = Task.Run(async () =>
                {
                    var buf = new byte[BufLen];
                    while (!token.IsCancellationRequested && ws.State == WebSocketState.Open)
                    {
                        var res = await ws.ReceiveAsync(new ArraySegment<byte>(buf), token);
                        if (res.MessageType == WebSocketMessageType.Close || res.Count == 0) break;

                        var plain = upDecState.Transform(buf, 0, res.Count);
                        var reEncrypted = cliEncState.Transform(plain, 0, res.Count);
                        await clientStream.WriteAsync(reEncrypted, 0, res.Count, token);
                        await clientStream.FlushAsync(token);
                    }
                }, token);

                await Task.WhenAny(c2s, s2c);
            }
            catch (Exception ex)
            {
                string err = ex.InnerException?.Message ?? ex.Message;
                OnLog?.Invoke($"Ошибка MTProto: {err}");
            }
        }
    }

    private void GetClientCiphers(byte[] header64, out byte[] decKey, out byte[] decIv, out byte[] encKey, out byte[] encIv)
    {
        decKey = SHA256.HashData(header64.Skip(8).Take(32).Concat(_rawSecret).ToArray());
        decIv = header64.Skip(40).Take(16).ToArray();

        byte[] rev = header64.Skip(8).Take(48).Reverse().ToArray();
        encKey = SHA256.HashData(rev.Take(32).Concat(_rawSecret).ToArray());
        encIv = rev.Skip(32).Take(16).ToArray();
    }

    private class TlsFragmentStream : Stream
    {
        private readonly Stream _inner;
        private bool _firstPacketSent;

        public TlsFragmentStream(Stream inner) => _inner = inner;

        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => _inner.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var span = buffer.Span;
            if (!_firstPacketSent && buffer.Length > 10 && span[0] == 0x16 && span[1] == 0x03)
            {
                _firstPacketSent = true;
                for (int i = 0; i < buffer.Length; i++)
{
await _inner.WriteAsync(buffer.Slice(i, 1), cancellationToken);
await _inner.FlushAsync(cancellationToken);
}
return;
}
_firstPacketSent = true;
await _inner.WriteAsync(buffer, cancellationToken);
}
public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);
public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => _inner.ReadAsync(buffer, cancellationToken);
public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
public override void Flush() => _inner.Flush();
public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);
public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
public override void SetLength(long value) => throw new NotSupportedException();
protected override void Dispose(bool disposing)
{
if (disposing) _inner.Dispose();
base.Dispose(disposing);
}
}
private class CtrState
{
private readonly ICryptoTransform _encryptor;
private readonly byte[] _counter;
private readonly byte[] _keystream = new byte[SecretLen];
private int _blockOffset = SecretLen;
public CtrState(byte[] key, byte[] iv)
{
using var aes = Aes.Create();
aes.Key = key;
aes.Mode = CipherMode.ECB;
aes.Padding = PaddingMode.None;
_encryptor = aes.CreateEncryptor();
_counter = (byte[])iv.Clone();
}
public byte[] Transform(byte[] data, int offset, int count)
{
byte[] result = new byte[count];
for (int i = 0; i < count; i++)
{
if (_blockOffset == SecretLen)
{
_encryptor.TransformBlock(_counter, 0, SecretLen, _keystream, 0);
for (int k = 15; k >= 0; k--)
if (++_counter[k] != 0) break;
_blockOffset = 0;
}
result[i] = (byte)(data[offset + i] ^ _keystream[_blockOffset++]);
}
return result;
}
}
}