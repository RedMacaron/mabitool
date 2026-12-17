using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using MabiTool.Core;

namespace MabiTool.Recording;

/// <param name="Session">세션 시작 시각(Unix ms). 같은 세션의 조각은 형식이 같고 시간축을 공유한다.</param>
/// <param name="Start">세션 시작 기준 시각(100ns).</param>
public sealed record RingChunk(string Path, long Session, long Start, long End, long Bytes)
{
    public DateTimeOffset StartTime => DateTimeOffset.FromUnixTimeMilliseconds(Session).AddTicks(Start);
    public DateTimeOffset EndTime => DateTimeOffset.FromUnixTimeMilliseconds(Session).AddTicks(End);
}

/// <summary>
/// 순환 녹화 폴더. 시각 정보는 파일 이름에 담겨 있어 별도 색인이 없다.
/// 이 폴더에서는 아래 이름 규칙에 맞는 파일만 지운다.
/// </summary>
public sealed partial class RingStore
{
    /// <summary>PCM 조각 하나의 길이(초).</summary>
    internal const int AudioSegmentSeconds = 10;
    private const long MinimumFreeBytes = 5L << 30;

    private readonly Lock _gate = new();
    private readonly List<RingChunk> _video = [];
    private readonly List<RingChunk> _audio = [];
    private int _readers;

    public string Directory { get; }
    public long CapacityBytes { get; set; } = long.MaxValue;
    public TimeSpan MaxAge { get; set; } = TimeSpan.FromDays(365);

    public RingStore(string directory)
    {
        Directory = System.IO.Directory.CreateDirectory(directory).FullName;
        foreach (var file in new DirectoryInfo(Directory).EnumerateFiles())
        {
            if (PartPattern().IsMatch(file.Name)) file.Delete(); // 비정상 종료로 완성되지 못한 조각
            else if (VideoPattern().Match(file.Name) is { Success: true } v)
                _video.Add(new RingChunk(file.FullName, Number(v, 1), Number(v, 2), Number(v, 3), file.Length));
            else if (AudioPattern().Match(file.Name) is { Success: true } a)
                _audio.Add(AudioChunk(file.FullName, Number(a, 1), Number(a, 2), file.Length));
        }
        _video.Sort((a, b) => a.StartTime.CompareTo(b.StartTime));
        _audio.Sort((a, b) => a.StartTime.CompareTo(b.StartTime));
    }

    public long TotalBytes { get { lock (_gate) return _video.Sum(c => c.Bytes) + _audio.Sum(c => c.Bytes); } }

    /// <summary>시간순으로 정렬된 완성된 영상 조각.</summary>
    public RingChunk[] VideoChunks() { lock (_gate) return [.. _video]; }

    internal RingChunk? FindAudio(long session, long time)
    {
        lock (_gate) return _audio.FindLast(c => c.Session == session && c.Start <= time && time < c.End);
    }

