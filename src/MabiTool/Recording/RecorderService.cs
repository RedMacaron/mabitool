using MabiTool.Core;
using Vortice.MediaFoundation;

namespace MabiTool.Recording;

public enum RecorderState { Off, Waiting, Recording, Error }

/// <summary>게임 창을 기다렸다가 녹화 세션을 이어 가고, 구간 저장을 처리한다.</summary>
public sealed class RecorderService : IDisposable
{
    private readonly Settings _settings;
    private readonly Func<GameWindow?> _findWindow;
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;
    private volatile RecordingSession? _session;
    private volatile bool _disposed;

    public RingStore Ring { get; }
    public RecorderState State { get; private set; }
    public string Status { get; private set; } = "꺼짐";
    public bool IsRecording => _session is not null;
    /// <summary>녹화된 조각의 시각과 비교할 때 쓰는 지금.</summary>
    public DateTimeOffset Now => _session?.Now ?? DateTimeOffset.UtcNow;

    /// <summary>녹화 중일 때의 화면 크기, 초당 프레임 수, 놓친 프레임 수.</summary>
    public (string Resolution, int Fps, long Dropped)? Current => _session is { } session ? (session.Resolution, session.Fps, session.DroppedFrames) : null;

    /// <summary>프레임을 놓쳤을 때, 새로 놓친 수와 함께 최대 10초에 한 번. 녹화 감시 스레드에서 일어난다.</summary>
    public event Action<long>? FramesDropped;

    public RecorderService(Settings settings, Func<GameWindow?>? findWindow = null)
    {
        (_settings, _findWindow) = (settings, findWindow ?? Game.FindWindow);
        MediaFactory.MFStartup(false).CheckError();
        Ring = new RingStore(settings.RingDirectory);
        ApplyLimits();
        _thread = new Thread(Supervise) { IsBackground = true, Name = "Recorder supervisor" };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    /// <summary>설정 변경을 바로 반영한다.</summary>
    public void Refresh()
    {
        ApplyLimits();
        _wake.Set();
    }

    private void ApplyLimits()
    {
        Ring.CapacityBytes = (long)_settings.RingCapacityGb << 30;
        Ring.MaxAge = TimeSpan.FromMinutes(_settings.RingMinutes);
    }

    private void Supervise()
    {
        var failures = 0;
        while (!_disposed)
        {
            if (!_settings.RecordingEnabled)
            {
                Report(RecorderState.Off, "꺼짐");
                _wake.WaitOne();
                continue;
            }
            if (_findWindow() is not { } window)
            {
                Report(RecorderState.Waiting, "마비노기 실행 대기 중");
                _wake.WaitOne(2000);
                continue;
            }

            var options = (_settings.Fps, _settings.BitrateMbps);
            using var session = RecordingSession.TryStart(window, Ring, options.Fps, options.BitrateMbps);
            if (session is null)
            {
                Report(RecorderState.Waiting, "창이 최소화되어 대기 중");
                _wake.WaitOne(1000);
                continue;
            }

            _session = session;
            var (reportedDrops, nextDropReport) = (0L, 0L);
            while (!session.Wait(500) && !_disposed && _settings.RecordingEnabled
                   && options == (_settings.Fps, _settings.BitrateMbps))
            {
                Report(RecorderState.Recording, $"녹화 중 · {session.Description}"
                    + (session.DroppedFrames > 0 ? $" · 드롭 {session.DroppedFrames}" : "")
                    + (session.AudioError is null ? "" : " · 소리 녹음 실패"));
                if (session.DroppedFrames > reportedDrops && Environment.TickCount64 >= nextDropReport)
                {
                    var dropped = session.DroppedFrames;
                    Log.Warn($"녹화: 프레임 {dropped - reportedDrops}개를 놓침 (누적 {dropped})");
                    FramesDropped?.Invoke(dropped - reportedDrops);
                    (reportedDrops, nextDropReport) = (dropped, Environment.TickCount64 + 10_000);
                }
            }
            session.Dispose();
            _session = null;

            if (session.End == SessionEnd.Faulted)
            {
                Report(RecorderState.Error, $"오류: {session.Error?.Message}");
                failures = Math.Min(failures + 1, 5);
                _wake.WaitOne(TimeSpan.FromSeconds(1 << failures));
            }
            else failures = 0;
        }
    }

    private void Report(RecorderState state, string status)
    {
        if (state != State) Log.Write($"녹화 상태: {status}");
        (State, Status) = (state, status);
    }

    /// <summary>구간을 클립으로 저장하고 만들어진 파일 경로를 반환한다.</summary>
    public async Task<IReadOnlyList<string>> SaveAsync(DateTimeOffset from, DateTimeOffset to,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (Ring.VideoChunks().LastOrDefault() is not { } last || to > last.EndTime) await FlushAsync();
        var files = await Task.Run(() => ClipExporter.Export(Ring, from, to, _settings.ClipDirectory, progress, ct), ct);
        Log.Write($"구간 저장: {from.LocalDateTime:HH:mm:ss}~{to.LocalDateTime:HH:mm:ss} → {string.Join(", ", files)}");
        return files;
    }

    /// <summary>아직 쓰는 중인 최근 몇 초를 재생·저장할 수 있게 만든다.</summary>
    public Task FlushAsync() => _session?.FlushAsync() ?? Task.CompletedTask;

    public void Dispose()
    {
        _disposed = true;
        _wake.Set();
        _thread.Join();
        MediaFactory.MFShutdown();
    }
}
