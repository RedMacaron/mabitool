namespace MabiTool.Recording;

/// <summary>
/// 화면이 도착한 시각과 함께 쌓아 두는 줄. 녹화 스레드가 잠깐 막혀도 그동안의 화면을 잃지 않고 순서대로 따라잡게 한다.
/// 한 틱(1/fps초) 안에 여러 장이 오면 마지막 것만 남긴다.
/// </summary>
internal sealed class FrameQueue<T>(int fps, int capacity) : IDisposable where T : class, IDisposable
{
    private readonly LinkedList<(T Frame, long Time)> _frames = new();
    private readonly Lock _gate = new();
    private long _origin;
    private int _lost;
    private bool _disposed;

    /// <summary>틱을 세기 시작하는 시각(100ns).</summary>
    public long Origin { set { lock (_gate) _origin = value; } }

    public void Add(T frame, long time)
    {
        T? unused = null;
        lock (_gate)
        {
            if (_disposed) unused = frame;
            else
            {
                if (_frames.Last is { } last && Slot(last.Value.Time) == Slot(time))
                {
                    unused = last.Value.Frame;
                    _frames.RemoveLast();
                }
                else if (_frames.Count == capacity)
                {
                    unused = _frames.First!.Value.Frame;
                    _frames.RemoveFirst();
                    _lost++;
                }
                _frames.AddLast((frame, time));
            }
        }
        unused?.Dispose();
    }

    /// <summary>주어진 시각까지 도착한 것 중 가장 새것. 없으면 null.</summary>
    public T? TakeUntil(long time)
    {
        T? newest = null;
        while (true)
        {
            T? next;
            lock (_gate)
            {
                if (_frames.First is not { } first || first.Value.Time > time) return newest;
                next = first.Value.Frame;
                _frames.RemoveFirst();
            }
            newest?.Dispose();
            newest = next;
        }
    }

    /// <summary>지난번에 물은 뒤로 자리가 없어 버린 화면 수.</summary>
    public int TakeLost()
    {
        lock (_gate)
        {
            var lost = _lost;
            _lost = 0;
            return lost;
        }
    }

    private long Slot(long time) => (time - _origin) * fps / TimeSpan.TicksPerSecond;

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            foreach (var (frame, _) in _frames) frame.Dispose();
            _frames.Clear();
        }
    }
}
