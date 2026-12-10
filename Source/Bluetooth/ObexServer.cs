using System.Diagnostics;
using System.IO;
using System.Text;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;

namespace BlueDrop.Bluetooth;

public sealed record TransferStartedEventArgs(string FileName, long TotalBytes, string SenderName);
public sealed record TransferProgressEventArgs(string FileName, long BytesReceived, long TotalBytes, double BytesPerSecond, string SenderName);
public sealed record TransferCompletedEventArgs(string FileName, string FullPath, long TotalBytes, double AverageBytesPerSecond, string SenderName);
public sealed record TransferFailedEventArgs(string FileName, string Reason, string SenderName);

internal sealed class ObexServer : IDisposable
{
    private readonly BluetoothRadioManager _radioManager;
    private RfcommServiceProvider? _provider;
    private StreamSocketListener? _listener;
    private CancellationTokenSource? _cts;
    private readonly string _logPath;
    private readonly object _logLock = new();

    public bool IsListening { get; private set; }
    public byte RfcommChannel { get; private set; }
    public string SaveDirectory { get; set; }
    public bool AutoAccept { get; set; } = true;
    public string LogFilePath => _logPath;

    public Func<string, string, long, Task<bool>>? ConfirmIncomingFileAsync { get; set; }

    public event Action<TransferStartedEventArgs>? TransferStarted;
    public event Action<TransferProgressEventArgs>? TransferProgress;
    public event Action<TransferCompletedEventArgs>? TransferCompleted;
    public event Action<TransferFailedEventArgs>? TransferFailed;
    public event Action<string>? ServerError;
    public event Action<string>? LogMessage;

