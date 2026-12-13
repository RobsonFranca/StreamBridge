using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace StreamBridge.Desktop.Diagnostics;

internal enum DiagnosticEvent
{
    App_Started, App_Ready, App_Stopped, App_UnhandledError, App_StartupFailed, App_WebViewFailed,
    Bridge_Rejected, Bridge_RequestFailed, Bridge_SendFailed, Bridge_HandshakeFailed,
    JavaScript_Error, JavaScript_Rejection, JavaScript_ResourceFailed,
    Twitch_Connected, Twitch_Disconnected, Twitch_Failed,
    Kick_Connected, Kick_Disconnected, Kick_Failed,
    Player_ConnectionChanged, Player_Failed, Player_StorageFailed,
    Queue_SessionStarted, Queue_SessionEnded, Queue_StorageFailed, Queue_PlaybackFailed,
    Overlays_Started, Overlays_PortFailed, Overlays_Stopped, Overlays_Failed,
    WebUpdate_Checked, WebUpdate_Staged, WebUpdate_Applied, WebUpdate_Recovered, WebUpdate_Failed,
    DesktopUpdate_Checked, DesktopUpdate_Staged, DesktopUpdate_Applying, DesktopUpdate_Failed
}

internal sealed class DiagnosticLog : IDisposable
{
    private enum ErrorKind { None, Other, Io, Access, Json, Network, Cancelled, Com, InvalidData, Crypto }
    private const int Count = 5;
    private readonly int fileLimit;
    private readonly TimeSpan repeatInterval;
    private readonly Mutex mutex;
    private readonly Dictionary<(DiagnosticEvent, ErrorKind), DateTimeOffset> last = new();
    private static readonly HashSet<string> Events = Enum.GetNames<DiagnosticEvent>().ToHashSet(StringComparer.Ordinal);

    internal static DiagnosticLog? Current { get; set; }
    internal string Folder { get; }

    internal DiagnosticLog(string profile, int fileLimit = 5_000_000, TimeSpan? repeatInterval = null)
    {
        Folder = Path.Combine(profile, "logs");
        this.fileLimit = fileLimit;
        this.repeatInterval = repeatInterval ?? TimeSpan.FromSeconds(30);
        var pathId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            Path.GetFullPath(Folder).ToUpperInvariant())));
        mutex = new Mutex(false, "StreamBridge.Diagnostics." + pathId);
    }

    internal static void Record(DiagnosticEvent name, Exception? error = null) => Current?.Write(name, error);

    internal void Write(DiagnosticEvent name, Exception? error = null)
    {
        var kind = error switch
        {
            null => ErrorKind.None,
            UnauthorizedAccessException => ErrorKind.Access,
            InvalidDataException => ErrorKind.InvalidData,
            IOException => ErrorKind.Io,
            JsonException => ErrorKind.Json,
            HttpRequestException => ErrorKind.Network,
            OperationCanceledException => ErrorKind.Cancelled,
            System.Runtime.InteropServices.COMException => ErrorKind.Com,
            CryptographicException => ErrorKind.Crypto,
            _ => ErrorKind.Other
        };
        try
        {
            if (!Acquire(100)) return;
            try
            {
                var now = DateTimeOffset.UtcNow;
                if (last.TryGetValue((name, kind), out var previous) && now - previous < repeatInterval)
                    return;
                var line = Encoding.UTF8.GetBytes(Format(now, name, kind) + "\n");
                if (line.Length > fileLimit) return;
                Directory.CreateDirectory(Folder);
                if ((File.GetAttributes(Folder) & FileAttributes.ReparsePoint) != 0) return;
                for (var index = 0; index < Count; index++)
                    if (File.Exists(PathAt(index)) &&
                        (File.GetAttributes(PathAt(index)) & FileAttributes.ReparsePoint) != 0) return;
                if (File.Exists(PathAt(0)) && new FileInfo(PathAt(0)).Length + line.Length > fileLimit)
                {
                    File.Delete(PathAt(Count - 1));
                    for (var index = Count - 2; index >= 0; index--)
                        if (File.Exists(PathAt(index))) File.Move(PathAt(index), PathAt(index + 1));
                }
                using var stream = new FileStream(PathAt(0), FileMode.Append, FileAccess.Write, FileShare.Read);
                stream.Write(line);
                last[(name, kind)] = now;
            }
            finally { mutex.ReleaseMutex(); }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            // Diagnostics must never prevent the app from starting or handling an error.
        }
    }

    internal void Export(string path, string systemInfo)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            {
                using (var writer = new StreamWriter(zip.CreateEntry("diagnostico.json").Open()))
                    writer.Write(systemInfo);
                if (!Acquire(3000)) throw new IOException("Logs indisponíveis.");
                try
                {
                    if (Directory.Exists(Folder) && (File.GetAttributes(Folder) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Pasta de logs inválida.");
                    for (var index = 0; index < Count; index++)
                    {
                        var source = PathAt(index);
                        if (!File.Exists(source) || new FileInfo(source).Length > fileLimit ||
                            (File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0) continue;
                        using var writer = new StreamWriter(zip.CreateEntry($"logs/streambridge-{index}.log").Open());
                        foreach (var line in File.ReadLines(source))
                            if (IsSafe(line)) writer.WriteLine(line);
                    }
                }
                finally { mutex.ReleaseMutex(); }
            }
            File.Move(temp, path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private string PathAt(int index) => Path.Combine(Folder, $"streambridge-{index}.log");

    private bool Acquire(int milliseconds)
    {
        try { return mutex.WaitOne(milliseconds); }
        catch (AbandonedMutexException) { return true; }
    }

    private static string Format(DateTimeOffset time, DiagnosticEvent name, ErrorKind kind)
    {
        var code = name.ToString();
        var module = code.Split('_')[0];
        var level = kind != ErrorKind.None || code.EndsWith("Failed") ||
            name is DiagnosticEvent.App_UnhandledError or DiagnosticEvent.JavaScript_Error or DiagnosticEvent.JavaScript_Rejection
            ? "ERROR" : name == DiagnosticEvent.Bridge_Rejected ? "WARN" : "INFO";
        return $"{time.ToString("O", CultureInfo.InvariantCulture)}\t{level}\t{module}\t{code}\t{kind}";
    }

    private static bool IsSafe(string line)
    {
        if (line.Length > 200) return false;
        var parts = line.Split('\t');
        return parts.Length == 5 && Events.Contains(parts[3]) &&
            DateTimeOffset.TryParseExact(parts[0], "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) &&
            Enum.TryParse<DiagnosticEvent>(parts[3], out var code) &&
            Enum.TryParse<ErrorKind>(parts[4], out var kind) && Enum.IsDefined(kind) &&
            Format(time, code, kind) == line;
    }

    public void Dispose() => mutex.Dispose();
}
