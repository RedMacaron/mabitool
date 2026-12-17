using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using MabiTool.Core;

namespace MabiTool.Network;

/// <param name="Milliseconds">응답이 없었으면 null.</param>
/// <param name="Target">무엇까지 잰 값인지.</param>
public sealed record PingSample(double? Milliseconds, string Target);

/// <summary>
/// 지연 시간을 잰다. 게임이 실행 중이면 게임 서버까지 재고, 서버가 핑에 답하지 않으면
/// 서버로 가는 경로에서 답하는 가장 먼 지점까지 잰다. 게임이 꺼져 있으면 1.1.1.1까지 잰다.
/// </summary>
public sealed partial class PingMonitor
{
    private const int MaxHops = 20, TimeoutMilliseconds = 1000;
    private static readonly IPAddress Internet = IPAddress.Parse("1.1.1.1");
    private static readonly TimeSpan RouteLifetime = TimeSpan.FromMinutes(2);

    private sealed record Route(IPAddress Server, int Hops, bool ReachesServer);

    private Route? _route;
    private long _routeFound;
    private int _misses;

    public async Task<PingSample> MeasureAsync()
    {
        var server = await Task.Run(FindGameServer);
        if (server is null) return new PingSample(await SendAsync(Internet, 128, IPStatus.Success), "인터넷 (1.1.1.1)");

        if (_route is null || !_route.Server.Equals(server) || _misses >= 3 || Stopwatch.GetElapsedTime(_routeFound) > RouteLifetime)
        {
            _route = await FindRouteAsync(server);
            (_routeFound, _misses) = (Stopwatch.GetTimestamp(), 0);
        }
        if (_route.Hops == 0) return new PingSample(await SendAsync(Internet, 128, IPStatus.Success), "인터넷 (1.1.1.1)");

        var time = _route.ReachesServer ? await SendAsync(server, 128, IPStatus.Success) : await SendAsync(server, _route.Hops, IPStatus.TtlExpired);
        _misses = time is null ? _misses + 1 : 0;
        return new PingSample(time, _route.ReachesServer ? "마비노기 서버" : $"마비노기 서버 경로 ({_route.Hops}번째 지점)");
    }

    private static async Task<Route> FindRouteAsync(IPAddress server)
    {
        if (await SendAsync(server, 128, IPStatus.Success) is not null) return new Route(server, 128, true);
        var answers = await Task.WhenAll(Enumerable.Range(1, MaxHops).Select(hops => SendAsync(server, hops, IPStatus.TtlExpired)));
        return new Route(server, Array.FindLastIndex(answers, a => a is not null) + 1, false);
    }

    private static async Task<double?> SendAsync(IPAddress address, int hops, IPStatus expected)
    {
        using var ping = new Ping();
        try
        {
            var watch = Stopwatch.StartNew();
            var reply = await ping.SendPingAsync(address, TimeoutMilliseconds, new byte[32], new PingOptions(hops, true))
                .ConfigureAwait(false); // 화면 스레드로 돌아오기를 기다리는 시간이 섞이지 않게 한다.
            return reply.Status == expected ? watch.Elapsed.TotalMilliseconds : null;
        }
        catch (PingException) { return null; } // 네트워크가 끊긴 동안
    }

    /// <summary>게임이 연결해 둔 곳 가운데 게임 서버. 웹(80, 443) 연결은 홈페이지나 이미지 서버라 뺀다.</summary>
    private static IPAddress? FindGameServer()
    {
        if (Game.FindWindow() is not { } game) return null;
        return Connections(game.ProcessId)
            .Where(c => c.Port is not (80 or 443) && !IPAddress.IsLoopback(c.Address))
            .OrderByDescending(c => c.Port) // 채널 서버(11020번대)가 채팅 같은 보조 서버(8002)보다 앞선다.
            .Select(c => c.Address).FirstOrDefault();
    }

    private static unsafe List<(IPAddress Address, int Port)> Connections(uint processId)
    {
        const int ipv4 = 2, ownerPidConnections = 4, rowSize = 24;
        var size = 0;
        GetExtendedTcpTable(null, ref size, 0, ipv4, ownerPidConnections, 0);
        var buffer = new byte[size + 4096]; // 그 사이 연결이 늘어날 수 있다.
        size = buffer.Length;
        var result = new List<(IPAddress, int)>();
        fixed (byte* table = buffer)
            if (GetExtendedTcpTable(table, ref size, 0, ipv4, ownerPidConnections, 0) != 0) return result;

        var count = BitConverter.ToInt32(buffer);
        for (var i = 0; i < count; i++)
        {
            var row = buffer.AsSpan(4 + i * rowSize, rowSize); // 상태, 로컬 주소, 로컬 포트, 원격 주소, 원격 포트, 프로세스
            if (BitConverter.ToUInt32(row) == 5 /* ESTABLISHED */ && BitConverter.ToUInt32(row[20..]) == processId)
                result.Add((new IPAddress(row.Slice(12, 4)), BinaryPrimitives.ReadUInt16BigEndian(row[16..])));
        }
        return result;
    }

    [LibraryImport("iphlpapi.dll")]
    private static unsafe partial uint GetExtendedTcpTable(byte* table, ref int size, int sorted, int family, int kind, uint reserved);
}
