using System.IO;
using System.Runtime.InteropServices;
using Vortice.MediaFoundation;

namespace MabiTool.Recording;

/// <summary>
/// 순환 녹화에서 원하는 구간을 MP4로 뽑는다. 영상은 다시 인코딩하지 않고 그대로 옮기므로 화질 손실이 없고 빠르다.
/// 시작점은 바로 앞 키프레임(최대 1초 전)에 맞춘다. 녹화가 비는 구간은 건너뛰고 이어 붙이며,
/// 도중에 해상도나 코덱이 바뀌었으면 파일을 나눈다.
/// </summary>
internal static class ClipExporter
{
    private const int AudioBlockFrames = MediaTypes.SampleRate / 50;

    public static IReadOnlyList<string> Export(RingStore ring, DateTimeOffset from, DateTimeOffset to, string directory,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        using var lease = ring.Read(from, to);
        var runs = lease.Sessions.SelectMany(ContiguousRuns).ToArray();
        if (runs.Length == 0) throw new InvalidOperationException("선택한 구간에 녹화된 영상이 없습니다.");

        Directory.CreateDirectory(directory);
        var total = runs.Sum(r => r.Length);
        var done = 0;
        var files = new List<string>();
        Output? output = null;
        try
        {
            foreach (var run in runs)
            {
                var sessionStart = DateTimeOffset.FromUnixTimeMilliseconds(run[0].Session);
                using var cursor = new RunCursor((from - sessionStart).Ticks, (to - sessionStart).Ticks);
                foreach (var chunk in run)
                {
                    ct.ThrowIfCancellationRequested();
                    using var reader = MediaFactory.MFCreateSourceReaderFromURL(chunk.Path, null!);
                    using var type = reader.GetNativeMediaType(SourceReaderIndex.FirstVideoStream, 0);
                    var signature = Signature(type);
                    if (output is null || output.Signature != signature)
                    {
                        if (output is not null) files.Add(output.Complete());
                        var start = chunk.StartTime > from ? chunk.StartTime : from;
                        output = new Output(directory, start, type, signature);
                    }
                    Copy(reader, chunk, cursor, output, ring, ct);
                    progress?.Report((double)++done / total);
                }
            }
            files.Add(output!.Complete());
            return files;
        }
        catch
        {
            output?.Discard();
            throw;
        }
    }

    private static void Copy(IMFSourceReader reader, RingChunk chunk, RunCursor cursor, Output output, RingStore ring, CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var sample = reader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out var flags, out var timestamp);
            if (sample is null)
            {
                if ((flags & SourceReaderFlag.EndOfStream) != 0) return;
                continue;
            }

            var time = chunk.Start + timestamp;
            if (time >= cursor.To)
            {
                sample.Dispose();
                return;
            }

            if (cursor.Audio is not null)
            {
                using (sample) output.Write(sample, time, cursor.Audio);
                continue;
            }

            // 시작점 이전: 가장 가까운 키프레임부터 모아 둔다.
            var end = time + sample.SampleDuration;
            var isKey = sample.GetUInt32(SampleAttributeKeys.CleanPoint, out var clean).Success && clean != 0;
            if (isKey) cursor.ClearPreroll();
            if (isKey || cursor.Preroll.Count > 0) cursor.Preroll.Add((sample, time));
            else sample.Dispose();