    internal void AddVideo(ChunkBuffer content, long session, long start, long end)
    {
        var path = Path.Combine(Directory, $"v_{session}_{start}_{end}.mp4");
        var temporary = Path.Combine(Directory, $"{Guid.NewGuid():N}.part.mp4");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 0))
                file.Write(content.GetBuffer().AsSpan(0, (int)content.Length));
            File.Move(temporary, path);
        }
        catch
        {
            try { File.Delete(temporary); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
        var chunk = new RingChunk(path, session, start, end, content.Length);
        lock (_gate)
        {
            // 조각은 각자 다른 스레드에서 완성되므로 순서가 뒤바뀔 수 있다.
            var index = _video.FindLastIndex(c => c.StartTime <= chunk.StartTime);
            _video.Insert(index + 1, chunk);
        }
        Trim();
    }

    internal FileStream CreateAudio(long session, long startFrame)
    {
        var path = Path.Combine(Directory, $"a_{session}_{startFrame}.pcm");
        var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        lock (_gate)
            _audio.Add(AudioChunk(path, session, startFrame, (long)AudioSegmentSeconds * MediaTypes.SampleRate * MediaTypes.AudioBlockAlign));
        return stream;
    }

    /// <summary>구간에 걸친 영상 조각을 세션별로 반환한다. Dispose할 때까지 파일을 지우지 않는다.</summary>
    internal Lease Read(DateTimeOffset from, DateTimeOffset to)
    {
        lock (_gate)
        {
            _readers++;
            return new Lease(this, _video.Where(c => c.EndTime > from && c.StartTime < to)
                .GroupBy(c => c.Session).OrderBy(g => g.Key).Select(g => g.ToArray()).ToArray());
        }
    }

    internal void Trim()
    {
        lock (_gate)
        {
            if (_readers > 0) return;
            var total = _video.Sum(c => c.Bytes) + _audio.Sum(c => c.Bytes);
            var free = new DriveInfo(Path.GetPathRoot(Directory)!).AvailableFreeSpace;
            var oldest = DateTimeOffset.UtcNow - MaxAge;

            // 재생 중이라 잠긴 조각은 건너뛰고 다음 번에 지운다.
            for (var i = 0; i < _video.Count - 1;)
            {
                if (total <= CapacityBytes && free >= MinimumFreeBytes && _video[i].EndTime >= oldest) break;
                if (!Delete(_video, i, ref total, ref free)) i++;
                TrimAudio(ref total, ref free);
            }
            TrimAudio(ref total, ref free);
        }
    }

    /// <summary>남은 영상보다 앞선 소리는 쓸 일이 없다.</summary>
    private void TrimAudio(ref long total, ref long free)
    {
        for (var i = 0; _video.Count > 0 && i < _audio.Count && _audio[i].EndTime < _video[0].StartTime;)
            if (!Delete(_audio, i, ref total, ref free)) i++;
    }

    private static bool Delete(List<RingChunk> chunks, int index, ref long total, ref long free)
    {
        try { File.Delete(chunks[index].Path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        total -= chunks[index].Bytes;
        free += chunks[index].Bytes;
        chunks.RemoveAt(index);
        return true;
    }

    private static RingChunk AudioChunk(string path, long session, long startFrame, long bytes)
    {
        var start = FramesToTicks(startFrame);
        return new RingChunk(path, session, start, start + FramesToTicks(bytes / MediaTypes.AudioBlockAlign), bytes);
    }

    internal static long FramesToTicks(long frames) => frames * TimeSpan.TicksPerSecond / MediaTypes.SampleRate;
    internal static long TicksToFrames(long ticks) => (long)((Int128)ticks * MediaTypes.SampleRate / TimeSpan.TicksPerSecond);
    private static long Number(Match m, int group) => long.Parse(m.Groups[group].Value, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^v_(\d+)_(\d+)_(\d+)\.mp4$")] private static partial Regex VideoPattern();
    [GeneratedRegex(@"^a_(\d+)_(\d+)\.pcm$")] private static partial Regex AudioPattern();
    [GeneratedRegex(@"^[0-9a-f]{32}\.part\.mp4$")] private static partial Regex PartPattern();

    internal sealed class Lease(RingStore store, RingChunk[][] sessions) : IDisposable
    {
        public RingChunk[][] Sessions { get; } = sessions;
        public void Dispose() { lock (store._gate) store._readers--; }
    }
}

/// <summary>세션 시간축의 임의 위치에서 PCM을 읽는다. 녹음되지 않은 곳은 무음이다.</summary>
internal sealed class RingAudioReader(RingStore ring, long session, long startTime) : IDisposable
{
    private FileStream? _file;
    private long _fileStart, _fileEnd;

    /// <summary>다음에 읽을 샘플 번호.</summary>
    public long Position { get; set; } = RingStore.TicksToFrames(startTime);

    /// <summary>버퍼를 항상 끝까지 채운다.</summary>
    public void Read(Span<byte> buffer)
    {
        while (buffer.Length > 0)
        {
            if (_file is null || Position < _fileStart || Position >= _fileEnd) Open();
            var count = (int)Math.Min(buffer.Length, (_fileEnd - Position) * MediaTypes.AudioBlockAlign);
            var target = buffer[..count];
            var read = 0;
            if (_file is not null)
            {
                _file.Position = (Position - _fileStart) * MediaTypes.AudioBlockAlign;
                read = _file.ReadAtLeast(target, count, throwOnEndOfStream: false);
            }
            target[read..].Clear();
            Position += count / MediaTypes.AudioBlockAlign;
            buffer = buffer[count..];
        }
    }

    private void Open()
    {
        _file?.Dispose();
        _file = null;
        const long length = (long)RingStore.AudioSegmentSeconds * MediaTypes.SampleRate;
        _fileStart = Position / length * length;
        _fileEnd = _fileStart + length;
        if (ring.FindAudio(session, RingStore.FramesToTicks(_fileStart)) is not { } chunk) return;
        try
        {
            _file = new FileStream(chunk.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
        catch (FileNotFoundException) { }
    }

    public void Dispose() => _file?.Dispose();
}
