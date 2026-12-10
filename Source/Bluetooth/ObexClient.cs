using System.Diagnostics;
using System.IO;
using System.Text;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Devices.Enumeration;
using Windows.Networking.Sockets;

namespace BlueDrop.Bluetooth;

public sealed record BluetoothTargetDevice(string Id, string Name, bool IsPaired, string Category);
public sealed record SendProgressEventArgs(string FileName, long BytesSent, long TotalBytes, double BytesPerSecond, string TargetName, int FileIndex, int TotalFiles);

internal sealed class ObexClient
{
    public event Action<string>? LogMessage;

    public async Task<List<BluetoothTargetDevice>> GetPairedDevicesAsync()
    {
        var list = new List<BluetoothTargetDevice>();
        string selector = BluetoothDevice.GetDeviceSelectorFromPairingState(true);
        var devices = await DeviceInformation.FindAllAsync(selector);

        foreach (var d in devices)
        {
            if (string.IsNullOrWhiteSpace(d.Name)) continue;
            list.Add(new BluetoothTargetDevice(d.Id, d.Name.Trim(), true, "Paired device"));
        }

        return list.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task SendFilesAsync(
        BluetoothTargetDevice target,
        IReadOnlyList<string> filePaths,
        Action<string>? statusCallback,
        Action<SendProgressEventArgs>? progressCallback,
        CancellationToken ct)
    {
        if (filePaths.Count == 0) return;

        LogMessage?.Invoke($"Connecting to '{target.Name}'...");
        statusCallback?.Invoke($"Connecting to {target.Name}...");

        using var btDevice = await BluetoothDevice.FromIdAsync(target.Id);
        if (btDevice is null)
        {
            throw new InvalidOperationException($"Could not access Bluetooth device '{target.Name}'.");
        }

        // Try cached SDP record first for fast connection, then fall back to live uncached lookup
        StreamSocket? socket = await TryConnectAsync(btDevice, BluetoothCacheMode.Cached, ct).ConfigureAwait(false);
        if (socket is null)
        {
            LogMessage?.Invoke($"Refreshing Bluetooth services on '{target.Name}'...");
            socket = await TryConnectAsync(btDevice, BluetoothCacheMode.Uncached, ct).ConfigureAwait(false);
        }

        if (socket is null)
        {
            throw new InvalidOperationException($"'{target.Name}' is not accepting Bluetooth files right now (OBEX Object Push unavailable).");
        }

        using (socket)
        using (var stream = new WinRtSocketStream(socket))
        {
            await SendFilesOverStreamAsync(stream, target.Name, filePaths, statusCallback, progressCallback, ct).ConfigureAwait(false);
        }
    }

    private static async Task<StreamSocket?> TryConnectAsync(BluetoothDevice btDevice, BluetoothCacheMode cacheMode, CancellationToken ct)
    {
        var rfcommResult = await btDevice.GetRfcommServicesForIdAsync(RfcommServiceId.ObexObjectPush, cacheMode);
        if (rfcommResult.Services.Count == 0) return null;

        using var service = rfcommResult.Services[0];
        var socket = new StreamSocket();
        try
        {
            await socket.ConnectAsync(
                service.ConnectionHostName,
                service.ConnectionServiceName,
                SocketProtectionLevel.BluetoothEncryptionAllowNullAuthentication).AsTask(ct);
            return socket;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            try
            {
                await socket.ConnectAsync(
                    service.ConnectionHostName,
                    service.ConnectionServiceName,
                    SocketProtectionLevel.PlainSocket).AsTask(ct);
                return socket;
            }
            catch
            {
                socket.Dispose();
                return null;
            }
        }
    }

    /// <summary>
    /// Sends files over an OBEX stream (publicly testable without physical hardware).
    /// </summary>
    public async Task SendFilesOverStreamAsync(
        Stream stream,
        string targetName,
        IReadOnlyList<string> filePaths,
        Action<string>? statusCallback,
        Action<SendProgressEventArgs>? progressCallback,
        CancellationToken ct)
    {
        // 1. OBEX CONNECT (0x80)
        byte[] connectPkt = [0x80, 0x00, 0x07, 0x10, 0x00, 0xFF, 0xFE];
        await stream.WriteAsync(connectPkt, ct).ConfigureAwait(false);

        byte[] respBuf = new byte[65536];
        var (connCode, connLen) = await ReadResponsePacketAsync(stream, respBuf, ct).ConfigureAwait(false);
        if (connCode != 0xA0)
        {
            throw new IOException($"Target rejected OBEX CONNECT (0x{connCode:X2}).");
        }

        int serverMaxPacket = connLen >= 7 ? (respBuf[5] << 8) | respBuf[6] : 1024;
        int maxPacket = Math.Clamp(serverMaxPacket, 255, 65534);
        LogMessage?.Invoke($"OBEX connected to '{targetName}' (maxPacket={maxPacket})");

        // 2. Send each file with OBEX PUT
        for (int i = 0; i < filePaths.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            string path = filePaths[i];
            var fi = new FileInfo(path);
            if (!fi.Exists) throw new FileNotFoundException("File not found.", path);

            string fileName = fi.Name;
            long totalBytes = fi.Length;
            long bytesSent = 0;
            var sw = Stopwatch.StartNew();
            long lastEmitMs = -100;

            byte[] nameBytes = Encoding.BigEndianUnicode.GetBytes(fileName + "\0");
            int nameHeaderLen = 3 + nameBytes.Length;
            int lengthHeaderLen = totalBytes <= uint.MaxValue ? 5 : 0;
            int firstOverhead = 3 + nameHeaderLen + lengthHeaderLen + 3; // +3 for Body/EndOfBody header

            if (firstOverhead >= maxPacket)
            {
                throw new InvalidOperationException("Filename too long for OBEX packet limit.");
            }

            statusCallback?.Invoke($"Waiting for {targetName} to accept {fileName}...");

            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
            byte[] packet = new byte[maxPacket];
            bool firstPacket = true;
            bool srmActive = false;

            while (true)
            {
                if (ct.IsCancellationRequested)
                {
                    try
                    {
                        byte[] abortPkt = [0xFF, 0x00, 0x03];
                        await stream.WriteAsync(abortPkt, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch { }
                    ct.ThrowIfCancellationRequested();
                }

                int overhead = firstPacket ? firstOverhead : 6;
                int maxChunk = maxPacket - overhead;
                int chunkPos = overhead;

                int read = 0;
                while (read < maxChunk)
                {
                    int n = await fs.ReadAsync(packet.AsMemory(chunkPos + read, maxChunk - read), ct).ConfigureAwait(false);
                    if (n == 0) break;
                    read += n;
                }

                bool isLast = (bytesSent + read) >= totalBytes || read == 0 && !firstPacket;
                if (totalBytes == 0 && firstPacket) isLast = true;

                byte opcode = isLast ? (byte)0x82 : (byte)0x02;
                byte bodyHeaderId = isLast ? (byte)0x49 : (byte)0x48;

                int pos = 3;
                if (firstPacket)
                {
                    packet[pos++] = 0x01; // Name
                    packet[pos++] = (byte)(nameHeaderLen >> 8);
                    packet[pos++] = (byte)(nameHeaderLen & 0xFF);
                    Buffer.BlockCopy(nameBytes, 0, packet, pos, nameBytes.Length);
                    pos += nameBytes.Length;

                    if (lengthHeaderLen == 5)
                    {
                        uint len32 = (uint)totalBytes;
                        packet[pos++] = 0xC3; // Length
                        packet[pos++] = (byte)(len32 >> 24);
                        packet[pos++] = (byte)(len32 >> 16);
                        packet[pos++] = (byte)(len32 >> 8);
                        packet[pos++] = (byte)(len32 & 0xFF);
                    }
                }

                int bodyHdrLen = 3 + read;
                packet[pos++] = bodyHeaderId;
                packet[pos++] = (byte)(bodyHdrLen >> 8);
                packet[pos++] = (byte)(bodyHdrLen & 0xFF);

                int totalPktLen = pos + read;
                packet[0] = opcode;
                packet[1] = (byte)(totalPktLen >> 8);
                packet[2] = (byte)(totalPktLen & 0xFF);

                await stream.WriteAsync(packet.AsMemory(0, totalPktLen), ct).ConfigureAwait(false);
                bytesSent += read;

                if (firstPacket)
                {
                    firstPacket = false;
                }

                if (isLast)
                {
                    var (finalCode, _) = await ReadResponsePacketAsync(stream, respBuf, ct).ConfigureAwait(false);
                    if (finalCode != 0xA0)
                    {
                        throw new IOException(GetObexErrorMessage(finalCode));
                    }

                    double avgSpeed = bytesSent / Math.Max(0.05, sw.Elapsed.TotalSeconds);
                    progressCallback?.Invoke(new SendProgressEventArgs(fileName, bytesSent, totalBytes, avgSpeed, targetName, i + 1, filePaths.Count));
                    LogMessage?.Invoke($"Sent '{fileName}' ({bytesSent} B) to '{targetName}'");
                    break;
                }
                else if (!srmActive)
                {
                    var (contCode, contLen) = await ReadResponsePacketAsync(stream, respBuf, ct).ConfigureAwait(false);
                    if (contCode != 0x90)
                    {
                        throw new IOException(GetObexErrorMessage(contCode));
                    }

                    if (contLen >= 5 && respBuf[3] == 0x97 && respBuf[4] == 0x01)
                    {
                        srmActive = true;
                    }
                }

                long nowMs = sw.ElapsedMilliseconds;
                if (nowMs - lastEmitMs >= 50)
                {
                    lastEmitMs = nowMs;
                    double speed = bytesSent / Math.Max(0.05, sw.Elapsed.TotalSeconds);
                    progressCallback?.Invoke(new SendProgressEventArgs(fileName, bytesSent, totalBytes, speed, targetName, i + 1, filePaths.Count));
                }
            }
        }

        // 3. OBEX DISCONNECT (0x81)
        try
        {
            byte[] discPkt = [0x81, 0x00, 0x03];
            await stream.WriteAsync(discPkt, ct).ConfigureAwait(false);
            await ReadResponsePacketAsync(stream, respBuf, ct).ConfigureAwait(false);
        }
        catch
        {
            // Ignore disconnect response failure after all files succeeded
        }
    }

    private static async Task<(byte Code, int Length)> ReadResponsePacketAsync(Stream stream, byte[] buf, CancellationToken ct)
    {
        await ReadExactAsync(stream, buf, 0, 3, ct).ConfigureAwait(false);
        byte code = buf[0];
        int len = (buf[1] << 8) | buf[2];
        if (len < 3) throw new IOException($"Invalid OBEX response length {len}.");
        if (len > 3)
        {
            await ReadExactAsync(stream, buf, 3, len - 3, ct).ConfigureAwait(false);
        }
        return (code, len);
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buf, int offset, int count, CancellationToken ct)
    {
        int total = 0;
        while (total < count)
        {
            int n = await stream.ReadAsync(buf.AsMemory(offset + total, count - total), ct).ConfigureAwait(false);
            if (n == 0) throw new IOException("Remote device closed the Bluetooth connection.");
            total += n;
        }
    }

    private static string GetObexErrorMessage(byte code) => code switch
    {
        0xC3 => "Transfer was declined by the receiving device.",
        0xC0 => "Bad OBEX request rejected by device.",
        0xD1 => "Receiving device does not support OBEX file transfer.",
        0xC6 => "File format not accepted by receiving device.",
        _ => $"Transfer rejected by device (OBEX 0x{code:X2})."
    };
}
