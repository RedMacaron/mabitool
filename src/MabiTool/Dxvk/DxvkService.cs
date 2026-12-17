using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MabiTool.Core;

namespace MabiTool.Dxvk;

public sealed record DxvkRelease(string Version, DateTimeOffset PublishedAt, string DownloadUrl, string? Sha256)
{
    public override string ToString() => $"{Version}  ({PublishedAt.LocalDateTime:yyyy-MM-dd})";
}

public sealed record DxvkInstalled(string Version, string Sha256);

/// <summary>
/// 마비노기의 Vulkan 옵션은 게임 폴더의 d3d9_dxvk.dll(DXVK의 x64 d3d9.dll)을 불러온다.
/// 공식 GitHub 릴리스에서 받아 검증한 뒤 그 파일만 교체한다.
/// </summary>
public sealed partial class DxvkService(Settings settings, Func<bool>? isGameRunning = null)
{
    private const string ReleasesUrl = "https://api.github.com/repos/doitsujin/dxvk/releases?per_page=15";
    private const long MaxArchiveBytes = 128L << 20;
    private static readonly HttpClient Http = CreateClient();

    private string StoreDirectory => Path.Combine(Settings.DataDirectory, "dxvk");
    private string TargetPath => Path.Combine(settings.GameDirectory, "d3d9_dxvk.dll");

