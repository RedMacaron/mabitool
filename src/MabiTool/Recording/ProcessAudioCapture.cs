using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using MabiTool.Core;

namespace MabiTool.Recording;

/// <summary>
/// WASAPI 프로세스 루프백으로 대상 프로세스(와 자식)의 소리만 받아 PCM 조각으로 저장한다.
/// 파일 위치는 세션 시간축의 샘플 번호와 일치하며, 비는 구간은 무음으로 채운다.
/// </summary>
internal sealed class ProcessAudioCapture : IDisposable
{
    private const long SegmentFrames = (long)RingStore.AudioSegmentSeconds * MediaTypes.SampleRate;
    private const long MaxDriftFrames = MediaTypes.SampleRate / 20; // 50ms

    private readonly uint _processId;
    private readonly RingStore _ring;
    private readonly long _session;
    private readonly long _origin;
    private readonly ManualResetEvent _stop = new(false);
    private readonly Thread _thread;
    private FileStream? _file;
    private long _position;

    public string? Error { get; private set; }

    /// <param name="origin">세션 시작의 QPC 시각(100ns).</param>
    public ProcessAudioCapture(uint processId, RingStore ring, long session, long origin)
    {
        (_processId, _ring, _session, _origin) = (processId, ring, session, origin);
        _thread = new Thread(Run) { IsBackground = true, Name = "Audio capture", Priority = ThreadPriority.AboveNormal };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    private void Run()
    {
        try { Capture(); }
        catch (Exception e)
        {
            // 소리를 못 받아도 영상 녹화는 계속한다.
            Error = e.Message;
            Log.Error("게임 소리 녹음", e);
        }
        finally { _file?.Dispose(); }
    }

    private void Capture()
    {
        var client = Activate(_processId);
        using var ready = new AutoResetEvent(false);
        var format = new WaveFormat
        {
            Tag = 1, Channels = 2, SampleRate = MediaTypes.SampleRate, BitsPerSample = 16,
            BlockAlign = MediaTypes.AudioBlockAlign, BytesPerSecond = MediaTypes.SampleRate * MediaTypes.AudioBlockAlign,
        };
        const uint flags = 0x00020000 /* LOOPBACK */ | 0x00040000 /* EVENTCALLBACK */ | 0x80000000 /* AUTOCONVERTPCM */;
        client.Initialize(0, flags, 2_000_000, 0, ref format, IntPtr.Zero);
        client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle());
        client.GetService(typeof(IAudioCaptureClient).GUID, out var service);
        var capture = (IAudioCaptureClient)service;
        client.Start();

        var buffer = Array.Empty<byte>();
        WaitHandle[] handles = [_stop, ready];
        while (WaitHandle.WaitAny(handles, 1000) != 0)
        {
            capture.GetNextPacketSize(out var packet);
            while (packet > 0)
            {
                capture.GetBuffer(out var data, out var frames, out var bufferFlags, out _, out var qpc);
                var bytes = (int)frames * MediaTypes.AudioBlockAlign;
                if (buffer.Length < bytes) buffer = new byte[bytes];
                if ((bufferFlags & 2 /* SILENT */) != 0) Array.Clear(buffer, 0, bytes);
                else Marshal.Copy(data, buffer, 0, bytes);
                capture.ReleaseBuffer(frames);

                var time = (bufferFlags & 4 /* TIMESTAMP_ERROR */) == 0 && qpc > 0
                    ? (long)qpc
                    : Now - RingStore.FramesToTicks(frames);
                Append(buffer.AsSpan(0, bytes), RingStore.TicksToFrames(time - _origin));
                capture.GetNextPacketSize(out packet);
            }
            _file?.Flush();
        }
        client.Stop();
    }

    private void Append(ReadOnlySpan<byte> data, long frame)
    {
        var drift = frame - _position;
        if (drift > MaxDriftFrames || (_position == 0 && drift > 0))
            SkipTo(frame);
        else if (drift < -MaxDriftFrames)
            data = data[(int)Math.Min(data.Length, -drift * MediaTypes.AudioBlockAlign)..];
        Write(data);
    }

