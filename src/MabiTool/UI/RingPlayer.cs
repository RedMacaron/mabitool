using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MabiTool.Core;
using MabiTool.Recording;

namespace MabiTool.UI;

/// <summary>
/// 순환 녹화를 하나의 긴 영상처럼 재생한다. 플레이어 두 개를 번갈아 써서
/// 한쪽이 재생되는 동안 다음 조각을 미리 열어 두고, 소리는 PCM 조각에서 따로 재생해 영상에 맞춘다.
/// </summary>
public sealed class RingPlayer : Grid
{
    private sealed class Slot
    {
        public required MediaElement Element { get; init; }
        public RingChunk? Chunk { get; set; }
        public bool Opened { get; set; }
        public TimeSpan Seek { get; set; }
    }

    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly PreviewAudio _audio = new();
    private Slot _front, _back;
    private (RingChunk Chunk, TimeSpan Offset)? _queued;
    private RingStore? _ring;
    private double _speed = 1;

    public RingPlayer()
    {
        Background = Brushes.Black;
        ClipToBounds = true;
        _front = CreateSlot();
        _back = CreateSlot();
        _timer.Tick += (_, _) => Tick();
    }

    public event Action? Changed;

    public RingStore? Ring
    {
        get => _ring;
        set
        {
            Close();
            _ring = value;
        }
    }

    public DateTimeOffset? Position { get; private set; }
    public bool IsPlaying { get; private set; }

    public double Speed
    {
        get => _speed;
        set
        {
            _speed = value;
            _front.Element.SpeedRatio = _back.Element.SpeedRatio = value;
            _audio.Stop();
        }
    }

    /// <summary>해당 시각으로 이동한다. 녹화가 없는 구간이면 그다음 녹화의 처음으로 간다.</summary>
    public void Seek(DateTimeOffset time)
    {
        if (_ring?.VideoChunks() is not { Length: > 0 } chunks) return;
        _audio.Stop();

        var chunk = chunks.FirstOrDefault(c => c.EndTime > time) ?? chunks[^1];
        if (time < chunk.StartTime) time = chunk.StartTime;
        var last = chunk.EndTime - TimeSpan.FromMilliseconds(50);
        if (time > last) time = last;
        Position = time;
        Show(chunk, time - chunk.StartTime);
        Changed?.Invoke();
    }

    public void Play()
    {
        if (Position is null) return;
        IsPlaying = true;
        if (_front.Opened) _front.Element.Play();
        _timer.Start();
        Changed?.Invoke();
    }

    public void Pause()
    {
        IsPlaying = false;
        _timer.Stop();
        _audio.Stop();
        if (_front.Chunk is not null) _front.Element.Pause();
        Changed?.Invoke();
    }

    /// <summary>열어 둔 파일을 모두 놓는다.</summary>
    public void Close()
    {
        Pause();
        _queued = null;
        Position = null;
        Unload(_front);
        Unload(_back);
    }

    private Slot CreateSlot()
    {
        var element = new MediaElement
        {
            LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Manual,
            ScrubbingEnabled = true, IsMuted = true, Stretch = Stretch.Uniform, Opacity = 0,
        };
        RenderOptions.SetBitmapScalingMode(element, BitmapScalingMode.HighQuality);
        var slot = new Slot { Element = element };
        element.MediaOpened += (_, _) => Opened(slot);
        element.MediaEnded += (_, _) => { if (slot == _front) Advance(); };
        element.MediaFailed += (_, e) => Failed(slot, e.ErrorException);
        Children.Add(element);
        return slot;
    }

    private void Show(RingChunk chunk, TimeSpan offset)
    {
        if (_front.Chunk == chunk)
        {
            _queued = null;
            _front.Seek = offset;
            if (_front.Opened) _front.Element.Position = offset;
        }
        else if (_back.Chunk == chunk && _back.Opened)
        {
            _queued = null;
            Swap();
            _front.Element.Position = offset;
            if (IsPlaying) _front.Element.Play();
        }
        else if (_front.Chunk is not null && !_front.Opened)
            _queued = (chunk, offset); // 타임라인을 빠르게 끌 때: 여는 중인 조각이 끝난 뒤 마지막 요청만 처리한다.
        else Load(_front, chunk, offset);
    }

    private void Load(Slot slot, RingChunk chunk, TimeSpan offset)
    {
        (slot.Chunk, slot.Opened, slot.Seek) = (chunk, false, offset);
        slot.Element.Source = new Uri(chunk.Path);
        slot.Element.SpeedRatio = _speed;
        // Manual 모드에서는 재생을 지시해야 파일을 연다.
        slot.Element.Play();
        slot.Element.Pause();
    }

    private static void Unload(Slot slot)
    {
        slot.Element.Opacity = 0;
        slot.Element.Close();
        slot.Element.Source = null;
        (slot.Chunk, slot.Opened) = (null, false);
    }

    private void Opened(Slot slot)
    {
        slot.Opened = true;
        slot.Element.Position = slot.Seek;
        slot.Element.SpeedRatio = _speed;
        if (slot != _front) return;

        if (_queued is { } queued)
        {
            _queued = null;
            Show(queued.Chunk, queued.Offset);
            return;
        }
        slot.Element.Opacity = 1;
        _back.Element.Opacity = 0;
        if (IsPlaying) slot.Element.Play();
    }

    private void Failed(Slot slot, Exception error)
    {
        Log.Error($"재생({slot.Chunk?.Path})", error);
        var failed = slot.Chunk;
        Unload(slot);
        if (slot != _front) return;
        if (_queued is { } queued)
        {
            _queued = null;
            Load(_front, queued.Chunk, queued.Offset);
        }
        else if (IsPlaying && failed is not null && Next(failed) is { } next) Load(_front, next, TimeSpan.Zero);
        else Pause();
    }

    private void Swap()
    {
        (_front, _back) = (_back, _front);
        _front.Element.Opacity = 1;
        _back.Element.Opacity = 0;
        _back.Element.Pause();
    }

    private void Advance()
    {
        if (_front.Chunk is null) return;
        if (Next(_front.Chunk) is not { } next)
        {
            Pause();
            return;
        }
        Show(next, TimeSpan.Zero);
    }

    private RingChunk? Next(RingChunk chunk) => _ring?.VideoChunks().FirstOrDefault(c => c.StartTime > chunk.StartTime);

    private void Tick()
    {
        if (!_front.Opened || _front.Chunk is not { } chunk || _ring is null) return;
        var offset = _front.Element.Position;
        Position = chunk.StartTime + offset;

        if (Next(chunk) is { } next && _back.Chunk != next) Load(_back, next, TimeSpan.Zero);
        // 재생이 실제로 시작된 뒤에 소리를 붙인다.
        if (_speed == 1 && offset > _front.Seek) _audio.Sync(_ring, chunk.Session, chunk.Start + offset.Ticks);
        Changed?.Invoke();
    }
}
