using NAudio.Wave;

namespace pondex.Audio;

internal sealed class OutputActivitySampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly Action<int> _samplesRead;
    private readonly Func<bool> _canPublish;
    internal volatile bool Muted;
    private long _readPosition;
    private int _pendingSamples;

    internal long CompletionPosition => Interlocked.Read(ref _readPosition) + Volatile.Read(ref _pendingSamples);

    public OutputActivitySampleProvider(ISampleProvider source, Action<int> samplesRead, Func<bool> canPublish)
    {
        _source = source;
        _samplesRead = samplesRead;
        _canPublish = canPublish;
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    public int Read(float[] buffer, int offset, int count)
    {
        Volatile.Write(ref _pendingSamples, count);
        try
        {
            var read = _canPublish() ? _source.Read(buffer, offset, count) : 0;
            // The mixer may have been reading when the request arrived. Buffers already
            // returned to the driver are outside this gate; this and later reads are not.
            if (!_canPublish() || Muted)
            {
                Array.Clear(buffer, offset, count);
                read = count;
            }
            else if (read > 0)
            {
                FiniteSamples.Sanitize(buffer.AsSpan(offset, read));
            }
            if (read > 0)
            {
                Interlocked.Add(ref _readPosition, read);
                _samplesRead(read);
            }

            return read;
        }
        finally
        {
            Volatile.Write(ref _pendingSamples, 0);
        }
    }
}