    public async Task<IReadOnlyList<DxvkRelease>> GetReleasesAsync(CancellationToken ct = default)
    {
        using var document = JsonDocument.Parse(await Http.GetStringAsync(ReleasesUrl, ct));
        var releases = new List<DxvkRelease>();
        foreach (var release in document.RootElement.EnumerateArray())
        {
            if (release.GetProperty("prerelease").GetBoolean() || release.GetProperty("draft").GetBoolean()) continue;
            var tag = release.GetProperty("tag_name").GetString()!;
            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                // dxvk-native(리눅스용)나 sniper 빌드는 제외한다.
                if (asset.GetProperty("name").GetString() != $"dxvk-{tag.TrimStart('v')}.tar.gz") continue;
                var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
                releases.Add(new DxvkRelease(tag.TrimStart('v'),
                    release.GetProperty("published_at").GetDateTimeOffset(),
                    asset.GetProperty("browser_download_url").GetString()!,
                    digest?.StartsWith("sha256:") == true ? digest[7..] : null));
            }
        }
        return releases.OrderByDescending(r => Version.Parse(r.Version)).ToList();
    }

    public DxvkInstalled? GetInstalled()
    {
        if (!File.Exists(TargetPath)) return null;
        var bytes = File.ReadAllBytes(TargetPath);
        return new DxvkInstalled(ReadVersion(bytes) ?? "알 수 없음", Hash(bytes));
    }

    /// <summary>
    /// 실행 중인 게임이 DXVK를 쓰고 있는지. DXVK는 불려올 때마다 게임 폴더에 로그를 새로 만든다.
    /// 게임이 꺼져 있거나 알 수 없으면 null.
    /// </summary>
    public bool? IsUsedByGame()
    {
        if (Game.StartTime is not { } started) return null;
        var log = new FileInfo(Path.Combine(settings.GameDirectory, "Client_d3d9.log"));
        return log.Exists && log.LastWriteTime >= started;
    }

    /// <summary>이 프로그램으로 적용한 뒤 게임 패치 등으로 파일이 바뀌었는지.</summary>
    public bool WasReplaced(DxvkInstalled? installed) =>
        settings.DxvkAppliedSha256 is { } applied && installed?.Sha256 != applied;

    public async Task ApplyAsync(DxvkRelease release, CancellationToken ct = default)
    {
        var dll = await GetDllAsync(release, ct);
        if (!Directory.Exists(settings.GameDirectory))
            throw new InvalidOperationException($"게임 폴더가 없습니다: {settings.GameDirectory}");
        if (isGameRunning?.Invoke() ?? Game.IsRunning)
            throw new InvalidOperationException("게임을 종료한 뒤 적용해 주세요.");

        if (GetInstalled() is { } current) Backup(current);

        // 같은 폴더에 쓴 뒤 교체해야 도중에 실패해도 기존 파일이 깨지지 않는다.
        var temp = TargetPath + ".new";
        try
        {
            await File.WriteAllBytesAsync(temp, dll, ct);
            File.Move(temp, TargetPath, true);
        }
        finally
        {
            File.Delete(temp);
        }

        settings.DxvkAppliedSha256 = Hash(dll);
        settings.DxvkAppliedVersion = release.Version;
        settings.Save();
        Log.Write($"DXVK {release.Version} 적용");
    }

    /// <summary>검증된 d3d9.dll을 반환한다. 한 번 받은 버전은 저장소에서 다시 쓴다.</summary>
    public async Task<byte[]> GetDllAsync(DxvkRelease release, CancellationToken ct = default)
    {
        var stored = Path.Combine(StoreDirectory, release.Version, "d3d9.dll");
        var storedHash = stored + ".sha256";
        if (File.Exists(stored) && File.Exists(storedHash))
        {
            var cached = await File.ReadAllBytesAsync(stored, ct);
            if (Hash(cached) == await File.ReadAllTextAsync(storedHash, ct)) return cached;
        }

        using var response = await Http.GetAsync(release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaxArchiveBytes)
            throw new InvalidDataException("DXVK 압축 파일이 비정상적으로 큽니다.");
        var archive = await response.Content.ReadAsByteArrayAsync(ct);

        if (release.Sha256 is null)
            throw new InvalidDataException("GitHub가 이 릴리스의 SHA-256을 제공하지 않아 검증할 수 없습니다.");
        if (!Hash(archive).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("받은 파일의 SHA-256이 GitHub 값과 다릅니다.");

        var dll = ExtractDll(archive, release.Version);
        Validate(dll, release.Version);

        Directory.CreateDirectory(Path.GetDirectoryName(stored)!);
        await File.WriteAllBytesAsync(stored, dll, ct);
        await File.WriteAllTextAsync(storedHash, Hash(dll), ct);
        return dll;
    }

    private void Backup(DxvkInstalled current)
    {
        var directory = Directory.CreateDirectory(Path.Combine(StoreDirectory, "backup")).FullName;
        var path = Path.Combine(directory, $"d3d9_dxvk-{current.Sha256[..16]}.dll");
        if (!File.Exists(path)) File.Copy(TargetPath, path);
    }

    private static byte[] ExtractDll(byte[] archive, string version)
    {
        using var gzip = new GZipStream(new MemoryStream(archive), CompressionMode.Decompress);
        using var tar = new TarReader(gzip);
        while (tar.GetNextEntry() is { } entry)
        {
            if (entry.Name.TrimStart('.', '/') != $"dxvk-{version}/x64/d3d9.dll" || entry.DataStream is null) continue;
            using var memory = new MemoryStream();
            entry.DataStream.CopyTo(memory);
            return memory.ToArray();
        }
        throw new InvalidDataException("압축 파일에 x64/d3d9.dll이 없습니다.");
    }

    private static void Validate(byte[] dll, string version)
    {
        using var pe = new PEReader(new MemoryStream(dll));
        if (pe.PEHeaders.CoffHeader.Machine != Machine.Amd64 || !pe.PEHeaders.IsDll)
            throw new InvalidDataException("d3d9.dll이 64비트 DLL이 아닙니다.");
        if (ReadVersion(dll) != version)
            throw new InvalidDataException("d3d9.dll의 버전이 릴리스와 다릅니다.");
    }

    /// <summary>DXVK는 자기 버전을 "\0 3.2.1 \0" 형태의 문자열로 담고 있다.</summary>
    private static string? ReadVersion(byte[] dll)
    {
        var text = Encoding.Latin1.GetString(dll);
        if (!text.Contains("DXVK: ")) return null;
        var match = VersionPattern().Match(text);
        return match.Success ? match.Groups[1].Value : null;
    }

    [GeneratedRegex(@"\0v?(\d\.\d{1,2}(?:\.\d{1,2})?)\0")]
    private static partial Regex VersionPattern();

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("dxvk-updater/1.0");
        return client;
    }
}
