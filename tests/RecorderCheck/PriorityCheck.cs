using System.Diagnostics;
using System.IO;
using MabiTool.Core;
using MabiTool.Priority;

/// <summary>직접 띄운 자식 프로세스만 대상으로 우선순위를 낮추고 되돌리는지 확인한다. 다른 프로그램은 건드리지 않는다.</summary>
internal static class PriorityCheck
{
    private static int _failures;

    /// <summary>표준 입력으로 spawn을 받으면 자식을 하나 띄우고 번호를 알려 준다. 입력이 닫히면 끝난다.</summary>
    public static int Child()
    {
        var children = new List<Process>();
        while (Console.ReadLine() is { } line)
            if (line == "spawn")
            {
                children.Add(Start(Environment.ProcessPath!));
                Console.WriteLine(children[^1].Id);
            }
        foreach (var child in children) child.StandardInput.Close();
        return 0;
    }

    private static Process Start(string path) => Process.Start(new ProcessStartInfo(path, "priority-child")
    {
        RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
    })!;

    public static int Run(string directory)
    {
        Environment.SetEnvironmentVariable("MABITOOL_DATA", Path.Combine(directory, "data"));
        var journal = Path.Combine(directory, "data", "priority.json");
        // Nexon 폴더에 있는 프로그램은 건드리지 않는지 보기 위한 복사본
        var nexon = Path.Combine(directory, "Nexon", "app");
        Directory.CreateDirectory(nexon);
        foreach (var file in Directory.GetFiles(AppContext.BaseDirectory)) File.Copy(file, Path.Combine(nexon, Path.GetFileName(file)), true);

        // 셸이 낮은 우선순위로 돌고 있으면 자식이 물려받으므로 맞춰 둔다.
        using (var self = Process.GetCurrentProcess()) self.PriorityClass = ProcessPriorityClass.Normal;
        var own = Environment.ProcessPath!;
        var processes = new List<Process> { Start(own), Start(own), Start(Path.Combine(nexon, Path.GetFileName(own))) };
        var (normal, idle, game) = (processes[0], processes[1], processes[2]);
        idle.PriorityClass = ProcessPriorityClass.Idle;

        var settings = new Settings { PriorityEnabled = true };
        var running = false;
        bool Scope(ProcessInfo p) => p.Id != Environment.ProcessId && p.Name == Path.GetFileNameWithoutExtension(own);
        try
        {
            var service = new PriorityService(settings, () => running, Scope);
            Wait(() => service.State == PriorityState.Waiting);
            Check("게임이 꺼져 있으면 그대로", normal, ProcessPriorityClass.Normal);

            running = true;
            service.Refresh();
            Wait(() => service.State == PriorityState.Active);
            Check("게임이 켜지면 낮춤", normal, ProcessPriorityClass.BelowNormal);
            Check("원래 낮던 것은 그대로", idle, ProcessPriorityClass.Idle);
            Check("Nexon 폴더는 그대로", game, ProcessPriorityClass.Normal);

            using var tracked = Spawn(normal);
            Check("물려받은 자식", tracked, ProcessPriorityClass.BelowNormal);
            service.Refresh();
            Thread.Sleep(500);
            using var late = Spawn(normal);
            running = false;
            service.Refresh();
            Wait(() => service.State == PriorityState.Waiting);
            Check("게임이 끝나면 복구", normal, ProcessPriorityClass.Normal);
            Check("자식도 복구", tracked, ProcessPriorityClass.Normal);
            Check("방금 생긴 자식도 복구", late, ProcessPriorityClass.Normal);

            running = true;
            service.Refresh();
            Wait(() => service.State == PriorityState.Active);
            Check("다시 낮춤", normal, ProcessPriorityClass.BelowNormal);
            service.SetExcluded(true, Path.GetFileNameWithoutExtension(own));
            Thread.Sleep(500);
            Check("제외하면 바로 복구", normal, ProcessPriorityClass.Normal);
            service.SetExcluded(false, Path.GetFileNameWithoutExtension(own));
            Thread.Sleep(500);
            Check("제외를 풀면 다시 낮춤", normal, ProcessPriorityClass.BelowNormal);

            var saved = File.ReadAllText(journal);
            settings.PriorityEnabled = false;
            service.Refresh();
            Wait(() => service.State == PriorityState.Off);
            Check("기능을 끄면 복구", normal, ProcessPriorityClass.Normal);
            settings.PriorityEnabled = true;
            service.Refresh();
            Wait(() => service.State == PriorityState.Active);
            service.Dispose();
            Check("도구를 종료하면 복구", normal, ProcessPriorityClass.Normal);

            // 강제 종료된 상황: 낮아진 채로 목록 파일만 남아 있다.
            normal.PriorityClass = ProcessPriorityClass.BelowNormal;
            File.WriteAllText(journal, saved);
            settings.PriorityEnabled = false;
            using (new PriorityService(settings, () => false, Scope)) Wait(() => !File.Exists(journal));
            Check("강제 종료 뒤 다시 켜면 복구", normal, ProcessPriorityClass.Normal);
        }
        finally
        {
            foreach (var process in processes) process.StandardInput.Close();
        }
        Console.WriteLine(_failures == 0 ? "PASS" : $"FAIL {_failures}");
        return _failures == 0 ? 0 : 1;
    }

    private static Process Spawn(Process parent)
    {
        parent.StandardInput.WriteLine("spawn");
        return Process.GetProcessById(int.Parse(parent.StandardOutput.ReadLine()!));
    }

    private static void Wait(Func<bool> condition)
    {
        if (!SpinWait.SpinUntil(condition, 5000)) throw new TimeoutException();
    }

    private static void Check(string name, Process process, ProcessPriorityClass expected)
    {
        process.Refresh();
        var ok = process.PriorityClass == expected;
        if (!ok) _failures++;
        Console.WriteLine($"{(ok ? "OK  " : "FAIL")} {name}: {process.PriorityClass}");
    }
}