            if (end <= cursor.From || cursor.Preroll.Count == 0) continue;
            cursor.Audio = new RingAudioReader(ring, chunk.Session, cursor.Preroll[0].Time);
            output.BeginRun(cursor.Preroll[0].Time);
            foreach (var (held, heldTime) in cursor.Preroll) output.Write(held, heldTime, cursor.Audio);
            cursor.ClearPreroll();
        }
    }

    private static IEnumerable<RingChunk[]> ContiguousRuns(RingChunk[] chunks)
    {
        var run = new List<RingChunk>();
        foreach (var chunk in chunks)
        {
            if (run.Count > 0 && chunk.Start - run[^1].End > TimeSpan.TicksPerMillisecond * 500)
            {
                yield return [.. run];
                run.Clear();
            }
            run.Add(chunk);
        }
        if (run.Count > 0) yield return [.. run];
    }

    /// <summary>같은 파일에 이어 담을 수 있는지 판단하는 기준: 코덱, 해상도, SPS/PPS.</summary>
    private static string Signature(IMFMediaType type)
    {
        var header = type.GetBlobSize(MediaTypeAttributeKeys.MpegSequenceHeader, out var size).Success && size > 0
            ? Convert.ToHexString(type.GetBlob(MediaTypeAttributeKeys.MpegSequenceHeader)) : "";
        return $"{type.GetGUID(MediaTypeAttributeKeys.Subtype)} {type.GetUInt64(MediaTypeAttributeKeys.FrameSize):x} {header}";
    }

    private sealed class RunCursor(long from, long to) : IDisposable
    {
        public long From => from;
        public long To => to;
        public List<(IMFSample Sample, long Time)> Preroll { get; } = [];
        public RingAudioReader? Audio { get; set; }

        public void ClearPreroll()
        {
            foreach (var (sample, _) in Preroll) sample.Dispose();
            Preroll.Clear();
        }

        public void Dispose()
        {
            ClearPreroll();
            Audio?.Dispose();
        }
    }

    private sealed class Output
    {
        private readonly IMFSinkWriter _writer;
        private readonly int _video, _audio;
        private readonly string _path, _temporary;
        private readonly byte[] _pcm = new byte[AudioBlockFrames * MediaTypes.AudioBlockAlign];
        private long _runStart, _runBase, _end, _audioFrames;

        public string Signature { get; }

        public Output(string directory, DateTimeOffset start, IMFMediaType videoType, string signature)
        {
            Signature = signature;
            _path = UniquePath(directory, $"마비노기 {start.LocalDateTime:yyyy-MM-dd HH-mm-ss}");
            _temporary = Path.ChangeExtension(_path, ".저장중.mp4");
            _writer = MediaFactory.MFCreateSinkWriterFromURL(_temporary, null!, null!);
            _video = _writer.AddStream(videoType);
            _writer.SetInputMediaType(_video, videoType, null!);
            using var aac = MediaTypes.Aac();
            using var pcm = MediaTypes.Pcm();
            _audio = _writer.AddStream(aac);
            _writer.SetInputMediaType(_audio, pcm, null!);
            _writer.BeginWriting();
        }

        public void BeginRun(long time) => (_runStart, _runBase) = (time, _end);

        public void Write(IMFSample sample, long time, RingAudioReader audio)
        {
            var target = _runBase + time - _runStart;
            var duration = sample.SampleDuration;
            sample.SampleTime = target;
            if (sample.GetUInt64(SampleAttributeKeys.DecodeTimestamp, out _).Success)
                sample.Set(SampleAttributeKeys.DecodeTimestamp, (ulong)target);
            _writer.WriteSample(_video, sample);
            _end = target + duration;
            WriteAudio(audio, _end);
        }

        private void WriteAudio(RingAudioReader audio, long until)
        {
            while (RingStore.FramesToTicks(_audioFrames + AudioBlockFrames) <= until)
            {
                audio.Read(_pcm);
                using var buffer = MediaFactory.MFCreateMemoryBuffer(_pcm.Length);
                buffer.Lock(out var pointer, out _, out _);
                Marshal.Copy(_pcm, 0, pointer, _pcm.Length);
                buffer.Unlock();
                buffer.CurrentLength = _pcm.Length;
                using var sample = MediaFactory.MFCreateSample();
                sample.AddBuffer(buffer);
                sample.SampleTime = RingStore.FramesToTicks(_audioFrames);
                sample.SampleDuration = RingStore.FramesToTicks(AudioBlockFrames);
                _writer.WriteSample(_audio, sample);
                _audioFrames += AudioBlockFrames;
            }
        }

        public string Complete()
        {
            _writer.Finalize();
            _writer.Dispose();
            File.Move(_temporary, _path);
            return _path;
        }

        public void Discard()
        {
            _writer.Dispose();
            File.Delete(_temporary);
        }

        private static string UniquePath(string directory, string name)
        {
            var path = Path.Combine(directory, name + ".mp4");
            for (var i = 2; File.Exists(path); i++) path = Path.Combine(directory, $"{name} ({i}).mp4");
            return path;
        }
    }
}
