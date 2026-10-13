using System.IO;
using System.Diagnostics;

namespace Launcher;

public sealed class IpcLog : IDisposable
{
    private readonly StreamWriter? writer;
    private readonly object sync = new();

    public IpcLog()
    {
        try
        {
            var directory = Path.Combine(AppDataPaths.DirectoryPath, "logs");
            Directory.CreateDirectory(directory);
            writer = new StreamWriter(Path.Combine(directory, $"ipc-{Environment.ProcessId}.log"), true) { AutoFlush = true };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Trace.TraceError($"File log initialization failed: {exception}");
        }
    }

    public void Write(string message)
    {
        lock (sync)
        {
            var line = $"{DateTimeOffset.Now:O} {message}";
            if (writer is null) { Trace.WriteLine(line); return; }
            try { writer.WriteLine(line); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            { Trace.TraceError($"File log write failed: {exception}; {line}"); }
        }
    }

    public void Dispose()
    {
        lock (sync)
        {
            try { writer?.Dispose(); }
            catch (IOException exception) { Trace.TraceError($"File log close failed: {exception}"); }
        }
    }
}
