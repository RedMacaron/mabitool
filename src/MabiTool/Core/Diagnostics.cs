using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.IO.Compression;
using System.Text;
using Microsoft.Win32;
using Vortice.DXGI;

namespace MabiTool.Core;

/// <summary>비정상 종료 감지와, 문제를 살펴볼 때 필요한 정보를 한 파일로 모으는 기능.</summary>
public static class Diagnostics
{
    private static string RunningMarker => Path.Combine(Settings.DataDirectory, "running");

    /// <summary>시작을 기록한다. 지난번에 정상 종료하지 못했으면 그것도 남긴다.</summary>
    public static void Start()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception exception) Log.Error("치명적인 오류로 종료", exception);
        };
        TaskScheduler.UnobservedTaskException += (_, e) => Log.Error("백그라운드 작업 오류", e.Exception);

        if (File.Exists(RunningMarker)) Log.Warn($"지난번에 정상적으로 종료되지 않았습니다. (시작: {File.GetLastWriteTime(RunningMarker):yyyy-MM-dd HH:mm:ss})");
        File.WriteAllText(RunningMarker, "");
        Log.Write($"시작: 빌드 {BuildTime():yyyy-MM-dd HH:mm}, {Environment.OSVersion.VersionString}, .NET {Environment.Version}");
    }

    /// <summary>정상 종료를 기록한다.</summary>
    public static void Stop(string reason)
    {
        Log.Write(reason);
        File.Delete(RunningMarker);
    }

    // exe 하나로 합친 배포판에는 dll이 따로 없으므로 실행 파일을 기준으로 한다.
    public static DateTime BuildTime() => File.GetLastWriteTime(Environment.ProcessPath!);

    /// <param name="state">저장하는 시점의 기능별 상태.</param>
    public static void Save(string path, Settings settings, string state)
    {
        Log.Write("진단 파일 저장");
        var temp = path + ".tmp";
        try
        {
            using (var archive = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                AddText(archive, "상태.txt", $"""
                    저장 시각: {DateTime.Now:yyyy-MM-dd HH:mm:ss}
                    빌드: {BuildTime():yyyy-MM-dd HH:mm:ss}
                    Windows: {Environment.OSVersion.VersionString}
                    .NET: {Environment.Version}
                    CPU: {Attempt(Cpu)}
                    메모리: {GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (double)(1L << 30):F1}GB
                    그래픽카드: {Attempt(Gpus)}
                    녹화 드라이브 여유: {Attempt(() => $"{new DriveInfo(Path.GetPathRoot(settings.RecordingDirectory)!).AvailableFreeSpace / (double)(1L << 30):F0}GB")}

                    {state}
                    """);
                AddText(archive, "Windows 오류 기록.txt", Attempt(WindowsErrors));
                AddFile(archive, "log.txt", Log.FilePath);
                AddFile(archive, "log.old.txt", Log.OldFilePath);
                AddFile(archive, "settings.json", Path.Combine(Settings.DataDirectory, "settings.json"));
                AddFile(archive, "DXVK Client_d3d9.log", Path.Combine(settings.GameDirectory, "Client_d3d9.log"));
            }
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    private static string Cpu() =>
        Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null) as string ?? "알 수 없음";

    private static string Gpus()
    {
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        var names = new List<string>();
        for (uint i = 0; factory.EnumAdapters1(i, out var adapter).Success; i++)
            using (adapter) names.Add(adapter.Description1.Description);
        return string.Join(", ", names);
    }

    /// <summary>프로그램이 기록을 남길 틈도 없이 죽은 경우에도 Windows에는 이유가 남는다.</summary>
    private static string WindowsErrors()
    {
        var query = new EventLogQuery("Application", PathType.LogName,
            "*[System[Provider[@Name='.NET Runtime' or @Name='Application Error' or @Name='Application Hang'] and TimeCreated[timediff(@SystemTime) <= 1209600000]]]")
            { ReverseDirection = true };
        using var reader = new EventLogReader(query);
        var text = new StringBuilder();
        for (var found = 0; found < 10 && reader.ReadEvent() is { } record;)
            using (record)
            {
                var detail = string.Join(Environment.NewLine, record.Properties.Select(p => p.Value));
                if (!detail.Contains("MabiTool.exe", StringComparison.OrdinalIgnoreCase)) continue;
                found++;
                text.AppendLine($"── {record.TimeCreated:yyyy-MM-dd HH:mm:ss} {record.ProviderName}").AppendLine(detail).AppendLine();
            }
        return text.Length > 0 ? text.ToString() : "최근 2주 동안 이 도구의 오류 기록이 없습니다.";
    }

    private static string Attempt(Func<string> read)
    {
        try { return read(); }
        catch (Exception e) { return $"읽지 못함: {e.Message}"; }
    }

    private static void AddText(ZipArchive archive, string name, string text)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(true)); // 메모장이 한글로 읽도록 BOM을 붙인다.
        writer.Write(text);
    }

    private static void AddFile(ZipArchive archive, string name, string path)
    {
        if (!File.Exists(path)) return;
        // 다른 프로그램(게임 등)이 쓰는 중이어도 읽을 수 있게 연다.
        using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var target = archive.CreateEntry(name).Open();
        source.CopyTo(target);
    }
}
