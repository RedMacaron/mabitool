using System.Runtime.InteropServices;
using MabiTool.Core;
using Microsoft.Win32.SafeHandles;
using Vortice;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.MediaFoundation;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;

namespace MabiTool.Recording;

internal enum SessionEnd { None, Stopped, WindowClosed, Resized, Faulted }

/// <summary>
/// 창 하나를 같은 해상도로 녹화하는 동안의 세션.
/// 정해진 fps마다 그때까지 온 가장 새 화면을 인코딩하므로 게임 fps와 관계없이 결과는 고정 프레임이다.
/// </summary>
internal sealed partial class RecordingSession : IDisposable
{
    private static readonly long ChunkLength = TimeSpan.FromSeconds(10).Ticks;
    private static readonly long PrepareAhead = TimeSpan.FromSeconds(3).Ticks;
    private static readonly long GeometryInterval = TimeSpan.FromMilliseconds(250).Ticks;
    private static readonly long ResizeDelay = TimeSpan.FromSeconds(1).Ticks;
    /// <summary>이만큼까지 밀린 것은 쌓아 둔 화면으로 따라잡고, 넘으면 건너뛴다.</summary>
    private static readonly long CatchUpLimit = TimeSpan.FromMilliseconds(500).Ticks;
    private static readonly long StallNotice = TimeSpan.FromMilliseconds(50).Ticks;
    private const int QueuedFrames = 10;

    private readonly GameWindow _window;
    private readonly RingStore _ring;
    private readonly RawRect _initialArea;
    private readonly VideoFormat _format;
    private readonly ManualResetEvent _stop = new(false);
    private readonly Thread _thread;
    private readonly Lock _flushGate = new();
    private readonly List<Task> _finishing = [];
    private TaskCompletionSource? _flush;
    private bool _ended;

    public SessionEnd End { get; private set; }
    public Exception? Error { get; private set; }
    public string? AudioError => _audio?.Error;
    public long DroppedFrames { get; private set; }
    public long EncodedFrames { get; private set; }
    public string Resolution => $"{_format.Width}×{_format.Height}";
    public int Fps => _format.Fps;
    public string Description => $"{_format.Width}×{_format.Height} {_format.Fps}fps";

    private ProcessAudioCapture? _audio;

    private RecordingSession(GameWindow window, RingStore ring, RawRect area, VideoFormat format)
    {
        (_window, _ring, _initialArea, _format) = (window, ring, area, format);
        _thread = new Thread(Run) { IsBackground = true, Name = "Video capture", Priority = ThreadPriority.AboveNormal };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    /// <returns>창이 최소화되어 크기를 알 수 없으면 null.</returns>
    public static RecordingSession? TryStart(GameWindow window, RingStore ring, int fps, int bitrateMbps)
    {
        if (CaptureInterop.GetClientArea(window.Handle) is not { } area) return null;
        return new RecordingSession(window, ring, area,
            new VideoFormat(area.Right - area.Left, area.Bottom - area.Top, fps, bitrateMbps));
    }

    /// <summary>지금까지 찍힌 부분을 완성된 조각으로 만든다. 녹화는 끊기지 않는다.</summary>
    public Task FlushAsync()
    {
        lock (_flushGate)
        {
            if (_ended) return Task.CompletedTask;
            _flush ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return _flush.Task;
        }
    }

    private void Run()
    {
        try
        {
            End = Record();
        }
        catch (Exception e)
        {
            Error = e;
            End = SessionEnd.Faulted;
            Log.Error("녹화", e);
        }
        finally
        {
            Task.WaitAll([.. _finishing]);
            lock (_flushGate)
            {
                _ended = true;
                _flush?.TrySetResult();
            }
        }
    }

    private SessionEnd Record()
    {
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory6>();
        using var adapter = factory.EnumAdapterByGpuPreference<IDXGIAdapter1>(0, GpuPreference.HighPerformance);
        D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
            [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0], out ID3D11Device? device, out ID3D11DeviceContext? context).CheckError();
        using var ownedDevice = device!;
        using var ownedContext = context!;
        using (var multithread = device!.QueryInterface<ID3D11Multithread>()) multithread.SetMultithreadProtected(true);
        using var manager = MediaFactory.MFCreateDXGIDeviceManager();
        manager.ResetDevice(device).CheckError();

        using var winrtDevice = CaptureInterop.CreateWinRtDevice(device);
        var item = CaptureInterop.CreateItem(_window.Handle);
        var poolSize = item.Size;
        var closed = false;
        item.Closed += (_, _) => Volatile.Write(ref closed, true);

        using var converter = new VideoConverter(device, context!, manager, poolSize.Width, poolSize.Height, _format);
        using var arrived = new FrameQueue<Direct3D11CaptureFrame>(_format.Fps, QueuedFrames);
        // 쌓아 두는 것 말고도 지금 쓰는 것과 막 그려지는 것의 자리가 있어야 한다.
        using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, QueuedFrames + 2, poolSize);
        using var capture = pool.CreateCaptureSession(item);
        CaptureInterop.TryHideBorder(capture);
        pool.FrameArrived += (sender, _) =>
        {
            if (sender.TryGetNextFrame() is { } frame) arrived.Add(frame, ProcessAudioCapture.Now);
        };

