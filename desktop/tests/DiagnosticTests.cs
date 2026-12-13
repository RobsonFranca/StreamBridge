using System.IO.Compression;
using StreamBridge.Desktop.Diagnostics;

internal static class DiagnosticTests
{
    internal static void Run()
    {
        var profile = Path.Combine(Path.GetTempPath(), "streambridge-diagnostics-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var log = new DiagnosticLog(profile))
            {
                const string sensitive = "token=example-secret; Cookie=example-cookie; private-key=example-key";
                log.Write(DiagnosticEvent.App_Started);
                for (var i = 0; i < 20; i++)
                    log.Write(DiagnosticEvent.Bridge_RequestFailed, new IOException(sensitive));
                var file = Path.Combine(log.Folder, "streambridge-0.log");
                var lines = File.ReadAllLines(file);
                Expect(lines.Length == 2, "Suppress repetitive failures");
                Expect(lines[1].Contains("\tERROR\tBridge\tBridge_RequestFailed\tIo"),
                    "Record a categorized failure without its message");
                Expect(!File.ReadAllText(file).Contains(sensitive), "Keep exception data out of logs");

                File.AppendAllText(file, sensitive + Environment.NewLine);
                File.WriteAllText(Path.Combine(log.Folder, "private-key.pem"), sensitive);
                var archive = Path.Combine(profile, "diagnostico.zip");
                log.Export(archive, """{"desktop":"0.1.0-beta.1"}""");
                using var zip = ZipFile.OpenRead(archive);
                Expect(zip.Entries.Count == 2 && zip.GetEntry("diagnostico.json") is not null, "Export only the snapshot and managed logs");
                using var export = new StreamReader(zip.GetEntry("logs/streambridge-0.log")!.Open());
                var exported = export.ReadToEnd();
                Expect(exported.Contains("App_Started") && !exported.Contains(sensitive), "Export drops injected text");
            }

            var rotation = Path.Combine(profile, "rotation");
            using (var log = new DiagnosticLog(rotation, fileLimit: 240, repeatInterval: TimeSpan.Zero))
            {
                for (var i = 0; i < 60; i++) log.Write(DiagnosticEvent.JavaScript_Rejection);
                log.Write(DiagnosticEvent.App_Stopped);
                var files = new DirectoryInfo(log.Folder).EnumerateFiles("streambridge-*.log").ToArray();
                Expect(files.Length == 5 && files.Sum(file => file.Length) <= 1200, "Rotation caps count and size");
                Expect(File.ReadAllText(Path.Combine(log.Folder, "streambridge-0.log")).Contains("App_Stopped"),
                    "Keep the latest entries after rotation");
            }
            Console.WriteLine("Diagnostics passed: generation, error categories, deduplication, rotation and sanitized ZIP export.");
        }
        finally { Directory.Delete(profile, recursive: true); }
    }

    private static void Expect(bool condition, string test)
    {
        if (!condition) throw new InvalidOperationException(test);
    }
}
