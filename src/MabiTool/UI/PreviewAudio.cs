using System.Diagnostics;
using MabiTool.Core;
using MabiTool.Recording;
using NAudio.Wave;

namespace MabiTool.UI;

/// <summary>미리보기용 소리. 영상 위치를 기준으로 삼고, 어긋나면 읽는 위치를 옮겨 맞춘다.</summary>
internal sealed class PreviewAudio
{
    private static readonly long MaxDrift = TimeSpan.FromMilliseconds(60).Ticks;

    private WaveOutEvent? _output;
    private Source? _source;
    private long _session;
    private long _lastAdjusted;

    /// <param name="time">현재 영상의 세션 기준 시각(100ns).</param>
    public void Sync(RingStore ring, long session, long time)
    {
        if (_output is null || _session != session)
        {
            Start(ring, session, time);
            return;
        }
        if (Stopwatch.GetElapsedTime(_lastAdjusted) < TimeSpan.FromMilliseconds(600)) return;

        var played = _output.GetPosition() / MediaTypes.AudioBlockAlign;
        var drift = time - _source!.TimeAt(played);
        if (Math.Abs(drift) <= MaxDrift) return;
        _source.Shift(drift);
        _lastAdjusted = Stopwatch.GetTimestamp();
    }

    public void Stop()
    {
        _output?.Dispose();
        _output = null;
        _source?.Dispose();
        _source = null;
    }

    private void Start(RingStore ring, long session, long time)
    {
        Stop();
        try
        {
            _source = new Source(ring, session, time);
            _output = new WaveOutEvent { DesiredLatency = 150 };
            _output.Init(_source);
            _output.Play();
            _session = session;
            _lastAdjusted = Stopwatch.GetTimestamp();
        }
        catch (NAudio.MmException e)
        {
            Log.Error("미리보기 소리 재생", e);
            Stop();
        }
    }

    private sealed class Source(RingStore ring, long session, long time) : IWaveProvider, IDisposable
    {
        private readonly Lock _gate = new();
        private readonly RingAudioReader _reader = new(ring, session, time);
        private long _origin = RingStore.TicksToFrames(time); // 재생한 샘플 수를 세션 시각으로 바꾸는 기준

        public WaveFormat WaveFormat { get; } = new(MediaTypes.SampleRate, 16, 2);

        public long TimeAt(long playedFrames) { lock (_gate) return RingStore.FramesToTicks(_origin + playedFrames); }

        public void Shift(long ticks)
        {
            lock (_gate)
            {
                var frames = Math.Max(RingStore.TicksToFrames(ticks), -_reader.Position);
                _reader.Position += frames;
                _origin += frames;
            }
        }

        public int Read(byte[] buffer, int offset, int count)
        {
            lock (_gate) _reader.Read(buffer.AsSpan(offset, count));
            return count;
        }

        public void Dispose() { lock (_gate) _reader.Dispose(); }
    }
}
