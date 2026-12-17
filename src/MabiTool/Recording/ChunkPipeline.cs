using System.Collections.Concurrent;
using System.Diagnostics;
using MabiTool.Core;
using Vortice.MediaFoundation;

namespace MabiTool.Recording;

/// <summary>
/// 변환된 화면을 별도 스레드에서 차례로 인코더에 넣고, 정해진 길이마다 조각을 바꾼다.
/// 새 인코더에 처음 넣을 때 길게는 1초 가까이 막히는 일이 있어, 화면을 모으는 쪽이 기다리지 않도록 나눈 것이다.
/// </summary>
internal sealed class ChunkPipeline : IDisposable
{
    private static readonly long ChunkLength = TimeSpan.FromSeconds(10).Ticks;
    private static readonly long PrepareAhead = TimeSpan.FromSeconds(3).Ticks;
    private static readonly TimeSpan SlowWrite = TimeSpan.FromMilliseconds(50), SlowSave = TimeSpan.FromSeconds(3);

    private readonly RingStore _ring;
    private readonly VideoFormat _format;
    private readonly IMFDXGIDeviceManager _manager;
    private readonly BlockingCollection<(IMFSample Sample, long Time, long Duration)> _queue = [];
    private readonly ConcurrentBag<ChunkBuffer> _buffers = [];
    private readonly List<Task> _finishing = [];
    private readonly Lock _flushGate = new();
    private readonly Thread _thread;
    private ChunkWriter _writer;
    private Task<ChunkWriter>? _preparing;
    private TaskCompletionSource? _flush;
    private long _session, _lastQueued = -1, _flushTime;
    private bool _ended;

    public long Written { get; private set; }
    /// <summary>인코딩을 계속할 수 없게 된 이유.</summary>
    public Exception? Error { get; private set; }

    public ChunkPipeline(RingStore ring, VideoFormat format, IMFDXGIDeviceManager manager)
    {
        (_ring, _format, _manager) = (ring, format, manager);
        _writer = CreateWriter();
        _thread = new Thread(Run) { IsBackground = true, Name = "Video encode", Priority = ThreadPriority.AboveNormal };
    }

    /// <param name="session">세션 시작 시각(Unix ms). 조각 파일 이름에 쓴다.</param>
    public void Start(long session)
    {
        _session = session;
        _thread.Start();
    }

    /// <summary>샘플을 맡긴다. 다 쓰면 여기서 놓는다.</summary>
    public void Add(IMFSample sample, long time, long duration)
    {
        lock (_flushGate) _lastQueued = time;
        _queue.Add((sample, time, duration));
    }

    /// <summary>지금까지 맡긴 부분을 완성된 조각으로 만든다. 녹화는 끊기지 않는다.</summary>
    public Task FlushAsync()
    {
        lock (_flushGate)
        {
            if (_ended || _lastQueued < 0) return Task.CompletedTask;
            _flushTime = _lastQueued;
            _flush ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return _flush.Task;
        }
    }

    private void Run()
    {
        foreach (var (sample, time, duration) in _queue.GetConsumingEnumerable())
        {
            using (sample)
            {
                if (Error is not null) continue; // 남은 샘플을 놓기만 한다.
                try { Write(sample, time, duration); }
                catch (Exception e) { Error = e; }
            }
        }
    }

    private void Write(IMFSample sample, long time, long duration)
    {
        var started = Stopwatch.GetTimestamp();
        _writer.Write(sample, time, duration);
        Written++;
        if (Stopwatch.GetElapsedTime(started) is var spent && spent > SlowWrite)
            Log.Write($"인코더가 {spent.TotalMilliseconds:F0}ms 막힘 (조각 {(time - _writer.Start) / 1e7:F2}초째, 그동안 {_queue.Count}장 대기)");

        // 인코더 준비와 파일 마무리는 오래 걸리므로 다른 스레드에서 하고, 여기서는 교체만 한다.
        bool flush;
        lock (_flushGate) flush = _flush is not null && time >= _flushTime;
        var elapsed = time - _writer.Start;
        if (_preparing is null && (flush || elapsed >= ChunkLength - PrepareAhead)) _preparing = Task.Run(CreateWriter);
        if (_preparing is not { IsCompleted: true } || !flush && elapsed < ChunkLength) return;

        var finished = _writer;
        _writer = _preparing.GetAwaiter().GetResult();
        _preparing = null;
        TaskCompletionSource? waiting = null;
        if (flush) lock (_flushGate) (waiting, _flush) = (_flush, null);
        _finishing.RemoveAll(t => t.IsCompleted);
        var previous = _finishing.ToArray();
        _finishing.Add(Task.Run(async () =>
        {
            Save(finished);
            await Task.WhenAll(previous);
            waiting?.TrySetResult();
        }));
    }

    private ChunkWriter CreateWriter()
    {
        // 10초 분량의 큰 버퍼를 조각마다 새로 잡지 않고 돌려쓴다.
        if (!_buffers.TryTake(out var buffer)) buffer = new ChunkBuffer(_format.BitrateMbps * 125_000 * 11);
        return new ChunkWriter(buffer, _format, _manager);
    }

    private void Save(ChunkWriter writer)
    {
        try
        {
            if (!writer.Complete()) return;
            var started = Stopwatch.GetTimestamp();
            _ring.AddVideo(writer.Buffer, _session, writer.Start, writer.End);
            if (Stopwatch.GetElapsedTime(started) is var spent && spent > SlowSave) Log.Write($"조각을 디스크에 쓰는 데 {spent.TotalSeconds:F1}초 걸림");
        }
        catch (Exception e) { Log.Error("녹화 조각 완성", e); }
        finally { _buffers.Add(writer.Buffer); }
    }

    /// <summary>맡은 것을 모두 인코딩하고 마지막 조각까지 저장한다.</summary>
    public void Dispose()
    {
        if (_ended) return;
        _queue.CompleteAdding();
        if (_thread.ThreadState.HasFlag(System.Threading.ThreadState.Unstarted)) _writer.Dispose();
        else
        {
            _thread.Join();
            Save(_writer);
        }
        try { _preparing?.GetAwaiter().GetResult().Dispose(); }
        catch (Exception e) { Log.Warn($"예비 인코더 정리: {e.Message}"); }
        Task.WaitAll([.. _finishing]); // D3D 장치를 놓기 전에 쓰던 것을 끝낸다.
        lock (_flushGate)
        {
            _ended = true;
            _flush?.TrySetResult();
        }
        _queue.Dispose();
    }
}
