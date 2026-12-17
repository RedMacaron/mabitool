using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace MabiTool.Core;

public sealed class Settings
{
    public string GameDirectory { get; set; } = DefaultGameDirectory();

    // 화면
    public string Theme { get; set; } = "Light"; // System, Light, Dark, Custom
    /// <summary>Theme이 Custom일 때의 배경색(#RRGGBB).</summary>
    public string? BackgroundColor { get; set; }
    /// <summary>강조색(#RRGGBB). null이면 기본 분홍색.</summary>
    public string? AccentColor { get; set; }
    /// <summary>null이면 함께 들어 있는 Pretendard.</summary>
    public string? FontFamily { get; set; }

    // 종료
    /// <summary>창의 X를 눌렀을 때 트레이로 숨길지. false면 완전히 종료한다.</summary>
    public bool CloseToTray { get; set; } = true;
    public bool ReleaseFastPingOnExit { get; set; } = true;

    // DXVK
    public string? DxvkAppliedSha256 { get; set; }
    public string? DxvkAppliedVersion { get; set; }
    public bool DxvkAutoApply { get; set; }

    // 프로세스 우선순위
    public bool PriorityEnabled { get; set; }
    /// <summary>낮추지 않을 프로그램(확장자를 뺀 실행 파일 이름).</summary>
    public string[] PriorityExclusions { get; set; } = [];

    // 녹화
    public bool RecordingEnabled { get; set; }
    public string RecordingDirectory { get; set; } = DefaultRecordingDirectory();
    public int Fps { get; set; } = 60;
    public int BitrateMbps { get; set; } = 25;
    public int RingMinutes { get; set; } = 180;
    public int RingCapacityGb { get; set; } = 200;
    public int ClipSeconds { get; set; } = 120;
    /// <summary>녹화 중 프레임을 놓치면 트레이 알림을 띄울지.</summary>
    public bool NotifyDrops { get; set; } = true;

    public string RingDirectory => Path.Combine(RecordingDirectory, "Ring");
    public string ClipDirectory => Path.Combine(RecordingDirectory, "Clips");

    /// <summary>MABITOOL_DATA 환경 변수로 바꿀 수 있다(시험용).</summary>
    public static string DataDirectory { get; } = Directory.CreateDirectory(
        Environment.GetEnvironmentVariable("MABITOOL_DATA") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MabiTool")).FullName;

    private static string FilePath => Path.Combine(DataDirectory, "settings.json");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, IgnoreReadOnlyProperties = true };

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Json) ?? new Settings();
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            Log.Error("설정을 읽지 못해 기본값을 사용", e);
        }
        return new Settings();
    }

    public void Save()
    {
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
        File.Move(temp, FilePath, true);
    }

    /// <summary>게임 설치 프로그램이 적어 둔 위치. 없으면 기본 설치 위치.</summary>
    private static string DefaultGameDirectory() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Nexon\Mabinogi", "RootPath", null) is string { Length: > 0 } path && Directory.Exists(path)
            ? path : @"C:\Nexon\Mabinogi";

    /// <summary>순환 녹화는 용량을 많이 쓰므로 여유 공간이 가장 큰 고정 드라이브를 고른다.</summary>
    private static string DefaultRecordingDirectory()
    {
        var drive = DriveInfo.GetDrives()
            .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
            .MaxBy(d => d.AvailableFreeSpace);
        return Path.Combine(drive?.RootDirectory.FullName ?? @"C:\", "MabiTool");
    }
}
