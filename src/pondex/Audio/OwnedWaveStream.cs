using NAudio.Wave;

namespace pondex.Audio;

internal sealed class OwnedWaveStream : WaveStream
{
    private readonly WaveStream _inner;
    private readonly IDisposable _owner;
    private readonly long? _readLimit;
    private bool _disposed;

    public OwnedWaveStream(WaveStream inner, IDisposable owner, long? readLimit = null)
    {
        _inner = inner;
        _owner = owner;
        _readLimit = readLimit;
    }

    public override WaveFormat WaveFormat => _inner.WaveFormat;

    public override long Length => _readLimit ?? _inner.Length;

    public override long Position
    {
        get => _inner.Position;
        set => _inner.Position = _readLimit is { } end ? Math.Clamp(value, 0, end) : value;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (_readLimit is { } end)
        {
            var remaining = Math.Max(0, end - _inner.Position);
            count = (int)Math.Min(count, remaining);
            count -= count % WaveFormat.BlockAlign;
            if (count == 0) { return 0; }
        }
        return _inner.Read(buffer, offset, count);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            try
            {
                _inner.Dispose();
            }
            finally
            {
                _owner.Dispose();
            }
        }

        base.Dispose(disposing);
    }
}
