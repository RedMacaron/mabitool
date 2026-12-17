using System.IO;
using System.Text.Json;
using MabiTool.Core;

namespace MabiTool.Priority;

public enum PriorityState { Off, Waiting, Active }

/// <param name="Total">실행 중인 프로세스 수.</param>
/// <param name="Lowered">그중 이 기능이 낮춘 수.</param>
/// <param name="Path">실행 파일. 실행 중이 아니면 null.</param>
public sealed record PriorityProgram(string Name, int Total, int Lowered, bool Excluded, string? Path);

/// <summary>
/// 마비노기가 실행 중인 동안 다른 프로그램의 우선순위를 '보통 미만'으로 낮추고, 끝나면 되돌린다.
/// 게임과 Nexon 프로그램, Windows 구성 요소, 이 도구는 건드리지 않는다.
/// </summary>
public sealed class PriorityService : IDisposable
{
    private sealed record Entry(uint Id, long Started, PriorityClass Original, string Name);

    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(3);
    private static readonly string WindowsDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\";

    private readonly Settings _settings;
    private readonly Func<bool> _isGameRunning;
    private readonly Func<ProcessInfo, bool> _scope;
    private readonly AutoResetEvent _wake = new(false);
    private readonly Lock _lock = new();
    private readonly Dictionary<uint, Entry> _lowered = [];
    private readonly Thread _thread;
    private volatile bool _disposed;

    /// <summary>도구가 강제 종료되어도 다음 실행 때 되돌릴 수 있도록 낮춘 목록을 적어 둔다.</summary>
    private static string JournalPath => Path.Combine(Settings.DataDirectory, "priority.json");

    public PriorityState State { get; private set; }
    public int LoweredPrograms { get; private set; }

    /// <param name="scope">시험할 때 대상을 제한한다.</param>
    public PriorityService(Settings settings, Func<bool>? isGameRunning = null, Func<ProcessInfo, bool>? scope = null)
    {
        (_settings, _isGameRunning, _scope) = (settings, isGameRunning ?? (() => Game.IsRunning), scope ?? (_ => true));
        _thread = new Thread(Supervise) { IsBackground = true, Name = "Priority supervisor" };
        _thread.Start();
    }

    /// <summary>설정 변경을 바로 반영한다.</summary>
    public void Refresh() => _wake.Set();

    private void Supervise()
    {
        Guard(() => { LoadJournal(); RestoreAll(); });
        while (!_disposed)
        {
            if (!_settings.PriorityEnabled)
            {
                Guard(RestoreAll);
                Report(PriorityState.Off);
                _wake.WaitOne();
                continue;
            }
            Guard(() =>
            {
                var running = _isGameRunning();
                if (running) Lower();
                else RestoreAll();
                Report(running ? PriorityState.Active : PriorityState.Waiting);
            });
            _wake.WaitOne(Interval);
        }
        Guard(RestoreAll);
    }

    private void Report(PriorityState state)
    {
        if (state == State) return;
        State = state;
        Log.Write(state switch
        {
            PriorityState.Active => $"우선순위: 프로그램 {LoweredPrograms}개 낮춤",
            PriorityState.Waiting => "우선순위: 마비노기 대기 중",
            _ => "우선순위: 끔",
        });
    }

    private static void Guard(Action action)
    {
        try { action(); }
        catch (Exception e) { Log.Error("우선순위 조절", e); }
    }

    private void Lower()
    {
        lock (_lock)
        {
            var changed = false;
            var processes = ProcessTable.Snapshot();
            foreach (var process in processes)
            {
                var eligible = IsEligible(process) && !IsExcluded(process.Name);
                if (Find(process) is { } known)
                {
                    if (!eligible)
                    {
                        Restore(known);
                        _lowered.Remove(process.Id);
                        changed = true;
                    }
                    else if (process.Priority is PriorityClass.Normal or PriorityClass.AboveNormal)
                        ProcessTable.SetPriority(process.Id, PriorityClass.BelowNormal); // 프로그램이 스스로 다시 올린 경우
                    continue;
                }

                // 낮춘 프로그램이 새로 실행한 프로세스는 낮은 우선순위를 물려받는다. 되돌릴 수 있게 함께 기록한다.
                var inherited = process.Priority == PriorityClass.BelowNormal
                    && _lowered.TryGetValue(process.ParentId, out var parent) && process.Started >= parent.Started;
                if (!eligible)
                {
                    // 게임이나 제외한 프로그램이 낮은 채로 시작했으면 바로 올린다.
                    if (inherited && _scope(process)) ProcessTable.SetPriority(process.Id, PriorityClass.Normal);
                }
                else if (inherited || (process.Priority is PriorityClass.Normal or PriorityClass.AboveNormal
                    && ProcessTable.SetPriority(process.Id, PriorityClass.BelowNormal)))
                {
                    _lowered[process.Id] = new Entry(process.Id, process.Started, inherited ? PriorityClass.Normal : process.Priority, process.Name);
                    changed = true;
                }
            }
            LoweredPrograms = processes.Where(p => Find(p) is not null).Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            if (changed) File.WriteAllText(JournalPath, JsonSerializer.Serialize(_lowered.Values));
        }
    }