    /// <summary>소리가 없던 구간을 건너뛴다. 파일의 빈 부분은 0, 없는 파일은 읽을 때 무음이 된다.</summary>
    private void SkipTo(long frame)
    {
        if (_file is not null && frame / SegmentFrames == _position / SegmentFrames)
            _file.Position = frame % SegmentFrames * MediaTypes.AudioBlockAlign;
        else
        {
            _file?.Dispose();
            _file = null;
        }
        _position = frame;
    }

    private void Write(ReadOnlySpan<byte> data)
    {
        while (data.Length > 0)
        {
            var offset = _position % SegmentFrames;
            if (offset == 0 || _file is null)
            {
                _file?.Dispose();
                _file = _ring.CreateAudio(_session, _position - offset);
                _file.Position = offset * MediaTypes.AudioBlockAlign;
            }
            var count = (int)Math.Min(data.Length, (SegmentFrames - offset) * MediaTypes.AudioBlockAlign);
            _file.Write(data[..count]);
            _position += count / MediaTypes.AudioBlockAlign;
            data = data[count..];
        }
    }

    /// <summary>QPC를 100ns로 환산한 현재 시각. WGC와 WASAPI가 쓰는 시간축과 같다.</summary>
    public static long Now => (long)((Int128)Stopwatch.GetTimestamp() * TimeSpan.TicksPerSecond / Stopwatch.Frequency);

    public void Dispose()
    {
        _stop.Set();
        _thread.Join(3000);
    }

    private static unsafe IAudioClient Activate(uint processId)
    {
        // AUDIOCLIENT_ACTIVATION_PARAMS { PROCESS_LOOPBACK, { pid, INCLUDE_TARGET_PROCESS_TREE } }
        var parameters = stackalloc uint[3] { 1, processId, 0 };
        var variant = new BlobVariant { Type = 65 /* VT_BLOB */, Size = 12, Data = (IntPtr)parameters };
        var handler = new ActivationHandler();
        ActivateAudioInterfaceAsync(@"VAD\Process_Loopback", typeof(IAudioClient).GUID, (IntPtr)(&variant), handler, out var operation);
        if (!handler.Done.WaitOne(5000)) throw new TimeoutException("오디오 장치 연결 시간이 초과되었습니다.");
        operation.GetActivateResult(out var result, out var activated);
        Marshal.ThrowExceptionForHR(result);
        return (IAudioClient)activated;
    }

    [ComVisible(true)]
    private sealed class ActivationHandler : IActivateAudioInterfaceCompletionHandler, IAgileObject
    {
        public ManualResetEvent Done { get; } = new(false);
        public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation) => Done.Set();
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct BlobVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public uint Size;
        [FieldOffset(16)] public IntPtr Data;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public ushort Tag, Channels;
        public int SampleRate, BytesPerSecond;
        public ushort BlockAlign, BitsPerSample, ExtraSize;
    }

    [DllImport("mmdevapi.dll", PreserveSig = false, CharSet = CharSet.Unicode)]
    private static extern void ActivateAudioInterfaceAsync(string path, in Guid iid, IntPtr parameters,
        IActivateAudioInterfaceCompletionHandler handler, out IActivateAudioInterfaceAsyncOperation operation);

    [ComImport, Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAgileObject;

    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceCompletionHandler
    {
        void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation);
    }

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceAsyncOperation
    {
        void GetActivateResult(out int result, [MarshalAs(UnmanagedType.IUnknown)] out object activated);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        void Initialize(int shareMode, uint flags, long bufferDuration, long periodicity, ref WaveFormat format, IntPtr session);
        void GetBufferSize(out uint frames);
        void GetStreamLatency(out long latency);
        void GetCurrentPadding(out uint frames);
        void IsFormatSupported(int shareMode, ref WaveFormat format, out IntPtr closest);
        void GetMixFormat(out IntPtr format);
        void GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        void Start();
        void Stop();
        void Reset();
        void SetEventHandle(IntPtr handle);
        void GetService(in Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        void GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
        void ReleaseBuffer(uint frames);
        void GetNextPacketSize(out uint frames);
    }
}
