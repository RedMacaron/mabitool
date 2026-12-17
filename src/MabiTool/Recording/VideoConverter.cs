using Vortice;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.MediaFoundation;

namespace MabiTool.Recording;

/// <summary>캡처한 BGRA 텍스처를 GPU에서 NV12로 변환하고 인코더에 넘길 샘플을 만든다.</summary>
internal sealed class VideoConverter : IDisposable
{
    // 인코더가 막힌 동안 쌓아 둘 수 있는 양(60fps에서 약 0.9초). 실제로 쌓일 때만 메모리를 차지한다.
    private const int MaxPendingSamples = 56;
    private static readonly Guid SampleAllocatorBindFlags = new("eacf97ad-065c-4408-bee3-fdcbfd128be2"); // MF_SA_D3D11_BINDFLAGS

    private readonly ID3D11VideoDevice _videoDevice;
    private readonly ID3D11VideoContext _videoContext;
    private readonly ID3D11VideoProcessorEnumerator _enumerator;
    private readonly ID3D11VideoProcessor _processor;
    private readonly IMFVideoSampleAllocatorEx _allocator;
    private readonly Dictionary<IntPtr, ID3D11VideoProcessorInputView> _inputs = [];
    private readonly Dictionary<(IntPtr, uint), ID3D11VideoProcessorOutputView> _outputs = [];

    public VideoConverter(ID3D11Device device, ID3D11DeviceContext context, IMFDXGIDeviceManager manager,
        int inputWidth, int inputHeight, VideoFormat format)
    {
        _videoDevice = device.QueryInterface<ID3D11VideoDevice>();
        _videoContext = context.QueryInterface<ID3D11VideoContext>();
        _enumerator = _videoDevice.CreateVideoProcessorEnumerator(new VideoProcessorContentDescription
        {
            InputFrameFormat = VideoFrameFormat.Progressive,
            InputWidth = (uint)inputWidth,
            InputHeight = (uint)inputHeight,
            InputFrameRate = new Rational((uint)format.Fps, 1),
            OutputWidth = (uint)format.Width,
            OutputHeight = (uint)format.Height,
            OutputFrameRate = new Rational((uint)format.Fps, 1),
            Usage = VideoUsage.PlaybackNormal,
        });
        _processor = _videoDevice.CreateVideoProcessor(_enumerator, 0);

        _videoContext.VideoProcessorSetStreamFrameFormat(_processor, 0, VideoFrameFormat.Progressive);
        // 드라이버의 화질 보정(잡음 제거, 색 강조 등)이 녹화에 섞이지 않게 한다.
        _videoContext.VideoProcessorSetStreamAutoProcessingMode(_processor, 0, false);
        _videoContext.VideoProcessorSetStreamColorSpace(_processor, 0, new VideoProcessorColorSpace { RGB_Range = 0 });
        _videoContext.VideoProcessorSetOutputColorSpace(_processor,
            new VideoProcessorColorSpace { YCbCr_Matrix = 1 /* BT.709 */, Nominal_Range = 1 /* 16-235 */ });

        _allocator = new IMFVideoSampleAllocatorEx(
            MediaFactory.MFCreateVideoSampleAllocatorEx(typeof(IMFVideoSampleAllocatorEx).GUID));
        _allocator.SetDirectXManager(manager);
        using var attributes = MediaFactory.MFCreateAttributes(1);
        attributes.Set(SampleAllocatorBindFlags, (uint)(BindFlags.RenderTarget | BindFlags.VideoEncoder));
        using var type = MediaTypes.Nv12(format);
        _allocator.InitializeSampleAllocatorEx(4, MaxPendingSamples, attributes, type);
    }

    /// <returns>인코더가 밀려 빈 샘플이 없으면 null.</returns>
    public IMFSample? Convert(ID3D11Texture2D source, RawRect sourceArea)
    {
        IMFSample sample;
        try { sample = _allocator.AllocateSample(); }
        catch (SharpGen.Runtime.SharpGenException e) when ((uint)e.HResult == 0xC00D4A3E) { return null; } // MF_E_SAMPLEALLOCATOR_EMPTY

        try
        {
            using var buffer = sample.GetBufferByIndex(0);
            using var dxgi = buffer.QueryInterface<IMFDXGIBuffer>();
            using var target = new ID3D11Texture2D(dxgi.GetResource(typeof(ID3D11Texture2D).GUID));

            _videoContext.VideoProcessorSetStreamSourceRect(_processor, 0, true, sourceArea);
            _videoContext.VideoProcessorBlt(_processor, OutputView(target, dxgi.SubresourceIndex), 0, 1,
                [new VideoProcessorStream { Enable = true, InputSurface = InputView(source) }]).CheckError();
            buffer.CurrentLength = buffer.MaxLength;
            return sample;
        }
        catch
        {
            sample.Dispose();
            throw;
        }
    }

    // 텍스처는 풀에서 돌려쓰므로 뷰를 한 번만 만든다. 뷰가 텍스처를 참조하므로 포인터가 재사용될 일은 없다.
    private ID3D11VideoProcessorInputView InputView(ID3D11Texture2D texture)
    {
        if (!_inputs.TryGetValue(texture.NativePointer, out var view))
            _inputs[texture.NativePointer] = view = _videoDevice.CreateVideoProcessorInputView(texture, _enumerator,
                new VideoProcessorInputViewDescription { ViewDimension = VideoProcessorInputViewDimension.Texture2D });
        return view;
    }

    private ID3D11VideoProcessorOutputView OutputView(ID3D11Texture2D texture, uint slice)
    {
        if (_outputs.TryGetValue((texture.NativePointer, slice), out var view)) return view;
        var description = texture.Description.ArraySize > 1
            ? new VideoProcessorOutputViewDescription
            {
                ViewDimension = VideoProcessorOutputViewDimension.Texture2DArray,
                Texture2DArray = new Texture2DArrayVideoProcessorOutputView { FirstArraySlice = slice, ArraySize = 1 },
            }
            : new VideoProcessorOutputViewDescription { ViewDimension = VideoProcessorOutputViewDimension.Texture2D };
        view = _videoDevice.CreateVideoProcessorOutputView(texture, _enumerator, description);
        return _outputs[(texture.NativePointer, slice)] = view;
    }

    public void Dispose()
    {
        foreach (var view in _inputs.Values) view.Dispose();
        foreach (var view in _outputs.Values) view.Dispose();
        _allocator.UninitializeSampleAllocator();
        _allocator.Dispose();
        _processor.Dispose();
        _enumerator.Dispose();
        _videoContext.Dispose();
        _videoDevice.Dispose();
    }
}
