using System;
using System.Diagnostics;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Zapret.Services;

public class DiscordRpcService : IDisposable
{
    private NamedPipeClientStream? _pipe;
    private CancellationTokenSource? _cts;
    private readonly object _lock = new();
    private bool _isConnected;

    private string _currentDetails = "by Incolis";
    private string _currentState = "Ожидание запуска...";
    private long? _currentTimestamp;

    private const string ApplicationId = "1519364917101203476";

    public void Initialize()
    {
        if (string.IsNullOrWhiteSpace(ApplicationId))
            return;

        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                if (!_isConnected || _pipe == null || !_pipe.IsConnected)
                {
                    await TryConnectAsync(token);
                }

                if (_isConnected)
                {
                    SendCurrentActivitySync();
                }

                try
                {
                    await Task.Delay(15000, token);
                }
                catch (TaskCanceledException)
                {
                    break;
                }
            }
        }, token);
    }

    private async Task TryConnectAsync(CancellationToken token)
    {
        for (int i = 0; i < 10; i++)
        {
            if (token.IsCancellationRequested) return;

            try
            {
                _pipe?.Dispose();
                var pipe = new NamedPipeClientStream(".", $"discord-ipc-{i}", PipeDirection.InOut);
                pipe.Connect(300);
                _pipe = pipe;

                SendFrame(0, new { v = 1, client_id = ApplicationId });
                ReadResponseFrame();

                await Task.Delay(300, token);
                _isConnected = true;
                return;
            }
            catch
            {
                _isConnected = false;
            }
        }
    }

    public void SetIdleStatus()
    {
        _currentDetails = "by Incolis";
        _currentState = "Ожидание запуска...";
        _currentTimestamp = null;

        if (_isConnected)
            Task.Run(SendCurrentActivitySync);
    }

    public void SetRunningStatus(string strategyName)
    {
        _currentDetails = "by Incolis";
        _currentState = $"Активен: {strategyName}";
        _currentTimestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        if (_isConnected)
            Task.Run(SendCurrentActivitySync);
    }

    private void SendCurrentActivitySync()
    {
        if (!_isConnected || _pipe == null || !_pipe.IsConnected)
            return;

        try
        {
            int targetPid = Process.GetProcessesByName("explorer").FirstOrDefault()?.Id ?? 1000;

            object activity = _currentTimestamp.HasValue
                ? new
                {
                    details = _currentDetails,
                    state = _currentState,
                    timestamps = new { start = _currentTimestamp.Value },
                    instance = false
                }
                : new
                {
                    details = _currentDetails,
                    state = _currentState,
                    instance = false
                };

            var payload = new
            {
                cmd = "SET_ACTIVITY",
                args = new
                {
                    pid = targetPid,
                    activity
                },
                nonce = Guid.NewGuid().ToString()
            };

            SendFrame(1, payload);
            ReadResponseFrame();
        }
        catch
        {
            _isConnected = false;
        }
    }

    private void SendFrame(int opcode, object data)
    {
        lock (_lock)
        {
            if (_pipe == null || !_pipe.IsConnected) return;

            string json = JsonSerializer.Serialize(data);
            byte[] payloadBytes = Encoding.UTF8.GetBytes(json);

            byte[] header = GC.AllocateUninitializedArray<byte>(8);
            BitConverter.TryWriteBytes(header.AsSpan(0, 4), opcode);
            BitConverter.TryWriteBytes(header.AsSpan(4, 4), payloadBytes.Length);

            _pipe.Write(header, 0, 8);
            _pipe.Write(payloadBytes, 0, payloadBytes.Length);
            _pipe.Flush();
        }
    }

    private void ReadResponseFrame()
    {
        if (_pipe == null || !_pipe.IsConnected) return;

        byte[] header = GC.AllocateUninitializedArray<byte>(8);
        int read = _pipe.Read(header, 0, 8);
        if (read == 8)
        {
            int length = BitConverter.ToInt32(header, 4);
            if (length > 0 && length < 65536)
            {
                byte[] buffer = GC.AllocateUninitializedArray<byte>(length);
                _pipe.ReadExactly(buffer, 0, length);
            }
        }
    }

    public void Dispose()
    {
        try
        {
            _cts?.Cancel();
            _isConnected = false;
            _pipe?.Dispose();
            _pipe = null;
        }
        catch { }
    }
}
