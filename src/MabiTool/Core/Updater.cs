using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace MabiTool.Core;

public sealed record AppRelease(Version Version, string DownloadUrl, string Sha256);

/// <summary>
/// 도구 자신을 새 버전으로 바꾼다. 실행 중인 exe는 덮어쓸 수 없으므로, 받아 둔 새 exe를 <see cref="Switch"/>로 실행해
/// 이 프로그램이 끝나기를 기다렸다가 제자리에 복사하고 다시 켜게 한다.
/// </summary>
public sealed class Updater(string? releaseUrl = null)
{
    /// <summary>새 exe가 교체 작업만 하도록 실행하는 인수: --replace (기다릴 프로세스) (바꿀 파일) (다시 켤 때의 인수).</summary>
    public const string Switch = "--replace";
    /// <summary>교체한 뒤 처음 켤 때의 인수. 다음에 이전 버전이 온다.</summary>
    public const string UpdatedSwitch = "--updated";

    private const string LatestRelease = "https://api.github.com/repos/RedMacaron/mabitool/releases/latest";
    private const string PackageName = "MabiTool.zip", ExeName = "MabiTool.exe";
    private const long MaxPackageBytes = 512L << 20;
    private static readonly HttpClient Http = CreateClient();

    private static string StagingDirectory => Path.Combine(Settings.DataDirectory, "update");
    private static string StagedExe => Path.Combine(StagingDirectory, ExeName);

    public static Version Current { get; } = Normalize(typeof(Updater).Assembly.GetName().Version!);

    /// <summary>exe 하나로 된 배포판만 교체할 수 있다. 개발용 빌드는 옆에 dll이 여러 개 있다.</summary>
#pragma warning disable IL3000 // 배포판에서 비어 있다는 점을 이용한다.
    public static bool IsSupported => typeof(Updater).Assembly.Location.Length == 0;
#pragma warning restore IL3000

    /// <returns>지금보다 새 버전이 없으면 null.</returns>
    public async Task<AppRelease?> FindNewerAsync(CancellationToken ct = default)
    {
        using var response = await Http.GetAsync(releaseUrl ?? LatestRelease, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidOperationException("GitHub에 공개된 배포판이 아직 없습니다.");
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var tag = document.RootElement.GetProperty("tag_name").GetString()!;
        if (!Version.TryParse(tag.TrimStart('v'), out var parsed)) throw new InvalidDataException($"버전을 알 수 없는 배포판입니다: {tag}");
        var version = Normalize(parsed);
        if (version <= Current) return null;

        foreach (var asset in document.RootElement.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != PackageName) continue;
            var digest = asset.TryGetProperty("digest", out var value) ? value.GetString() : null;
            if (digest?.StartsWith("sha256:") != true) throw new InvalidDataException("배포판을 검증할 SHA-256 값이 없습니다.");
            return new AppRelease(version, asset.GetProperty("browser_download_url").GetString()!, digest[7..]);
        }
        throw new InvalidDataException($"{tag} 배포판에 {PackageName}이 없습니다.");
    }

