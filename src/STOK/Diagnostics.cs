using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace STOK;

// Keep support reports separate from raw launcher.log and game chat.
// Only controlled events and error codes are recorded; no exception messages or arguments.
internal static class Diagnostics
{
    private static readonly Queue<string> Lines = new();
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "STOK");
    private static readonly string Log = Path.Combine(Folder, "diagnostics.log");
    private const int Limit = 1750;
    private static bool persistent;

    public static void Start()
    {
        persistent = true;
        try
        {
            Directory.CreateDirectory(Folder);
            if (File.Exists(Log) && new FileInfo(Log).Length <= 131072)
                foreach (var line in File.ReadLines(Log).TakeLast(100))
                    Lines.Enqueue(line);
            File.WriteAllLines(Log, Lines);
        }
        catch (Exception) { persistent = false; }
        Write($"STOK {typeof(Diagnostics).Assembly.GetName().Version!.ToString(3)} | Windows {Environment.OSVersion.Version} | .NET {Environment.Version}");
    }

    public static void Write(string text)
    {
        lock (Lines)
        {
            var line = $"{DateTime.Now:MM-dd HH:mm:ss} {text}";
            Lines.Enqueue(line);
            if (Lines.Count > 150) Lines.Dequeue();
            if (!persistent) return;
            try
            {
                if (File.Exists(Log) && new FileInfo(Log).Length > 65536)
                    File.WriteAllLines(Log, Lines);
                else File.AppendAllText(Log, line + Environment.NewLine);
            }
            catch (Exception) { persistent = false; }
        }
    }

    public static string FileLabel(string path)
    {
        string name = Path.GetFileName(path);
        return Regex.IsMatch(name, @"\A[\w .+()\[\]-]{1,120}\.(jar|zip|mrpack)\z",
            RegexOptions.IgnoreCase) ? name : "файл сборки";
    }

    public static void Error(string step, Exception error)
    {
        var details = new StringBuilder("Ошибка · " + step);
        for (Exception? ex = error; ex != null && details.Length < 380; ex = ex.InnerException)
        {
            details.Append($" | {ex.GetType().Name} 0x{ex.HResult:X8}");
            if (ex is HttpRequestException http && http.StatusCode is { } code)
                details.Append($" HTTP {(int)code}");
            if (ex is SocketException socket) details.Append($" {socket.SocketErrorCode}");
            if (ex is OperationCanceledException) details.Append(" отмена или тайм-аут");
            if (ex.Message.StartsWith("Не совпадает контрольная сумма", StringComparison.Ordinal))
                details.Append(" несовпадение хеша");
            var method = new StackTrace(ex, false).GetFrame(0)?.GetMethod();
            if (method != null) details.Append($" {method.DeclaringType?.Name}.{method.Name}");
        }
        Write(details.ToString());
    }

    public static string Snapshot()
    {
        lock (Lines)
        {
            string header = $"STOK {typeof(Diagnostics).Assembly.GetName().Version!.ToString(3)} | Windows {Environment.OSVersion.Version}\n";
            var selected = new Stack<string>();
            int length = header.Length;
            foreach (var line in Lines.Reverse())
            {
                if (length + line.Length + 1 > Limit) break;
                selected.Push(line);
                length += line.Length + 1;
            }
            return header + string.Join("\n", selected);
        }
    }
}
