using System.IO;
using Vortice.MediaFoundation;

namespace MabiTool.Recording;

/// <summary>조각 하나가 담기는 메모리. Media Foundation이 다 쓰면 스트림을 닫지만, 내용을 파일로 옮기고 다음 조각에 다시 써야 하므로 닫히지 않는다.</summary>
internal sealed class ChunkBuffer(int capacity) : MemoryStream(capacity)
{
    protected override void Dispose(bool disposing) { }
}

/// <summary>
/// 하드웨어 인코더로 영상만 담은 MP4 조각 하나를 만든다.
/// 메모리에서 완성한 뒤 파일로 한 번에 쓰므로 디스크가 느려져도 인코딩이 기다리지 않는다.
/// </summary>
internal sealed class ChunkWriter : IDisposable
{
    private readonly MFByteStream _bytes;
    private readonly IMFSinkWriter _writer;
    private readonly int _stream;

    /// <summary>완성된 조각이 담기는 곳. 다 쓰면 다음 조각에 다시 쓸 수 있다.</summary>
    public ChunkBuffer Buffer { get; }
    /// <summary>세션 시작을 0으로 하는 첫 프레임 시각(100ns). 아직 없으면 -1.</summary>
    public long Start { get; private set; } = -1;
    public long End { get; private set; }

    public ChunkWriter(ChunkBuffer buffer, VideoFormat format, IMFDXGIDeviceManager manager)
    {
        Buffer = buffer;
        buffer.SetLength(0);
        _bytes = new MFByteStream(buffer, true);
        using var attributes = MediaFactory.MFCreateAttributes(4);
        attributes.Set(TranscodeAttributeKeys.TranscodeContainertype, TranscodeContainerTypeGuids.Mpeg4);
        attributes.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, 1u);
        attributes.Set(SinkWriterAttributeKeys.DisableThrottling, 1u);
        attributes.Set(SinkWriterAttributeKeys.D3DManager, manager);
        _writer = MediaFactory.MFCreateSinkWriterFromURL(null!, _bytes, attributes);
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
            Dispose();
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

    /// <summary>조각을 완성해 <see cref="Buffer"/>에 담는다. 프레임이 하나도 없으면 false.</summary>
    public bool Complete()
    {
        if (Start >= 0) _writer.Finalize();
        Dispose();
        return Start >= 0;
    }

    public void Dispose()
    {
        _writer.Dispose();
        _bytes.Dispose();
    }
}
