namespace AutoQACNative.Core.Tests.Patching;

/// <summary>
/// Seekable read-only stream that triggers a <see cref="CancellationTokenSource"/> once a byte-read
/// threshold is crossed, allowing deterministic verification of cooperative cancellation intervals.
/// </summary>
internal sealed class ThresholdCancellingStream : Stream
{
    private readonly byte[]? _backingData;
    private readonly long _length;
    private readonly long _cancelAfterBytes;
    private readonly CancellationTokenSource _cts;
    private readonly Action<long> _onPosition;
    private long _position;
    private bool _cancelled;

    public ThresholdCancellingStream(
        byte[] backingData,
        long cancelAfterBytes,
        CancellationTokenSource cts,
        Action<long> onPosition)
    {
        _backingData = backingData;
        _length = backingData.Length;
        _cancelAfterBytes = cancelAfterBytes;
        _cts = cts;
        _onPosition = onPosition;
    }

    public ThresholdCancellingStream(
        long virtualZeroFilledLength,
        long cancelAfterBytes,
        CancellationTokenSource cts,
        Action<long> onPosition)
    {
        _length = virtualZeroFilledLength;
        _cancelAfterBytes = cancelAfterBytes;
        _cts = cts;
        _onPosition = onPosition;
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => _length;
    public override long Position
    {
        get => _position;
        set => _position = value;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var remaining = _length - _position;
        if (remaining <= 0)
        {
            return 0;
        }

        var toRead = (int)Math.Min(count, remaining);
        if (_backingData is not null)
        {
            Buffer.BlockCopy(_backingData, checked((int)_position), buffer, offset, toRead);
        }
        else
        {
            Array.Clear(buffer, offset, toRead);
        }

        _position += toRead;
        _onPosition(_position);

        if (!_cancelled && _position >= _cancelAfterBytes)
        {
            _cancelled = true;
            _cts.Cancel();
        }

        return toRead;
    }

    public override void Flush() { }

    public override long Seek(long offset, SeekOrigin origin)
    {
        _position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => _length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };
        return _position;
    }

    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