        var writer = new ChunkWriter(_ring.Directory, _format, manager);
        Task<ChunkWriter>? preparing = null;
        Direct3D11CaptureFrame? current = null;
        ID3D11Texture2D? texture = null;
        try
        {
            capture.StartCapture();
            while ((current = arrived.TakeUntil(long.MaxValue)) is null)
            {
                if (_stop.WaitOne(5)) return SessionEnd.Stopped;
                if (closed || !CaptureInterop.WindowExists(_window.Handle)) return SessionEnd.WindowClosed;
                lock (_flushGate) // 아직 찍힌 것이 없으니 기다리게 하지 않는다.
                {
                    _flush?.TrySetResult();
                    _flush = null;
                }
            }
            texture = CaptureInterop.GetTexture(current.Surface);

            var origin = ProcessAudioCapture.Now;
            arrived.Origin = origin;
            var session = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            _audio = new ProcessAudioCapture(_window.ProcessId, _ring, session, origin);
            Log.Write($"녹화 시작: {Description}, GPU {adapter.Description1.Description}");

            using var timer = new PrecisionTimer();
            WaitHandle[] handles = [_stop, timer];
            var area = _initialArea;
            long nextGeometryCheck = 0, resizedSince = -1;
            long converting = 0, writing = 0;
            var stalled = false;

            for (long tick = 0; ; tick++)
            {
                var time = tick * TimeSpan.TicksPerSecond / _format.Fps;
                var late = ProcessAudioCapture.Now - origin - time;
                if (late < 0)
                {
                    stalled = false;
                    timer.Set(-late);
                    if (WaitHandle.WaitAny(handles) == 0) return Finish(SessionEnd.Stopped);
                }
                else
                {
                    if (_stop.WaitOne(0)) return Finish(SessionEnd.Stopped);
                    if (late > StallNotice && !stalled)
                    {
                        stalled = true;
                        var text = $"녹화가 {late / 1e4:F0}ms 밀려 따라잡음 (조각 {(time - writer.Start) / 1e7:F2}초째, 변환 {converting / 1e4:F0}ms, 쓰기 {writing / 1e4:F0}ms)";
                        _ = Task.Run(() => Log.Write(text));
                    }
                    if (late > CatchUpLimit) // 너무 오래 멈춘 경우: 밀린 만큼 건너뛰어 실제 시각에 맞춘다.
                    {
                        var behind = late * _format.Fps / TimeSpan.TicksPerSecond;
                        arrived.TakeLost();
                        DroppedFrames += behind;
                        tick += behind;
                        time = tick * TimeSpan.TicksPerSecond / _format.Fps;
                    }
                }

                DroppedFrames += arrived.TakeLost();
                if (arrived.TakeUntil(origin + time) is { } newer)
                {
                    texture.Dispose();
                    current.Dispose();
                    current = newer;
                    texture = CaptureInterop.GetTexture(current.Surface);
                }

                if (time >= nextGeometryCheck)
                {
                    nextGeometryCheck = time + GeometryInterval;
                    if (closed || !CaptureInterop.WindowExists(_window.Handle)) return Finish(SessionEnd.WindowClosed);
                    if (CaptureInterop.GetClientArea(_window.Handle) is { } now)
                    {
                        var sameSize = now.Right - now.Left == _format.Width && now.Bottom - now.Top == _format.Height;
                        if (sameSize)
                        {
                            resizedSince = -1;
                            if (now.Right <= poolSize.Width && now.Bottom <= poolSize.Height) area = now;
                        }
                        else if (resizedSince < 0) resizedSince = time;
                        else if (time - resizedSince >= ResizeDelay) return Finish(SessionEnd.Resized);
                    }
                }

                var convertStart = ProcessAudioCapture.Now;
                IMFSample? sample;
                // 인코더가 밀려 있으면 자리가 날 때까지 기다린다. 그동안의 화면은 쌓인다.
                while ((sample = converter.Convert(texture, area)) is null
                       && ProcessAudioCapture.Now - origin - time < CatchUpLimit && !_stop.WaitOne(2)) { }
                var writeStart = ProcessAudioCapture.Now;
                if (sample is not null)
                {
                    using (sample) writer.Write(sample, time, (tick + 1) * TimeSpan.TicksPerSecond / _format.Fps - time);
                    EncodedFrames++;
                }
                else DroppedFrames++;
                (converting, writing) = (writeStart - convertStart, ProcessAudioCapture.Now - writeStart);

                // 인코더 준비와 파일 마무리는 오래 걸리므로 모두 다른 스레드에서 하고, 여기서는 교체만 한다.
                bool flush;
                lock (_flushGate) flush = _flush is not null;
                var elapsed = time - writer.Start;
                if (preparing is null && (flush || elapsed >= ChunkLength - PrepareAhead))
                    preparing = Task.Run(() => new ChunkWriter(_ring.Directory, _format, manager));
                if (preparing is { IsCompleted: true } && (flush || elapsed >= ChunkLength))
                {
                    var finished = writer;
                    writer = preparing.GetAwaiter().GetResult();
                    preparing = null;
                    TaskCompletionSource? waiting;
                    lock (_flushGate) (waiting, _flush) = (_flush, null);
                    _finishing.RemoveAll(t => t.IsCompleted);
                    var previous = _finishing.ToArray();
                    _finishing.Add(Task.Run(async () =>
                    {
                        Complete(finished, session);
                        await Task.WhenAll(previous);
                        waiting?.TrySetResult();
                    }));
                }
            }

            SessionEnd Finish(SessionEnd reason)
            {
                Complete(writer, session);
                Log.Write($"녹화 종료({reason}): {EncodedFrames}프레임, 드롭 {DroppedFrames}");
                return reason;
            }
        }
        finally
        {
            _audio?.Dispose();
            try { preparing?.GetAwaiter().GetResult().Discard(); }
            catch (Exception e) { Log.Warn($"예비 인코더 정리: {e.Message}"); }
            writer.Dispose();
            Task.WaitAll([.. _finishing]); // D3D 장치를 놓기 전에 쓰던 파일을 끝낸다.
            texture?.Dispose();
            current?.Dispose();
        }
    }

    private void Complete(ChunkWriter writer, long session)
    {
        try
        {
            if (writer.Complete()) _ring.AddVideo(writer.TemporaryPath, session, writer.Start, writer.End);
        }
        catch (Exception e) { Log.Error("녹화 조각 완성", e); }
    }

    public bool Wait(int milliseconds) => _thread.Join(milliseconds);

    public void Dispose()
    {
        _stop.Set();
        _thread.Join();
    }

    /// <summary>기본 타이머(약 15ms)보다 정밀한 대기 타이머.</summary>
    private sealed partial class PrecisionTimer : WaitHandle
    {
        public PrecisionTimer() => SafeWaitHandle = new SafeWaitHandle(
            CreateWaitableTimerEx(0, 0, 2 /* HIGH_RESOLUTION */, 0x1F0003 /* TIMER_ALL_ACCESS */), true);

        public void Set(long ticks)
        {
            var due = -ticks;
            if (!SetWaitableTimer(SafeWaitHandle, in due, 0, 0, 0, false))
                Marshal.ThrowExceptionForHR(Marshal.GetHRForLastWin32Error());
        }

        [LibraryImport("kernel32.dll", EntryPoint = "CreateWaitableTimerExW", SetLastError = true)]
        private static partial IntPtr CreateWaitableTimerEx(IntPtr attributes, IntPtr name, uint flags, uint access);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool SetWaitableTimer(SafeWaitHandle timer, in long due, int period, IntPtr routine, IntPtr argument,
            [MarshalAs(UnmanagedType.Bool)] bool resume);
    }
}