    public ObexServer(BluetoothRadioManager radioManager, string saveDirectory)
    {
        _radioManager = radioManager;
        SaveDirectory = saveDirectory;
        _logPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BlueDrop",
            "bluedrop.log");
    }

    private void Log(string message)
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        LogMessage?.Invoke(line);
        try
        {
            lock (_logLock)
            {
                string? dir = Path.GetDirectoryName(_logPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.AppendAllText(_logPath, line + Environment.NewLine);
            }
        }
        catch
        {
            // Ignore log write errors
        }
    }

    public async Task<(bool Ok, string Message)> StartAsync(bool discoverable)
    {
        Stop();

        try
        {
            var adapter = await BluetoothAdapter.GetDefaultAsync();
            if (adapter is null || !adapter.IsClassicSupported)
            {
                return (false, "No Bluetooth Classic adapter found. Make sure Bluetooth is turned on.");
            }

            _provider = await RfcommServiceProvider.CreateAsync(RfcommServiceId.ObexObjectPush);
            _listener = new StreamSocketListener();
            _listener.ConnectionReceived += OnConnectionReceived;

            await _listener.BindServiceNameAsync(
                _provider.ServiceId.AsString(),
                SocketProtectionLevel.BluetoothEncryptionAllowNullAuthentication);

            if (byte.TryParse(_listener.Information.LocalPort, out byte ch))
            {
                RfcommChannel = ch;
            }

            // 0x0009: BluetoothProfileDescriptorList (OBEX Object Push v1.2)
            var prof = new DataWriter();
            prof.WriteBytes([0x35, 0x08, 0x35, 0x06, 0x19, 0x11, 0x05, 0x09, 0x01, 0x02]);
            _provider.SdpRawAttributes[0x0009] = prof.DetachBuffer();

            // 0x0100: ServiceName
            var nameWriter = new DataWriter();
            var nameBytes = Encoding.UTF8.GetBytes("OBEX Object Push");
            nameWriter.WriteByte(0x25);
            nameWriter.WriteByte((byte)nameBytes.Length);
            nameWriter.WriteBytes(nameBytes);
            _provider.SdpRawAttributes[0x0100] = nameWriter.DetachBuffer();

            // 0x0303: SupportedFormatsList (vCard/vCal/iCal/vNote/vMessage + Any 0xFF)
            var sfl = new DataWriter();
            sfl.WriteBytes([0x35, 0x0E, 0x08, 0x01, 0x08, 0x02, 0x08, 0x03, 0x08, 0x04, 0x08, 0x05, 0x08, 0x06, 0x08, 0xFF]);
            _provider.SdpRawAttributes[0x0303] = sfl.DetachBuffer();

            _provider.StartAdvertising(_listener, discoverable);
            _radioManager.EnsureConnectable();
            if (discoverable)
            {
                _radioManager.SetDiscoverable(true);
            }

            _cts = new CancellationTokenSource();
            IsListening = true;
            Log($"Listening via WinRT RFCOMM on channel {RfcommChannel} (discoverable={discoverable})");
            return (true, $"Listening on RFCOMM channel {RfcommChannel}");
        }
        catch (Exception ex)
        {
            Log($"StartAsync failed: {ex.GetType().Name}: {ex.Message}");
            Stop();
            return (false, "Bluetooth is off or unavailable. Turn on Bluetooth in Windows and click Retry.");
        }
    }

    public void UpdateDiscoverable(bool discoverable)
    {
        if (!IsListening || _provider is null || _listener is null) return;
        try
        {
            _provider.StopAdvertising();
            _provider.StartAdvertising(_listener, discoverable);
            _radioManager.SetDiscoverable(discoverable);
            Log($"Discoverable set to {discoverable}");
        }
        catch (Exception ex)
        {
            Log($"UpdateDiscoverable error: {ex.Message}");
        }
    }

    private async void OnConnectionReceived(StreamSocketListener sender, StreamSocketListenerConnectionReceivedEventArgs args)
    {
        var ct = _cts?.Token ?? CancellationToken.None;
        string senderName = args.Socket.Information.RemoteAddress?.CanonicalName ?? "Bluetooth Device";
        try
        {
            using var device = await BluetoothDevice.FromHostNameAsync(args.Socket.Information.RemoteHostName);
            if (!string.IsNullOrWhiteSpace(device?.Name))
            {
                senderName = device.Name.Trim();
            }
        }
        catch
        {
            // Keep canonical address fallback
        }

        Log($"Incoming RFCOMM connection from '{senderName}'");

        _ = Task.Run(async () =>
        {
            using var stream = new WinRtSocketStream(args.Socket);
            await HandleObexSessionAsync(stream, senderName, ct).ConfigureAwait(false);
        }, ct);
    }

    /// <summary>
    /// Handles a full OBEX Object Push session over an arbitrary byte stream.
    /// </summary>
    public async Task HandleObexSessionAsync(Stream stream, string senderName, CancellationToken ct)
    {
        byte[] packetBuffer = new byte[65536];
        ActiveTransfer? active = null;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                int headerRead = await ReadExactOrEofAsync(stream, packetBuffer, 0, 3, ct).ConfigureAwait(false);
                if (headerRead == 0)
                {
                    Log($"Session ended (EOF) from '{senderName}'");
                    break;
                }

                byte opcode = packetBuffer[0];
                int packetLen = (packetBuffer[1] << 8) | packetBuffer[2];
                if (packetLen < 3)
                {
                    Log($"Invalid OBEX packet length {packetLen} from '{senderName}'");
                    await SendResponseAsync(stream, 0xC0, ct).ConfigureAwait(false);
                    break;
                }

                int remaining = packetLen - 3;
                if (remaining > 0)
                {
                    int bodyRead = await ReadExactOrEofAsync(stream, packetBuffer, 3, remaining, ct).ConfigureAwait(false);
                    if (bodyRead < remaining)
                    {
                        Log($"Truncated OBEX packet from '{senderName}' (got {bodyRead}/{remaining})");
                        break;
                    }
                }

                switch (opcode)
                {
                    case 0x80: // CONNECT
                    {
                        int clientMax = packetLen >= 7 ? (packetBuffer[5] << 8) | packetBuffer[6] : 0;
                        Log($"OBEX CONNECT from '{senderName}' (clientMax={clientMax})");
                        byte[] resp = [0xA0, 0x00, 0x07, 0x10, 0x00, 0xFF, 0xFE];
                        await stream.WriteAsync(resp, ct).ConfigureAwait(false);
                        break;
                    }

                    case 0x02: // PUT (non-final)
                    case 0x82: // PUT (final)
                    {
                        bool isFinal = (opcode & 0x80) != 0;
                        var parsed = ParsePutHeaders(packetBuffer, 3, packetLen);

                        if (active is null)
                        {
                            string rawName = parsed.Name ?? $"Bluetooth_{DateTime.Now:yyyyMMdd_HHmmss}.bin";
                            string safeName = SanitizeFileName(rawName);
                            long expectedSize = parsed.TotalLength;
                            Log($"OBEX PUT start: '{safeName}' ({expectedSize} B, SRM={parsed.SrmEnable}, final={isFinal})");

                            if (!AutoAccept && ConfirmIncomingFileAsync is not null)
                            {
                                bool accepted = await ConfirmIncomingFileAsync(senderName, safeName, expectedSize).ConfigureAwait(false);
                                if (!accepted)
                                {
                                    Log($"User declined '{safeName}'");
                                    await SendResponseAsync(stream, 0xC3, ct).ConfigureAwait(false);
                                    TransferFailed?.Invoke(new TransferFailedEventArgs(safeName, "Declined", senderName));
                                    break;
                                }
                            }

                            Directory.CreateDirectory(SaveDirectory);
                            string finalPath = GetUniqueFilePath(SaveDirectory, safeName);
                            string partPath = finalPath + ".part";
                            var fs = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, FileOptions.SequentialScan);
                            active = new ActiveTransfer(Path.GetFileName(finalPath), finalPath, partPath, fs, expectedSize);
                            TransferStarted?.Invoke(new TransferStartedEventArgs(active.FileName, active.ExpectedLength, senderName));
                        }

                        if (parsed.BodyLength > 0)
                        {
                            active.FileStream.Write(packetBuffer, parsed.BodyOffset, parsed.BodyLength);
                            active.BytesReceived += parsed.BodyLength;
                        }

                        if (parsed.SrmEnable && !parsed.SrmWait && !active.SrmActive)
                        {
                            active.SrmActive = true;
                            if (!isFinal)
                            {
                                byte[] srmResp = [0x90, 0x00, 0x05, 0x97, 0x01];
                                await stream.WriteAsync(srmResp, ct).ConfigureAwait(false);
                            }
                        }
                        else if (!isFinal && (!active.SrmActive || parsed.SrmWait))
                        {
                            await SendResponseAsync(stream, 0x90, ct).ConfigureAwait(false);
                        }

                        if (isFinal)
                        {
                            await active.FileStream.FlushAsync(ct).ConfigureAwait(false);
                            active.FileStream.Dispose();

                            if (File.Exists(active.FinalPath))
                            {
                                File.Delete(active.FinalPath);
                            }
                            File.Move(active.PartPath, active.FinalPath);

                            double avgSpeed = active.GetAverageBytesPerSecond();
                            long finalBytes = active.BytesReceived;
                            string finishedName = active.FileName;
                            string finishedPath = active.FinalPath;
                            active = null;

                            await SendResponseAsync(stream, 0xA0, ct).ConfigureAwait(false);
                            Log($"OBEX PUT complete: '{finishedName}' ({finalBytes} B)");
                            TransferCompleted?.Invoke(new TransferCompletedEventArgs(finishedName, finishedPath, finalBytes, avgSpeed, senderName));
                        }
                        else
                        {
                            active.MaybeEmitProgress(senderName, TransferProgress);
                        }
                        break;
                    }

                    case 0xFF: // ABORT
                    {
                        Log($"OBEX ABORT from '{senderName}'");
                        if (active is not null)
                        {
                            string abortedName = active.FileName;
                            active.AbortAndCleanup();
                            active = null;
                            TransferFailed?.Invoke(new TransferFailedEventArgs(abortedName, "Cancelled by sender", senderName));
                        }
                        await SendResponseAsync(stream, 0xA0, ct).ConfigureAwait(false);
                        break;
                    }

                    case 0x81: // DISCONNECT
                    {
                        Log($"OBEX DISCONNECT from '{senderName}'");
                        if (active is not null)
                        {
                            string lostName = active.FileName;
                            active.AbortAndCleanup();
                            active = null;
                            TransferFailed?.Invoke(new TransferFailedEventArgs(lostName, "Disconnected mid-transfer", senderName));
                        }
                        await SendResponseAsync(stream, 0xA0, ct).ConfigureAwait(false);
                        return;
                    }

                    default:
                    {
                        Log($"Unsupported OBEX opcode 0x{opcode:X2} from '{senderName}'");
                        await SendResponseAsync(stream, 0xD1, ct).ConfigureAwait(false);
                        break;
                    }
                }
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Log($"Session error from '{senderName}': {ex.GetType().Name}: {ex.Message}");
            if (active is not null)
            {
                string failedName = active.FileName;
                active.AbortAndCleanup();
                active = null;
                TransferFailed?.Invoke(new TransferFailedEventArgs(failedName, ex.Message, senderName));
            }
            else
            {
                ServerError?.Invoke($"Connection closed ({senderName}): {ex.Message}");
            }
        }
        finally
        {
            if (active is not null)
            {
                active.AbortAndCleanup();
            }
        }
    }

    private static async Task SendResponseAsync(Stream stream, byte code, CancellationToken ct)
    {
        byte[] resp = [code, 0x00, 0x03];
        await stream.WriteAsync(resp, ct).ConfigureAwait(false);
    }

    private static async Task<int> ReadExactOrEofAsync(Stream stream, byte[] buffer, int offset, int count, CancellationToken ct)
    {
        int total = 0;
        while (total < count)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(offset + total, count - total), ct).ConfigureAwait(false);
            if (n == 0)
            {
                return total;
            }
            total += n;
        }
        return total;
    }

    private static PutHeaders ParsePutHeaders(byte[] buf, int start, int end)
    {
        var result = new PutHeaders();
        int pos = start;

        while (pos < end)
        {
            byte hi = buf[pos++];
            int encoding = hi & 0xC0;

            switch (encoding)
            {
                case 0x00:
                {
                    if (pos + 2 > end) return result;
                    int len = (buf[pos] << 8) | buf[pos + 1];
                    int payloadStart = pos + 2;
                    int payloadLen = Math.Max(0, len - 3);
                    if (payloadStart + payloadLen > end) return result;

                    if (hi == 0x01 && payloadLen >= 2)
                    {
                        string text = Encoding.BigEndianUnicode.GetString(buf, payloadStart, payloadLen);
                        result.Name = text.TrimEnd('\0');
                    }
                    pos = payloadStart + payloadLen;
                    break;
                }

                case 0x40:
                {
                    if (pos + 2 > end) return result;
                    int len = (buf[pos] << 8) | buf[pos + 1];
                    int payloadStart = pos + 2;
                    int payloadLen = Math.Max(0, len - 3);
                    if (payloadStart + payloadLen > end) return result;

                    if (hi == 0x48 || hi == 0x49)
                    {
                        result.BodyOffset = payloadStart;
                        result.BodyLength = payloadLen;
                    }
                    pos = payloadStart + payloadLen;
                    break;
                }

                case 0x80:
                {
                    if (pos + 1 > end) return result;
                    byte val = buf[pos++];
                    if (hi == 0x97 && val == 0x01) result.SrmEnable = true;
                    if (hi == 0x98 && val == 0x01) result.SrmWait = true;
                    break;
                }

                case 0xC0:
                {
                    if (pos + 4 > end) return result;
                    uint val = (uint)((buf[pos] << 24) | (buf[pos + 1] << 16) | (buf[pos + 2] << 8) | buf[pos + 3]);
                    if (hi == 0xC3)
                    {
                        result.TotalLength = val;
                    }
                    pos += 4;
                    break;
                }
            }
        }

        return result;
    }

    public static string SanitizeFileName(string rawName)
    {
        string baseName = Path.GetFileName(rawName.Replace('/', Path.DirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(baseName))
        {
            return $"Bluetooth_{DateTime.Now:yyyyMMdd_HHmmss}.bin";
        }

        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(baseName.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        if (string.IsNullOrWhiteSpace(cleaned) || cleaned is "." or "..")
        {
            return $"Bluetooth_{DateTime.Now:yyyyMMdd_HHmmss}.bin";
        }

        string stem = Path.GetFileNameWithoutExtension(cleaned);
        string[] reserved = ["CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "LPT1", "LPT2", "LPT3"];
        if (reserved.Contains(stem, StringComparer.OrdinalIgnoreCase))
        {
            cleaned = "_" + cleaned;
        }
        return cleaned;
    }

    public static string GetUniqueFilePath(string directory, string fileName)
    {
        string candidate = Path.Combine(directory, fileName);
        if (!File.Exists(candidate)) return candidate;

        string stem = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        for (int i = 1; i < 10000; i++)
        {
            string next = Path.Combine(directory, $"{stem} ({i}){ext}");
            if (!File.Exists(next)) return next;
        }
        return Path.Combine(directory, $"{stem}_{Guid.NewGuid():N}{ext}");
    }

    public void Stop()
    {
        IsListening = false;
        _cts?.Cancel();

        try { _provider?.StopAdvertising(); } catch { }
        _provider = null;

        if (_listener is not null)
        {
            _listener.ConnectionReceived -= OnConnectionReceived;
            try { _listener.Dispose(); } catch { }
            _listener = null;
        }

        _cts?.Dispose();
        _cts = null;
    }

    public void Dispose()
    {
        Stop();
        GC.SuppressFinalize(this);
    }

    private struct PutHeaders
    {
        public string? Name;
        public long TotalLength;
        public int BodyOffset;
        public int BodyLength;
        public bool SrmEnable;
        public bool SrmWait;
    }

    private sealed class ActiveTransfer
    {
        public string FileName { get; }
        public string FinalPath { get; }
        public string PartPath { get; }
        public FileStream FileStream { get; }
        public long ExpectedLength { get; }
        public long BytesReceived { get; set; }
        public bool SrmActive { get; set; }

        private readonly Stopwatch _sw = Stopwatch.StartNew();
        private long _lastEmitMs;

        public ActiveTransfer(string fileName, string finalPath, string partPath, FileStream fileStream, long expectedLength)
        {
            FileName = fileName;
            FinalPath = finalPath;
            PartPath = partPath;
            FileStream = fileStream;
            ExpectedLength = expectedLength;
        }

        public double GetAverageBytesPerSecond()
        {
            double secs = Math.Max(0.05, _sw.Elapsed.TotalSeconds);
            return BytesReceived / secs;
        }

        public void MaybeEmitProgress(string senderName, Action<TransferProgressEventArgs>? callback)
        {
            if (callback is null) return;
            long now = _sw.ElapsedMilliseconds;
            if (now - _lastEmitMs < 50) return;
            _lastEmitMs = now;

            callback(new TransferProgressEventArgs(FileName, BytesReceived, ExpectedLength, GetAverageBytesPerSecond(), senderName));
        }

        public void AbortAndCleanup()
        {
            try { FileStream.Dispose(); } catch { }
            try { if (File.Exists(PartPath)) File.Delete(PartPath); } catch { }
        }
    }
}
