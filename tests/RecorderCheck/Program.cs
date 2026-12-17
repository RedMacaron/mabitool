using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using MabiTool.Core;
using MabiTool.Recording;
using Vortice.MediaFoundation;

// 프레임마다 시각을 흑백 막대(2진수)로 그리고 1초마다 화면 번쩍임과 삑 소리를 내는 창을 녹화해
// 조각 경계의 프레임 누락, 구간 저장, 영상과 소리의 어긋남을 확인한다.
// 사용법: RecorderCheck <작업 폴더> [녹화 초]
//         RecorderCheck inspect <녹화된 폴더>
//         RecorderCheck dxvk <가짜 게임 폴더>
//         RecorderCheck trim <시험용 Ring 폴더>   (파일을 지운다)
//         RecorderCheck game <작업 폴더>
//         RecorderCheck priority <작업 폴더>      (직접 띄운 프로세스만 바꾼다)

internal static class Program
{
    private const int Bits = 16, BarWidth = 40;

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        if (args is ["priority-child"]) return PriorityCheck.Child();
        if (args is ["priority", var priorityDirectory]) return PriorityCheck.Run(priorityDirectory);
        if (args is ["dxvk", var gameDirectory]) return CheckDxvk(gameDirectory).GetAwaiter().GetResult();
        if (args is ["inspect", var recorded]) return InspectAll(recorded);
        if (args is ["trim", var ringDirectory]) return CheckTrim(ringDirectory);
        if (args is ["game", var gameOutput]) return CheckGame(gameOutput).GetAwaiter().GetResult();
        var directory = Path.Combine(args[0], $"check-{DateTime.Now:HHmmss}");
        var seconds = args.Length > 1 ? int.Parse(args[1]) : 26;
        var settings = new Settings
        {
            RecordingEnabled = true, RecordingDirectory = directory, Fps = 60, BitrateMbps = 25,
        };

