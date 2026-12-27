using System.Numerics;

namespace pondex.Audio;

internal static class FiniteSamples
{
    // Preserve headroom. Only NaN and infinities are invalid, even after summing.
    internal static void Sanitize(Span<float> samples)
    {
        if (Vector.IsHardwareAccelerated)
        {
            var limit = new Vector<float>(float.MaxValue);
            while (samples.Length >= Vector<float>.Count)
            {
                var block = new Vector<float>(samples);
                var finite = Vector.LessThanOrEqual(Vector.Abs(block), limit);
                if (!Vector.EqualsAll(finite, new Vector<int>(-1)))
                {
                    Vector.ConditionalSelect(finite, block, Vector<float>.Zero).CopyTo(samples);
                }
                samples = samples[Vector<float>.Count..];
            }
        }

        foreach (ref var sample in samples)
        {
            if (!float.IsFinite(sample)) { sample = 0; }
        }
    }
}
