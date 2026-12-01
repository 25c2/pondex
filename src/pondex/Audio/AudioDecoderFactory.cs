using System.Buffers.Binary;
using NAudio.Vorbis;
using NAudio.Wave;
using NLayer.NAudioSupport;
using pondex.Project;
using pondex.Utility;

namespace pondex.Audio;

internal static class AudioDecoderFactory
{
    public static WaveStream Open(string path, OperationTiming? timing = null, bool alreadyResolved = false)
    {
        string safePath;
        using (timing?.Measure("decoder_path"))
        {
            safePath = alreadyResolved ? path : ProjectPath.GetSafeFullPath(path, "音源パス");
        }

        using var open = timing?.Measure("decoder_open_init");
        var stream = ProjectPath.OpenVerifiedRead(safePath);
        try
        {
            var extension = Path.GetExtension(safePath).ToLowerInvariant();
            var aiffOffset = extension is ".aif" or ".aiff" ? GetAiffOffset(stream) : 0;
            var decoder = extension switch
            {
                ".wav" => new WaveFileReader(stream),
                ".mp3" => new ManagedMpegStream(stream, closeOnDispose: false),
                ".ogg" => OpenOgg(stream),
                ".opus" => new OpusWaveReader(stream),
                ".aif" or ".aiff" => new AiffFileReader(stream),
                ".flac" or ".m4a" or ".aac" or ".wma" => new StreamMediaFoundationReader(stream),
                _ => throw new NotSupportedException($"未対応の音声形式です: {Path.GetExtension(safePath)}")
            };
            try
            {
                // Limit reads to the decoder's declared frames, even if the
                // container contains additional data after that boundary.
                var limit = decoder is VorbisWaveReader or AiffFileReader ? Math.Max(0, decoder.Length - aiffOffset) : (long?)null;
                return new OwnedWaveStream(decoder, stream, limit);
            }
            catch
            {
                decoder.Dispose();
                throw;
            }
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static uint GetAiffOffset(Stream stream)
    {
        Span<byte> header = stackalloc byte[12];
        stream.ReadExactly(header);
        if (!header[..4].SequenceEqual("FORM"u8)) { throw new InvalidDataException("AIFFのFORMヘッダーがありません。"); }
        var end = Math.Min(stream.Length, 8L + BinaryPrimitives.ReadUInt32BigEndian(header[4..8]));
        while (stream.Position + 8 <= end)
        {
            stream.ReadExactly(header[..8]);
            var size = BinaryPrimitives.ReadUInt32BigEndian(header[4..8]);
            var chunkStart = stream.Position;
            if (size > end - chunkStart) { throw new InvalidDataException("AIFFのチャンクがファイル範囲外です。"); }
            if (header[..4].SequenceEqual("SSND"u8))
            {
                if (size < 8) { throw new InvalidDataException("AIFFのSSNDヘッダーが不足しています。"); }
                stream.ReadExactly(header[..8]);
                var offset = BinaryPrimitives.ReadUInt32BigEndian(header[..4]);
                if (offset > size - 8) { throw new InvalidDataException("AIFFの音声開始位置がチャンク範囲外です。"); }
                stream.Position = 0;
                return offset;
            }
            stream.Position = chunkStart + size + (size & 1);
        }
        throw new InvalidDataException("AIFFの音声データが見つかりません。");
    }

    private static WaveStream OpenOgg(Stream stream)
    {
        var header = OggIdentification.ReadPacket(stream);
        stream.Position = 0;
        if (header.AsSpan().StartsWith("OpusHead"u8)) { return new OpusWaveReader(stream, header); }
        if (header.AsSpan().StartsWith("\x01vorbis"u8)) { return new VorbisWaveReader(stream, closeOnDispose: false); }
        throw new NotSupportedException("Oggコンテナ内の音声形式を判別できません。VorbisまたはOpusを指定してください。");
    }
}
