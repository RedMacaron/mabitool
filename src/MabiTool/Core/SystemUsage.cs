using System.Runtime.InteropServices;

namespace MabiTool.Core;

/// <summary>PC 전체의 CPU와 메모리 사용량.</summary>
public sealed partial class SystemUsage
{
    private long _idle, _total;

    /// <summary>지난번 호출 뒤의 평균 CPU 사용률(0~100). 처음에는 null.</summary>
    public int? Cpu()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return null;
        var total = kernel + user; // kernel에는 idle이 들어 있다.
        var (idleSpan, totalSpan, first) = (idle - _idle, total - _total, _total == 0);
        (_idle, _total) = (idle, total);
        return first || totalSpan <= 0 ? null : (int)Math.Clamp(Math.Round(100.0 * (totalSpan - idleSpan) / totalSpan), 0, 100);
    }

    /// <returns>쓰는 중인 메모리와 전체 메모리(바이트).</returns>
    public static (ulong Used, ulong Total) Memory()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref status) ? (status.TotalPhysical - status.AvailablePhysical, status.TotalPhysical) : (0, 0);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtended;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemTimes(out long idle, out long kernel, out long user);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
