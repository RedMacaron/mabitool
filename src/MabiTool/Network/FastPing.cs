using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using MabiTool.Core;
using Microsoft.Win32;

namespace MabiTool.Network;

public sealed record FastPingStatus(string Adapter, string AdapterId, int? AckFrequency, int? NoDelay)
{
    public bool IsApplied => AckFrequency == 1 && NoDelay == 1;
}

/// <summary>
/// 현재 인터넷에 쓰는 어댑터의 TcpAckFrequency / TCPNoDelay 값을 바꾼다.
/// 값은 어댑터가 초기화될 때 읽히므로 변경 후 어댑터를 다시 시작한다.
/// </summary>
public static partial class FastPing
{
    public const string CommandLineSwitch = "--fastping";
    private const string AckName = "TcpAckFrequency";
    private const string NoDelayName = "TCPNoDelay";
    private static string ResultPath => Path.Combine(Settings.DataDirectory, "fastping-result.txt");

    public static FastPingStatus? GetStatus()
    {
        if (FindActiveAdapter() is not { } adapter) return null;
        using var key = Registry.LocalMachine.OpenSubKey(KeyPath(adapter.Id));
        return new FastPingStatus(adapter.Description, adapter.Id,
            key?.GetValue(AckName) as int?, key?.GetValue(NoDelayName) as int?);
    }

    /// <summary>일반 권한의 UI에서 호출. 자기 자신을 관리자 권한으로 다시 실행해 변경한다.</summary>
    public static async Task SetAsync(bool enable)
    {
        if (Game.IsRunning)
            throw new InvalidOperationException("적용하는 동안 인터넷이 잠시 끊깁니다. 게임을 종료한 뒤 시도해 주세요.");

        File.Delete(ResultPath);
        Process process;
        try
        {
            process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, [CommandLineSwitch, enable ? "on" : "off"])
            {
                UseShellExecute = true,
                Verb = "runas",
            })!;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            throw new InvalidOperationException("관리자 권한 요청이 취소되었습니다.");
        }

        using (process)
        {
            await process.WaitForExitAsync();
            if (process.ExitCode != 0)
                throw new InvalidOperationException(File.Exists(ResultPath)
                    ? await File.ReadAllTextAsync(ResultPath)
                    : $"설정 변경에 실패했습니다. (코드 {process.ExitCode})");
        }
    }

    /// <summary>관리자 권한으로 실행된 프로세스의 진입점.</summary>
    public static int RunElevated(string mode)
    {
        try
        {
            if (mode is not ("on" or "off")) throw new ArgumentException("알 수 없는 모드입니다.");
            Change(mode == "on");
            return 0;
        }
        catch (Exception e)
        {
            Log.Error("패스트핑 변경 실패", e);
            File.WriteAllText(ResultPath, e.Message);
            return 1;
        }
    }

    private static void Change(bool enable)
    {
        var adapter = FindActiveAdapter() ?? throw new InvalidOperationException("인터넷에 연결된 어댑터를 찾지 못했습니다.");
        if (adapter.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet
            or NetworkInterfaceType.Wireless80211))
            throw new InvalidOperationException($"VPN이나 가상 어댑터에는 적용하지 않습니다: {adapter.Description}");

        using var key = Registry.LocalMachine.OpenSubKey(KeyPath(adapter.Id), writable: true)
            ?? throw new InvalidOperationException("어댑터의 레지스트리 항목이 없습니다.");
        var index = adapter.GetIPProperties().GetIPv4Properties().Index;
        var previousAck = key.GetValue(AckName);
        var previousNoDelay = key.GetValue(NoDelayName);

        // Windows 기본 상태는 두 값이 아예 없는 것이다.
        Write(key, AckName, enable ? 1 : null);
        Write(key, NoDelayName, enable ? 1 : null);

        try
        {
            RestartAdapter(index);
            if (!WaitForInternet(TimeSpan.FromSeconds(40)))
                throw new InvalidOperationException("변경 후 인터넷 연결이 돌아오지 않아 이전 값으로 되돌렸습니다.");
        }
        catch
        {
            Write(key, AckName, previousAck);
            Write(key, NoDelayName, previousNoDelay);
            RestartAdapter(index);
            throw;
        }
        Log.Write($"패스트핑 {(enable ? "적용" : "해제")}: {adapter.Description}");
    }

    private static void Write(RegistryKey key, string name, object? value)
    {
        if (value is null) key.DeleteValue(name, throwOnMissingValue: false);
        else key.SetValue(name, value, RegistryValueKind.DWord);
    }

    private static void RestartAdapter(int interfaceIndex)
    {
        using var process = Process.Start(new ProcessStartInfo(
            Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            ["-NoProfile", "-NonInteractive", "-Command",
                $"$ErrorActionPreference='Stop'; Get-NetAdapter -InterfaceIndex {interfaceIndex} | Restart-NetAdapter -Confirm:$false"])
        {
            CreateNoWindow = true,
        })!;
        if (!process.WaitForExit(TimeSpan.FromSeconds(60)))
        {
            process.Kill();
            throw new InvalidOperationException("어댑터 재시작이 제한 시간을 넘겼습니다.");
        }
        if (process.ExitCode != 0) throw new InvalidOperationException("어댑터를 다시 시작하지 못했습니다.");
    }

    private static bool WaitForInternet(TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < timeout)
        {
            foreach (var address in new[] { "1.1.1.1", "8.8.8.8" })
            {
                try
                {
                    using var client = new TcpClient();
                    if (client.ConnectAsync(IPAddress.Parse(address), 443).Wait(TimeSpan.FromSeconds(2))) return true;
                }
                catch (AggregateException) { }
            }
            Thread.Sleep(1000);
        }
        return false;
    }

    private static string KeyPath(string adapterId) =>
        $@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{adapterId}";

    private static NetworkInterface? FindActiveAdapter()
    {
        var destination = BitConverter.ToUInt32(IPAddress.Parse("1.1.1.1").GetAddressBytes());
        if (GetBestInterface(destination, out var index) != 0) return null;
        return NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n =>
            n.Supports(NetworkInterfaceComponent.IPv4) && n.GetIPProperties().GetIPv4Properties()?.Index == index);
    }

    [LibraryImport("iphlpapi.dll")]
    private static partial int GetBestInterface(uint destination, out int index);
}
