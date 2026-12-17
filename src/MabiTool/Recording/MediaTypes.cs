using Vortice.MediaFoundation;

namespace MabiTool.Recording;

internal readonly record struct VideoFormat(int Width, int Height, int Fps, int BitrateMbps);

internal static class MediaTypes
{
    public const int SampleRate = 48000;
    public const int AudioBlockAlign = 4; // 16bit 스테레오

    public static readonly Guid RateControlMode = new("1c0608e9-370c-4710-8a58-cb6181c42423");
    public static readonly Guid MeanBitRate = new("f7222374-2144-4815-b550-a37f8e12ee52");
    public static readonly Guid GopSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");
    public static readonly Guid BPictureCount = new("8d390aac-dc5c-4200-b57f-814d04babab2");

    public static IMFMediaType Encoded(VideoFormat format)
    {
        var type = Video(format, VideoFormatGuids.H264);
        type.Set(MediaTypeAttributeKeys.AvgBitrate, (uint)format.BitrateMbps * 1_000_000u);
        type.Set(MediaTypeAttributeKeys.Mpeg2Profile, 100u /* High */);
        return type;
    }

    public static IMFMediaType Nv12(VideoFormat format) => Video(format, VideoFormatGuids.NV12);

    private static IMFMediaType Video(VideoFormat format, Guid subtype)
    {
        var type = MediaFactory.MFCreateMediaType();
        type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        type.Set(MediaTypeAttributeKeys.Subtype, subtype);
        type.Set(MediaTypeAttributeKeys.FrameSize, Pack(format.Width, format.Height));
        type.Set(MediaTypeAttributeKeys.FrameRate, Pack(format.Fps, 1));
        type.Set(MediaTypeAttributeKeys.PixelAspectRatio, Pack(1, 1));
        type.Set(MediaTypeAttributeKeys.InterlaceMode, 2u); // progressive
        type.Set(MediaTypeAttributeKeys.VideoPrimaries, 2u); // BT.709
        type.Set(MediaTypeAttributeKeys.TransferFunction, 5u); // BT.709
        type.Set(MediaTypeAttributeKeys.YuvMatrix, 1u); // BT.709
        type.Set(MediaTypeAttributeKeys.VideoNominalRange, 2u); // 16-235
        return type;
    }

    public static IMFMediaType Pcm()
    {
        var type = Audio(AudioFormatGuids.Pcm);
        type.Set(MediaTypeAttributeKeys.AudioBlockAlignment, (uint)AudioBlockAlign);
        type.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, (uint)(SampleRate * AudioBlockAlign));
        return type;
    }

    public static IMFMediaType Aac()
    {
        var type = Audio(AudioFormatGuids.Aac);
        type.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, 24000u); // 192kbps
        return type;
    }

    private static IMFMediaType Audio(Guid subtype)
    {
        var type = MediaFactory.MFCreateMediaType();
        type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
        type.Set(MediaTypeAttributeKeys.Subtype, subtype);
        type.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, (uint)SampleRate);
        type.Set(MediaTypeAttributeKeys.AudioNumChannels, 2u);
        type.Set(MediaTypeAttributeKeys.AudioBitsPerSample, 16u);
        return type;
    }

    private static ulong Pack(int high, int low) => ((ulong)(uint)high << 32) | (uint)low;
}