    private void RestoreAll()
    {
        lock (_lock)
        {
            if (_lowered.Count == 0) return;
            // 마지막 확인 뒤에 낮은 우선순위를 물려받고 시작한 프로세스도 찾아 되돌린다.
            foreach (var process in ProcessTable.Snapshot())
                if (Find(process) is null && process.Priority == PriorityClass.BelowNormal && _scope(process)
                    && _lowered.TryGetValue(process.ParentId, out var parent) && process.Started >= parent.Started)
                    _lowered[process.Id] = new Entry(process.Id, process.Started, PriorityClass.Normal, process.Name);
            foreach (var entry in _lowered.Values) Restore(entry);
            _lowered.Clear();
            LoweredPrograms = 0;
            File.Delete(JournalPath);
        }
    }

    /// <summary>그 사이 우선순위가 바뀌었거나 번호가 재사용됐으면 건드리지 않는다.</summary>
    private static void Restore(Entry entry)
    {
        if (ProcessTable.Query(entry.Id) is { Priority: PriorityClass.BelowNormal } process && process.Started == entry.Started)
            ProcessTable.SetPriority(entry.Id, entry.Original);
    }

    private void LoadJournal()
    {
        if (!File.Exists(JournalPath)) return;
        lock (_lock)
        {
            try
            {
                foreach (var entry in JsonSerializer.Deserialize<Entry[]>(File.ReadAllText(JournalPath)) ?? []) _lowered[entry.Id] = entry;
            }
            catch (JsonException) { File.Delete(JournalPath); }
        }
    }

    private Entry? Find(ProcessInfo process) =>
        _lowered.TryGetValue(process.Id, out var entry) && entry.Started == process.Started ? entry : null;

    private bool IsEligible(ProcessInfo process) =>
        process.Id != Environment.ProcessId
        && !process.Path.StartsWith(WindowsDirectory, StringComparison.OrdinalIgnoreCase)
        && !process.Path.Contains(@"\Nexon\", StringComparison.OrdinalIgnoreCase)
        && !process.Path.StartsWith(_settings.GameDirectory.TrimEnd('\\') + @"\", StringComparison.OrdinalIgnoreCase)
        && _scope(process);

    private bool IsExcluded(string name) => _settings.PriorityExclusions.Contains(name, StringComparer.OrdinalIgnoreCase);

    public void SetExcluded(bool excluded, params string[] names)
    {
        // 감시 스레드가 읽는 중일 수 있으므로 목록을 고치지 않고 새로 만든다.
        var others = _settings.PriorityExclusions.Except(names, StringComparer.OrdinalIgnoreCase);
        _settings.PriorityExclusions = excluded ? [.. others, .. names] : [.. others];
        _settings.Save();
        Refresh();
    }

    /// <summary>실행 중인 대상 프로그램과, 꺼져 있더라도 제외해 둔 프로그램.</summary>
    public IReadOnlyList<PriorityProgram> ListPrograms()
    {
        lock (_lock)
        {
            var running = ProcessTable.Snapshot().Where(IsEligible)
                .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => new PriorityProgram(g.Key, g.Count(), g.Count(p => Find(p) is not null), IsExcluded(g.Key), g.First().Path)).ToList();
            var missing = _settings.PriorityExclusions
                .Where(n => !running.Any(p => p.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))
                .Select(n => new PriorityProgram(n, 0, 0, true, null));
            return [.. running.Concat(missing).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _wake.Set();
        _thread.Join();
    }
}
