using System.IO;
using Vortice.MediaFoundation;

namespace MabiTool.Recording;

/// <summary>하드웨어 인코더로 영상만 담은 MP4 조각 하나를 쓴다.</summary>
internal sealed class ChunkWriter : IDisposable
{
    private readonly IMFSinkWriter _writer;
    private readonly int _stream;

    public string TemporaryPath { get; }
    /// <summary>세션 시작을 0으로 하는 첫 프레임 시각(100ns). 아직 없으면 -1.</summary>
    public long Start { get; private set; } = -1;
    public long End { get; private set; }

    public ChunkWriter(string directory, VideoFormat format, IMFDXGIDeviceManager manager)
    {
        TemporaryPath = Path.Combine(directory, $"{Guid.NewGuid():N}.part.mp4");
        using var attributes = MediaFactory.MFCreateAttributes(3);
        attributes.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, 1u);
        attributes.Set(SinkWriterAttributeKeys.DisableThrottling, 1u);
        attributes.Set(SinkWriterAttributeKeys.D3DManager, manager);
        _writer = MediaFactory.MFCreateSinkWriterFromURL(TemporaryPath, null!, attributes);
        try
        {
            using var output = MediaTypes.Encoded(format);
            _stream = _writer.AddStream(output);

            using var encoding = MediaFactory.MFCreateAttributes(4);
            encoding.Set(MediaTypes.RateControlMode, 0u); // CBR
            encoding.Set(MediaTypes.MeanBitRate, (uint)format.BitrateMbps * 1_000_000u);
            encoding.Set(MediaTypes.GopSize, (uint)format.Fps); // 1초마다 키프레임: 1초 단위로 자를 수 있다.
            encoding.Set(MediaTypes.BPictureCount, 0u);
            using var input = MediaTypes.Nv12(format);
            _writer.SetInputMediaType(_stream, input, encoding);
            _writer.BeginWriting();
        }
        catch
        {
            Discard();
            throw;
        }
    }

    public void Write(IMFSample sample, long time, long duration)
    {
        if (Start < 0) Start = time;
        sample.SampleTime = time - Start;
        sample.SampleDuration = duration;
        _writer.WriteSample(_stream, sample);
        End = time + duration;
    }

    /// <summary>파일을 완성한다. 프레임이 하나도 없으면 파일을 지우고 false.</summary>
    public bool Complete()
    {
        if (Start < 0)
        {
            Discard();
            return false;
        }
        _writer.Finalize();
        Dispose();
        return true;
    }

    public void Discard()
    {
        Dispose();
        File.Delete(TemporaryPath);
    }

    public void Dispose() => _writer.Dispose();
}
