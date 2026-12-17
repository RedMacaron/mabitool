using System.IO;

namespace MabiTool.Core;

/// <summary>데이터 폴더의 log.txt에 기록한다. 2MB가 넘으면 log.txt.old로 넘기고 새로 시작한다.</summary>
public static class Log
{
    private const long MaxBytes = 2_000_000;
    private static readonly Lock Gate = new();
    private static string? _previous;
    private static int _repeated;

    public static string FilePath => Path.Combine(Settings.DataDirectory, "log.txt");
    public static string OldFilePath => FilePath + ".old";

    /// <summary>도구를 켠 뒤 마지막으로 기록된 오류.</summary>
    public static (DateTime Time, string Message)? LastError { get; private set; }

    public static void Write(string message) => Append("정보", message);

    public static void Warn(string message) => Append("경고", message);

    /// <param name="action">무엇을 하다가 실패했는지.</param>
    public static void Error(string action, Exception exception)
    {
        LastError = (DateTime.Now, $"{action}: {exception.Message}");
        Append("오류", $"{action}: {exception}");
    }

    private static void Append(string level, string message)
    {
        lock (Gate)
        {
            var entry = $"[{level}] {message}";
            if (entry == _previous) // 같은 오류가 되풀이될 때 로그가 그것만으로 가득 차지 않게 한다.
            {
                _repeated++;
                return;
            }
            var lines = _repeated > 0 ? Line($"(바로 위 내용이 {_repeated}번 더 반복됨)") + Line(entry) : Line(entry);
            (_previous, _repeated) = (entry, 0);
            try
            {
                if (File.Exists(FilePath) && new FileInfo(FilePath).Length > MaxBytes) File.Move(FilePath, OldFilePath, true);
                File.AppendAllText(FilePath, lines);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // 기록하지 못해도 하던 일은 계속한다.
        }
    }

    private static string Line(string text) => $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {text}{Environment.NewLine}";
}
