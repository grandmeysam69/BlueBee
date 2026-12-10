using System.IO;
using Windows.Networking.Sockets;

namespace BlueDrop.Bluetooth;

/// <summary>
/// Wraps a WinRT StreamSocket as a low-latency duplex Stream with zero read buffering.
/// </summary>
internal sealed class WinRtSocketStream : Stream
{
    private readonly StreamSocket _socket;
    private readonly Stream _input;
    private readonly Stream _output;
    private bool _disposed;

    public WinRtSocketStream(StreamSocket socket)
    {
        _socket = socket;
        _input = socket.InputStream.AsStreamForRead(0);
        _output = socket.OutputStream.AsStreamForWrite(0);
    }

    public override bool CanRead => !_disposed;
    public override bool CanSeek => false;
    public override bool CanWrite => !_disposed;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) => _input.Read(buffer, offset, count);

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        _input.ReadAsync(buffer, offset, count, cancellationToken);

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        _input.ReadAsync(buffer, cancellationToken);

    public override void Write(byte[] buffer, int offset, int count)
    {
        _output.Write(buffer, offset, count);
        _output.Flush();
    }

    public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        await _output.WriteAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
        await _output.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await _output.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        await _output.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public override void Flush() => _output.Flush();
    public override Task FlushAsync(CancellationToken cancellationToken) => _output.FlushAsync(cancellationToken);
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (!_disposed)
        {
            _disposed = true;
            if (disposing)
            {
                try { _input.Dispose(); } catch { }
                try { _output.Dispose(); } catch { }
                try { _socket.Dispose(); } catch { }
            }
        }
        base.Dispose(disposing);
    }
}