        var surface = new Surface();
        var window = new Window { Title = "RecorderCheck", Width = 1600, Height = 900, Content = surface, ShowActivated = false, ShowInTaskbar = false };
        window.SourceInitialized += (_, _) => KeepInBackground(new WindowInteropHelper(window).Handle);
        var code = 1;
        window.Loaded += async (_, _) =>
        {
            var handle = new WindowInteropHelper(window).Handle;
            using var service = new RecorderService(settings, () => new GameWindow(handle, (uint)Environment.ProcessId));
            var cpu = Process.GetCurrentProcess().TotalProcessorTime;
            await Task.Delay(TimeSpan.FromSeconds(seconds));
            Console.WriteLine($"상태: {service.Status}");
            Console.WriteLine($"CPU: {(Process.GetCurrentProcess().TotalProcessorTime - cpu).TotalSeconds / seconds:P1} (코어 1개 기준, 창 그리기 포함)");
            var now = DateTimeOffset.UtcNow;
            var watch = Stopwatch.StartNew();
            var files = await service.SaveAsync(now.AddSeconds(-15), now);
            Console.WriteLine($"최근 15초 저장: {watch.ElapsedMilliseconds}ms");
            settings.RecordingEnabled = false;
            service.Refresh();
            await Task.Delay(1500);

            var chunks = service.Ring.VideoChunks();
            Console.WriteLine($"조각 {chunks.Length}개");
            for (var i = 0; i < chunks.Length; i++)
                Console.WriteLine($"  {TimeSpan.FromTicks(chunks[i].Start):ss\\.fff} ~ {TimeSpan.FromTicks(chunks[i].End):ss\\.fff}  {chunks[i].Bytes / 1e6:F1}MB"
                    + (i > 0 ? $"  틈 {(chunks[i].Start - chunks[i - 1].End) / 1e4:F2}ms" : ""));
            var ok = await Task.Run(() => chunks.Select(c => Inspect(c.Path, false)).ToArray().All(x => x));
            foreach (var file in files) ok &= await Task.Run(() => Inspect(file, true));
            code = ok ? 0 : 1;
            window.Close();
        };
        new Application().Run(window);
        return code;
    }

    /// <summary>검사 창이 사용자의 포커스를 빼앗지 않고 다른 창들 뒤에 머물게 한다. 가려져 있어도 캡처된다.</summary>
    private static void KeepInBackground(IntPtr window)
    {
        SetWindowLongPtr(window, -20 /* GWL_EXSTYLE */, GetWindowLongPtr(window, -20) | 0x08000000 /* WS_EX_NOACTIVATE */);
        SetWindowPos(window, 1 /* HWND_BOTTOM */, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 /* NOSIZE, NOMOVE, NOACTIVATE */);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(IntPtr window, int index, nint value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    /// <summary>창을 띄우지 않고 이미 녹화된 폴더만 검사한다.</summary>
    private static int InspectAll(string directory)
    {
        MediaFactory.MFStartup(false).CheckError();
        var ok = true;
        foreach (var path in Directory.GetFiles(directory, "v_*.mp4", SearchOption.AllDirectories)) ok &= Inspect(path, false);
        foreach (var path in Directory.GetFiles(directory, "마비노기*.mp4", SearchOption.AllDirectories)) ok &= Inspect(path, true);
        return ok ? 0 : 1;
    }

    /// <summary>용량 한도를 절반으로 줄였을 때 오래된 조각부터 지우는지 확인한다.</summary>
    private static int CheckTrim(string directory)
    {
        var ring = new RingStore(directory);
        var before = ring.VideoChunks();
        var bytes = ring.TotalBytes;
        ring.CapacityBytes = bytes / 2;
        using (ring.Read(DateTimeOffset.MinValue, DateTimeOffset.MaxValue)) ring.Trim();
        var whileReading = ring.VideoChunks().Length;
        ring.Trim();
        var after = ring.VideoChunks();
        var keptNewest = after.SequenceEqual(before[^after.Length..]);
        Console.WriteLine($"{before.Length}개 {bytes / 1e6:F1}MB → {after.Length}개 {ring.TotalBytes / 1e6:F1}MB (한도 {ring.CapacityBytes / 1e6:F1}MB), 읽는 중에는 {whileReading}개 유지, 최신 쪽만 남음: {keptNewest}");
        return keptNewest && whileReading == before.Length && ring.TotalBytes <= ring.CapacityBytes ? 0 : 1;
    }

    /// <summary>실행 중인 게임을 15초 녹화해 수치만 출력한다.</summary>
    private static async Task<int> CheckGame(string directory)
    {
        var settings = new Settings { RecordingEnabled = true, RecordingDirectory = directory };
        using var service = new RecorderService(settings);
        await Task.Delay(15000);
        Console.WriteLine($"상태: {service.Status}");
        var files = await service.SaveAsync(DateTimeOffset.UtcNow.AddSeconds(-10), DateTimeOffset.UtcNow);
        foreach (var chunk in service.Ring.VideoChunks())
            Console.WriteLine($"  {(chunk.End - chunk.Start) / 1e7:F2}초 {chunk.Bytes * 8 / ((chunk.End - chunk.Start) / 1e7) / 1e6:F1}Mbps");
        foreach (var pcm in Directory.GetFiles(settings.RingDirectory, "*.pcm"))
        {
            using var file = new FileStream(pcm, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var data = new byte[file.Length];
            file.ReadExactly(data);
            var peak = 0;
            foreach (var value in MemoryMarshal.Cast<byte, short>(data)) peak = Math.Max(peak, Math.Abs((int)value));
            Console.WriteLine($"  소리 {data.Length / 192000.0:F2}초, 최대 크기 {peak}/32767");
        }
        Console.WriteLine($"클립 {files.Count}개, {new FileInfo(files[0]).Length / 1e6:F1}MB");
        return 0;
    }

    /// <summary>최신 DXVK를 받아 검증하고, 지정한 폴더에 실제로 적용해 본다.</summary>
    private static async Task<int> CheckDxvk(string gameDirectory)
    {
        var real = new MabiTool.Dxvk.DxvkService(new Settings()).GetInstalled();
        Console.WriteLine($"게임에 설치된 버전: {real}");
        var service = new MabiTool.Dxvk.DxvkService(new Settings { GameDirectory = gameDirectory }, () => false);
        var releases = await service.GetReleasesAsync();
        Console.WriteLine($"릴리스: {string.Join(", ", releases.Select(r => r.Version))}");
        foreach (var release in releases.Take(2))
        {
            var dll = await service.GetDllAsync(release);
            var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(dll));
            Console.WriteLine($"{release.Version}: 검증 통과, {dll.Length}바이트, 설치본과 {(hash == real?.Sha256 ? "동일" : "다름")}");
            try
            {
                await service.ApplyAsync(release);
                Console.WriteLine($"  적용 결과: {service.GetInstalled()}");
            }
            catch (InvalidOperationException e) { Console.WriteLine($"  적용 거부: {e.Message}"); }
        }
        return 0;
    }

    private static bool Inspect(string path, bool clip)
    {
        using var attributes = MediaFactory.MFCreateAttributes(1);
        attributes.Set(SourceReaderAttributeKeys.EnableVideoProcessing, 1u);
        using var reader = MediaFactory.MFCreateSourceReaderFromURL(path, attributes);
        using (var native = reader.GetNativeMediaType(SourceReaderIndex.FirstVideoStream, 0))
        {
            var size = native.GetUInt64(MediaTypeAttributeKeys.FrameSize);
            Console.WriteLine($"{Path.GetFileName(path)}: {size >> 32}x{(uint)size}");
        }
        using (var rgb = MediaFactory.MFCreateMediaType())
        {
            rgb.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
            rgb.Set(MediaTypeAttributeKeys.Subtype, new Guid("00000016-0000-0010-8000-00AA00389B71")); // RGB32
            reader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, rgb);
        }
        int stride;
        using (var current = reader.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream))
            stride = (((int)(current.GetUInt64(MediaTypeAttributeKeys.FrameSize) >> 32) + 15) & ~15) * 4; // 디코더는 16픽셀 단위로 정렬한다.

        var frames = 0;
        long previous = -1, maxStep = 0, first = -1;
        int lastValue = -1, firstValue = 0, maxJump = 0, unreadable = 0;
        var flashes = new List<double>();
        var wasFlash = true;
        while (true)
        {
            using var sample = reader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out var flags, out var time);
            if ((flags & SourceReaderFlag.EndOfStream) != 0) break;
            if (sample is null) continue;
            using var buffer = sample.ConvertToContiguousBuffer();
            buffer.Lock(out var pointer, out _, out _);
            if (clip && frames == 100) SavePng(pointer, stride, path + ".png");
            var value = 0;
            for (var bit = 0; bit < Bits; bit++)
            {
                var level = Marshal.ReadByte(pointer, stride * 40 + (bit * BarWidth + BarWidth / 2) * 4);
                if (level > 128) value |= 1 << bit;
                if (level is > 60 and < 195) unreadable++;
            }
            var flash = Marshal.ReadByte(pointer, stride * 300 + 400 * 4) > 128;
            buffer.Unlock();
            if (flash && !wasFlash) flashes.Add(time / 1e7);
            wasFlash = flash;

            frames++;
            if (first < 0) (first, firstValue) = (time, value);
            if (previous >= 0) maxStep = Math.Max(maxStep, time - previous);
            if (lastValue >= 0 && value - lastValue >= 60)
                Console.WriteLine($"  {time / 1e7:F2}초에서 화면이 {value - lastValue}ms 멈춤");
            if (lastValue >= 0) maxJump = Math.Max(maxJump, value - lastValue);
            (previous, lastValue) = (time, value);
        }
        Console.WriteLine($"  프레임 {frames}, 시작 {first / 1e4:F1}ms, 최대 간격 {maxStep / 1e4:F1}ms, 화면 시각 {firstValue}→{lastValue}ms(영상 {(previous - first) / 1e4:F0}ms), 화면 시각 최대 점프 {maxJump}ms, 판독 불가 {unreadable}");
        var ok = frames > 0 && maxStep < 200_000 && maxJump < 60;

        if (clip)
        {
            var beeps = Beeps(path);
            Console.WriteLine($"  번쩍임 {flashes.Count}회, 소리 {beeps.Count}회");
            var offsets = flashes.Select(f => beeps.Count == 0 ? double.NaN : beeps.Select(b => b - f).MinBy(Math.Abs) * 1000).ToArray();
            Console.WriteLine($"  소리-영상 차이(ms): {string.Join(", ", offsets.Select(o => o.ToString("F0")))}");
            ok &= beeps.Count > 5;
        }
        return ok;
    }

    private static void SavePng(IntPtr pixels, int stride, string path)
    {
        var width = stride / 4;
        var image = System.Windows.Media.Imaging.BitmapSource.Create(width, 900, 96, 96, PixelFormats.Bgr32, null, pixels, stride * 900, stride);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private static List<double> Beeps(string path)
    {
        using var reader = MediaFactory.MFCreateSourceReaderFromURL(path, null!);
        using (var pcm = MediaTypes.Pcm()) reader.SetCurrentMediaType(SourceReaderIndex.FirstAudioStream, pcm);
        var result = new List<double>();
        double lastLoud = -1;
        while (true)
        {
            using var sample = reader.ReadSample(SourceReaderIndex.FirstAudioStream, SourceReaderControlFlag.None, out _, out var flags, out var time);
            if ((flags & SourceReaderFlag.EndOfStream) != 0) return result;
            if (sample is null) continue;
            using var buffer = sample.ConvertToContiguousBuffer();
            buffer.Lock(out var pointer, out _, out var length);
            for (var i = 0; i < length; i += MediaTypes.AudioBlockAlign)
            {
                if (Math.Abs((int)Marshal.ReadInt16(pointer, i)) < 200) continue;
                var at = time / 1e7 + (double)(i / MediaTypes.AudioBlockAlign) / MediaTypes.SampleRate;
                if (lastLoud < 0 || at - lastLoud > 0.3) result.Add(at);
                lastLoud = at;
            }
            buffer.Unlock();
        }
    }

    private sealed class Surface : FrameworkElement
    {
        private readonly Stopwatch _watch = Stopwatch.StartNew();
        private readonly System.Media.SoundPlayer _beep = new(Tone());
        private long _lastSecond = -1;

        public Surface()
        {
            _beep.Load();
            CompositionTarget.Rendering += (_, _) => InvalidateVisual();
        }

        protected override void OnRender(DrawingContext drawing)
        {
            var now = _watch.ElapsedMilliseconds;
            drawing.DrawRectangle(Brushes.Black, null, new Rect(RenderSize));
            var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            for (var bit = 0; bit < Bits; bit++)
                if ((now >> bit & 1) != 0)
                    drawing.DrawRectangle(Brushes.White, null, new Rect(bit * BarWidth / scale, 0, BarWidth / scale, 80 / scale));
            if (now % 1000 < 100) drawing.DrawRectangle(Brushes.White, null, new Rect(0, 200 / scale, 800 / scale, 200 / scale));
            if (now / 1000 == _lastSecond) return;
            _lastSecond = now / 1000;
            _beep.Play();
        }

        /// <summary>아주 작은 소리의 0.1초짜리 880Hz WAV.</summary>
        private static MemoryStream Tone()
        {
            const int samples = 4800;
            var stream = new MemoryStream();
            var writer = new BinaryWriter(stream);
            writer.Write("RIFF"u8); writer.Write(36 + samples * 2); writer.Write("WAVEfmt "u8);
            writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(48000); writer.Write(96000);
            writer.Write((short)2); writer.Write((short)16); writer.Write("data"u8); writer.Write(samples * 2);
            for (var i = 0; i < samples; i++) writer.Write((short)(Math.Sin(i * 880 * Math.Tau / 48000) * 1500));
            stream.Position = 0;
            return stream;
        }
    }
}
