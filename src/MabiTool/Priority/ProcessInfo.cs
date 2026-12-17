using System.Runtime.InteropServices;

namespace MabiTool.Priority;

public enum PriorityClass : uint
{
    Normal = 0x20,
    BelowNormal = 0x4000,
    AboveNormal = 0x8000,
}

/// <param name="Started">시작 시각(FILETIME). 프로세스 번호는 재사용되므로 함께 비교한다.</param>
public readonly record struct ProcessInfo(uint Id, uint ParentId, string Path, long Started, PriorityClass Priority)
{
    public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
}

/// <summary>프로세스 목록과 우선순위. 메모리 접근 권한은 요청하지 않는다.</summary>
internal static unsafe partial class ProcessTable
{
    private const uint QueryLimited = 0x1000, SetInformation = 0x0200;

    /// <summary>지금 로그인한 사용자 세션에서 정보를 볼 수 있는 프로세스.</summary>
    public static List<ProcessInfo> Snapshot()
    {
        var result = new List<ProcessInfo>();
        ProcessIdToSessionId((uint)Environment.ProcessId, out var ownSession);
        var snapshot = CreateToolhelp32Snapshot(2 /* TH32CS_SNAPPROCESS */, 0);
        if (snapshot == -1) return result;
        try
        {
            var entry = new ProcessEntry { Size = (uint)sizeof(ProcessEntry) };
            for (var more = Process32First(snapshot, ref entry); more != 0; more = Process32Next(snapshot, ref entry))
                if (ProcessIdToSessionId(entry.Id, out var session) != 0 && session == ownSession
                    && Query(entry.Id, entry.ParentId) is { } info) result.Add(info);
        }
        finally { CloseHandle(snapshot); }
        return result;
    }

    public static ProcessInfo? Query(uint id, uint parentId = 0)
    {
        var handle = OpenProcess(QueryLimited, 0, id);
        if (handle == 0) return null;
        try
        {
            var buffer = stackalloc char[1024];
            var length = 1024u;
            var priority = GetPriorityClass(handle);
            return priority != 0 && QueryFullProcessImageName(handle, 0, buffer, ref length) != 0
                && GetProcessTimes(handle, out var started, out _, out _, out _) != 0
                ? new ProcessInfo(id, parentId, new string(buffer, 0, (int)length), started, (PriorityClass)priority) : null;
        }
        finally { CloseHandle(handle); }
    }

    /// <returns>권한이 없거나 이미 끝난 프로세스면 false.</returns>
    public static bool SetPriority(uint id, PriorityClass priority)
    {
        var handle = OpenProcess(QueryLimited | SetInformation, 0, id);
        if (handle == 0) return false;
        try { return SetPriorityClass(handle, (uint)priority) != 0; }
        finally { CloseHandle(handle); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessEntry
    {
        public uint Size, Usage, Id;
        public nint HeapId;
        public uint ModuleId, Threads, ParentId;
        public int BasePriority;
        public uint Flags;
        public fixed char File[260];
    }

    [LibraryImport("kernel32.dll")] private static partial nint CreateToolhelp32Snapshot(uint flags, uint id);
    [LibraryImport("kernel32.dll", EntryPoint = "Process32FirstW")] private static partial int Process32First(nint snapshot, ref ProcessEntry entry);
    [LibraryImport("kernel32.dll", EntryPoint = "Process32NextW")] private static partial int Process32Next(nint snapshot, ref ProcessEntry entry);
    [LibraryImport("kernel32.dll")] private static partial int ProcessIdToSessionId(uint id, out uint session);
    [LibraryImport("kernel32.dll")] private static partial nint OpenProcess(uint access, int inherit, uint id);
    [LibraryImport("kernel32.dll")] private static partial uint GetPriorityClass(nint process);
    [LibraryImport("kernel32.dll")] private static partial int SetPriorityClass(nint process, uint priority);
    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW")]
    private static partial int QueryFullProcessImageName(nint process, uint flags, char* name, ref uint length);
    [LibraryImport("kernel32.dll")]
    private static partial int GetProcessTimes(nint process, out long created, out long exited, out long kernel, out long user);
    [LibraryImport("kernel32.dll")] private static partial int CloseHandle(nint handle);
}
