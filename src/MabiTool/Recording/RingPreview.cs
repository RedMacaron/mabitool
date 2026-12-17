using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Vortice.MediaFoundation;

namespace MabiTool.Recording;

/// <summary>대시보드에 보일 작은 화면과 소리 크기를 순환 녹화에서 읽는다. 무거우므로 작업 스레드에서 부른다.</summary>
internal sealed class RingPreview
{
    public const int BarSeconds = 2, BarCount = 60;

    private readonly Dictionary<long, double> _levels = [];
    private RingStore? _ring;

    /// <summary>최근 2분의 소리 크기(0~1)를 오래된 것부터. 녹화가 없는 곳은 0.</summary>
    public double[] Levels(RingStore ring)
    {
        if (ring != _ring) _levels.Clear(); // 저장 위치를 바꿨을 때
        _ring = ring;
        var chunks = ring.VideoChunks();
        if (chunks.Length == 0) return [];
        // 절대 시각의 눈금에 맞춰 재서, 새 녹화가 붙어도 이미 그린 막대의 높이가 바뀌지 않게 한다.
        var last = chunks[^1].EndTime.ToUnixTimeSeconds() / BarSeconds - 1;
        foreach (var old in _levels.Keys.Where(k => k <= last - BarCount).ToArray()) _levels.Remove(old);

        var result = new double[BarCount];
        for (var i = 0; i < BarCount; i++)
        {
            var tick = last - BarCount + 1 + i;
            if (!_levels.TryGetValue(tick, out var level))
            {
                var time = DateTimeOffset.FromUnixTimeSeconds(tick * BarSeconds);
                level = chunks.LastOrDefault(c => c.StartTime <= time && time < c.EndTime) is { } chunk
                    ? Level(ring, chunk.Session, (time - DateTimeOffset.FromUnixTimeMilliseconds(chunk.Session)).Ticks) : 0;
                _levels[tick] = level;
            }
            result[i] = level;
        }
        return result;
    }

    /// <summary>100ms 동안의 크기. 사람이 느끼는 크기에 가깝게 데시벨로 바꾼다.</summary>
    private static double Level(RingStore ring, long session, long time)
    {
        var bytes = new byte[MediaTypes.SampleRate / 10 * MediaTypes.AudioBlockAlign];
        using (var reader = new RingAudioReader(ring, session, time)) reader.Read(bytes);
        var sum = 0.0;
        var samples = MemoryMarshal.Cast<byte, short>(bytes);
        foreach (var sample in samples) sum += (double)sample * sample;
        var decibels = 20 * Math.Log10(Math.Sqrt(sum / samples.Length) / short.MaxValue + 1e-6);
        return Math.Clamp((decibels + 54) / 48, 0, 1);
    }

    /// <summary>가장 최근에 완성된 조각의 첫 화면.</summary>
    public static BitmapSource? Thumbnail(RingChunk chunk, int width)
    {
        using var attributes = MediaFactory.MFCreateAttributes(1);
        attributes.Set(SourceReaderAttributeKeys.EnableVideoProcessing, 1u);
        using var reader = MediaFactory.MFCreateSourceReaderFromURL(chunk.Path, attributes);
        using (var rgb = MediaFactory.MFCreateMediaType())
        {
            rgb.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
            rgb.Set(MediaTypeAttributeKeys.Subtype, new Guid("00000016-0000-0010-8000-00AA00389B71")); // RGB32
            reader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, rgb);
        }
        int sourceWidth, height, shownWidth, shownHeight;
        using (var native = reader.GetNativeMediaType(SourceReaderIndex.FirstVideoStream, 0))
            (shownWidth, shownHeight) = Size(native);
        using (var current = reader.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream))
            (sourceWidth, height) = Size(current);
        var stride = ((sourceWidth + 15) & ~15) * 4; // 디코더는 16픽셀 단위로 정렬한다.

        for (var i = 0; i < 30; i++)
        {
            using var sample = reader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out var flags, out _);
            if ((flags & SourceReaderFlag.EndOfStream) != 0) return null;
            if (sample is null) continue;
            using var buffer = sample.ConvertToContiguousBuffer();
            buffer.Lock(out var pixels, out _, out var length);
            try
            {
                var rows = Math.Min(Math.Min(height, shownHeight), (int)length / stride);
                var frame = BitmapSource.Create(Math.Min(sourceWidth, shownWidth), rows, 96, 96, PixelFormats.Bgr32, null, pixels, stride * rows, stride);
                var scale = (double)width / frame.PixelWidth;
                var small = new WriteableBitmap(new TransformedBitmap(frame, new ScaleTransform(scale, scale)));
                small.Freeze();
                return small;
            }
            finally { buffer.Unlock(); }
        }
        return null;
    }

    private static (int Width, int Height) Size(IMFMediaType type)
    {
        var size = type.GetUInt64(MediaTypeAttributeKeys.FrameSize);
        return ((int)(size >> 32), (int)(uint)size);
    }
}