    /// <summary>새 버전을 받아 검증하고 교체할 준비를 한다.</summary>
    public async Task DownloadAsync(AppRelease release, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        CheckTarget();
        Directory.CreateDirectory(StagingDirectory);
        var package = Path.Combine(StagingDirectory, PackageName);
        try
        {
            using (var response = await Http.GetAsync(release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                response.EnsureSuccessStatusCode();
                var total = response.Content.Headers.ContentLength;
                await using var source = await response.Content.ReadAsStreamAsync(ct);
                await using var target = File.Create(package);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[1 << 17];
                long received = 0;
                while (await source.ReadAsync(buffer, ct) is var read and > 0)
                {
                    if ((received += read) > MaxPackageBytes) throw new InvalidDataException("업데이트 파일이 비정상적으로 큽니다.");
                    hash.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read), ct);
                    if (total > 0) progress?.Report((double)received / total.Value);
                }
                if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("받은 파일의 SHA-256이 GitHub 값과 다릅니다.");
            }
            if (await Task.Run(() => Stage(package), ct) != release.Version)
                throw new InvalidDataException("받은 파일의 버전이 배포판과 다릅니다.");
        }
        finally { File.Delete(package); }
    }

    /// <summary>이미 가지고 있는 배포판 zip으로 교체할 준비를 한다.</summary>
    /// <returns>그 파일의 버전.</returns>
    public async Task<Version> PrepareAsync(string package)
    {
        CheckTarget();
        return await Task.Run(() => Stage(package));
    }

    private static Version Stage(string package)
    {
        Directory.CreateDirectory(StagingDirectory);
        using (var archive = ZipFile.OpenRead(package))
        {
            var entry = archive.Entries.FirstOrDefault(e => e.Name.Equals(ExeName, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"압축 파일에 {ExeName}가 없습니다.");
            if (entry.Length > MaxPackageBytes) throw new InvalidDataException("업데이트 파일이 비정상적으로 큽니다.");
            entry.ExtractToFile(StagedExe, true);
        }
        var info = FileVersionInfo.GetVersionInfo(StagedExe);
        if (info.ProductName != "MabiTool" || !Version.TryParse(info.FileVersion, out var version))
            throw new InvalidOperationException("MabiTool 배포판이 아닙니다.");
        return Normalize(version);
    }

    /// <summary>받기 전에 실행 파일을 바꿀 수 있는 자리인지 확인한다.</summary>
    private static void CheckTarget()
    {
        if (!IsSupported) throw new InvalidOperationException("개발용 빌드는 업데이트할 수 없습니다. 배포판에서 사용해 주세요.");
        var probe = Environment.ProcessPath + ".new";
        try { File.WriteAllBytes(probe, []); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"프로그램 폴더에 쓸 수 없습니다: {Path.GetDirectoryName(probe)}");
        }
        File.Delete(probe);
    }

    /// <summary>준비한 새 exe를 실행한다. 새 exe는 이 프로그램이 끝나면 교체하고 다시 켠다.</summary>
    public static void Launch(params string[] restartArguments)
    {
        Process.Start(new ProcessStartInfo(StagedExe, [Switch, $"{Environment.ProcessId}", Environment.ProcessPath!, UpdatedSwitch, $"{Current}", .. restartArguments]))!.Dispose();
    }

    /// <summary>새 exe에서: 이전 프로그램이 끝나면 그 파일을 자신으로 바꾸고 켠다. 실패하면 이전 것을 다시 켠다.</summary>
    /// <returns>바꾸지 못했으면 그 이유.</returns>
    public static string? Replace(int process, string target, string[] restartArguments)
    {
        string? problem = null;
        try
        {
            WaitForExit(process);
            var temporary = target + ".new"; // 같은 폴더에 다 쓴 뒤 바꿔야 도중에 실패해도 이전 파일이 남는다.
            try
            {
                File.Copy(Environment.ProcessPath!, temporary, true);
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        File.Move(temporary, target, true);
                        break;
                    }
                    // 방금 끝난 프로그램이나 백신이 파일을 잠깐 잡고 있을 수 있다.
                    catch (Exception e) when (attempt < 20 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(500); }
                }
            }
            finally { File.Delete(temporary); }
            Log.Write($"업데이트: 새 버전({Current})으로 교체함");
        }
        catch (Exception e)
        {
            Log.Error("업데이트", e);
            problem = e.Message;
            restartArguments = restartArguments.Contains(AutoStart.TraySwitch) ? [AutoStart.TraySwitch] : [];
        }
        Process.Start(new ProcessStartInfo(target, restartArguments))!.Dispose();
        return problem;
    }

    private static void WaitForExit(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            if (!process.WaitForExit(TimeSpan.FromMinutes(2))) throw new TimeoutException("이전 프로그램이 종료되지 않았습니다.");
        }
        catch (ArgumentException) { } // 이미 끝났다.
    }

    /// <summary>교체에 쓴 파일을 지운다. 교체를 맡았던 프로그램이 아직 끝나는 중일 수 있어 잠시 뒤에 한다.</summary>
    public static async Task CleanUpAsync()
    {
        if (!Directory.Exists(StagingDirectory)) return;
        await Task.Delay(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        try { Directory.Delete(StagingDirectory, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"업데이트 파일 정리: {e.Message}"); }
    }

    private static Version Normalize(Version version) => new(version.Major, version.Minor, Math.Max(0, version.Build));

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("app-updater/1.0");
        return client;
    }
}
