using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Zapret.Services;

public class TelegramProxyService
{
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private byte[] _rawSecret = GC.AllocateUninitializedArray<byte>(16);

    public bool IsRunning { get; private set; }
    public string BindIp { get; private set; } = "127.0.0.1";
    public int Port { get; private set; } = 1443;
    public string SecretHex { get; private set; } = string.Empty;

    public string ProxyLink => $"tg://proxy?server={BindIp}&port={Port}&secret={SecretHex}";

    public TelegramProxyService()
    {
        GenerateNewSecret();
    }

    public void GenerateNewSecret()
    {
        RandomNumberGenerator.Fill(_rawSecret);
        SecretHex = "dd" + Convert.ToHexString(_rawSecret).ToLowerInvariant();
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
                SecretHex = hex.Trim().ToLowerInvariant();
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

                var header64 = GC.AllocateUninitializedArray<byte>(64);
                int totalRead = 0;
                while (totalRead < 64)
                {
                    int r = await clientStream.ReadAsync(header64.AsMemory(totalRead, 64 - totalRead), token);
                    if (r <= 0) return;
                    totalRead += r;
                }

                GetClientCiphers(header64, out byte[] cliDecKey, out byte[] cliDecIv, out byte[] cliEncKey, out byte[] cliEncIv);
                var cliDecState = new CtrState(cliDecKey, cliDecIv);
                var cliEncState = new CtrState(cliEncKey, cliEncIv);

                byte[] decryptedHeader = cliDecState.Transform(header64, 0, 64);
                short rawDcId = BitConverter.ToInt16(decryptedHeader, 60);
                int absDc = Math.Abs((int)rawDcId);
                if (absDc < 1 || absDc > 5) absDc = 2;

                byte[] upstreamHeader = GC.AllocateUninitializedArray<byte>(64);
                RandomNumberGenerator.Fill(upstreamHeader);
                Array.Copy(decryptedHeader, 56, upstreamHeader, 56, 8);

                byte[] upEncKey = upstreamHeader.Skip(8).Take(32).ToArray();
                byte[] upEncIv = upstreamHeader.Skip(40).Take(16).ToArray();
                byte[] revUp = upstreamHeader.Skip(8).Take(48).Reverse().ToArray();
                byte[] upDecKey = revUp.Take(32).ToArray();
                byte[] upDecIv = revUp.Skip(32).Take(16).ToArray();

                var upEncState = new CtrState(upEncKey, upEncIv);
                var upDecState = new CtrState(upDecKey, upDecIv);


                byte[] encryptedFull = upEncState.Transform(upstreamHeader, 0, 64);
                Array.Copy(encryptedFull, 56, upstreamHeader, 56, 8);


                using var ws = new ClientWebSocket();
                ws.Options.AddSubProtocol("binary");
                ws.Options.SetRequestHeader("Origin", "https://telegram.org");
                ws.Options.SetRequestHeader("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");

                var wsUri = new Uri($"wss://kws{absDc}.web.telegram.org/apiws");
                await ws.ConnectAsync(wsUri, token);


                await ws.SendAsync(upstreamHeader, WebSocketMessageType.Binary, true, token);


                var c2s = Task.Run(async () =>
                {
                    var buf = GC.AllocateUninitializedArray<byte>(8192);
                    while (!token.IsCancellationRequested && ws.State == WebSocketState.Open)
                    {
                        int read = await clientStream.ReadAsync(buf, token);
                        if (read <= 0) break;

                        var plain = cliDecState.Transform(buf, 0, read);
                        var reEncrypted = upEncState.Transform(plain, 0, read);
                        await ws.SendAsync(reEncrypted, WebSocketMessageType.Binary, true, token);
                    }
                }, token);

                var s2c = Task.Run(async () =>
                {
                    var buf = GC.AllocateUninitializedArray<byte>(8192);
                    while (!token.IsCancellationRequested && ws.State == WebSocketState.Open)
                    {
                        var res = await ws.ReceiveAsync(buf, token);
                        if (res.MessageType == WebSocketMessageType.Close || res.Count == 0) break;

                        var plain = upDecState.Transform(buf, 0, res.Count);
                        var reEncrypted = cliEncState.Transform(plain, 0, res.Count);
                        await clientStream.WriteAsync(reEncrypted, token);
                        await clientStream.FlushAsync(token);
                    }
                }, token);

                await Task.WhenAny(c2s, s2c);
            }
            catch
            {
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

    private class CtrState
    {
        private readonly ICryptoTransform _encryptor;
        private readonly byte[] _counter;
        private readonly byte[] _keystream = GC.AllocateUninitializedArray<byte>(16);
        private int _blockOffset = 16;

        public CtrState(byte[] key, byte[] iv)
        {
            var aes = Aes.Create();
            aes.Key = key;
            aes.Mode = CipherMode.ECB;
            aes.Padding = PaddingMode.None;
            _encryptor = aes.CreateEncryptor();
            _counter = (byte[])iv.Clone();
        }

        public byte[] Transform(byte[] data, int offset, int count)
        {
            byte[] result = GC.AllocateUninitializedArray<byte>(count);
            for (int i = 0; i < count; i++)
            {
                if (_blockOffset == 16)
                {
                    _encryptor.TransformBlock(_counter, 0, 16, _keystream, 0);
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
