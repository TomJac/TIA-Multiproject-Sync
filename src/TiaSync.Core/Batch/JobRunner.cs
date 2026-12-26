using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TiaSync.Core.Batch;

/// <summary>Ein Aufruf des Exporters für ein Projekt.</summary>
public sealed class Job
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public List<string> Arguments { get; set; } = new();
    public string LogFile { get; set; } = "";
    /// <summary>Wird nach erfolgreichem Lauf (Exitcode 0) ausgeführt, z. B. Standvermerk schreiben.</summary>
    public Action? OnSuccess { get; set; }
}

public sealed class JobResult
{
    public string Name { get; set; } = "";
    public int ExitCode { get; set; }
    public TimeSpan Duration { get; set; }
    public string LogFile { get; set; } = "";
    /// <summary>Letzte Zeilen der Ausgabe, für die Fehlermeldung.</summary>
    public List<string> Tail { get; set; } = new();
    public bool Ok => ExitCode == 0;
    /// <summary>Vom Benutzer abgebrochen (vor dem Start oder durch Beenden des Prozesses).</summary>
    public bool Canceled { get; set; }
}

/// <summary>Startet einen Prozess und liefert dessen Ausgabe zeilenweise. Austauschbar für Tests.</summary>
public interface IProcessLauncher
{
    int Run(string fileName, IReadOnlyList<string> arguments, Action<string> onLine, CancellationToken ct);
}

public sealed class ProcessLauncher : IProcessLauncher
{
    public int Run(string fileName, IReadOnlyList<string> arguments, Action<string> onLine, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = string.Join(" ", arguments.Select(Quote)),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) => { if (e.Data != null) onLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) onLine(e.Data); };
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        using (ct.Register(() => KillTree(p)))
            p.WaitForExit();
        return p.ExitCode;
    }

    /// <summary>Beendet den Exporter samt der von ihm gestarteten TIA-Portal-Instanz.</summary>
    private static void KillTree(Process p)
    {
        try
        {
            if (p.HasExited) return;
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                using var kill = Process.Start(new ProcessStartInfo("taskkill", $"/PID {p.Id} /T /F")
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
                kill?.WaitForExit(15000);
            }
            if (!p.HasExited) p.Kill();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    /// <summary>Quoting nach den Regeln von CommandLineToArgvW.</summary>
    public static string Quote(string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return arg;
        var sb = new StringBuilder("\"");
        var backslashes = 0;
        foreach (var c in arg)
        {
            if (c == '\\') { backslashes++; continue; }
            if (c == '"') { sb.Append('\\', backslashes * 2 + 1); sb.Append('"'); }
            else { sb.Append('\\', backslashes); sb.Append(c); }
            backslashes = 0;
        }
        sb.Append('\\', backslashes * 2);
        sb.Append('"');
        return sb.ToString();
    }
}

/// <summary>Führt Exporter-Aufrufe parallel aus, höchstens <c>parallel</c> gleichzeitig.</summary>
public sealed class JobRunner
{
    private readonly string _exe;
    private readonly int _parallel;
    private readonly IProcessLauncher _launcher;
    private readonly Action<string> _status;
    private readonly object _lock = new();

    public JobRunner(string exe, int parallel, Action<string> status, IProcessLauncher? launcher = null)
    {
        _exe = exe;
        _parallel = Math.Max(1, parallel);
        _status = status;
        _launcher = launcher ?? new ProcessLauncher();
    }

    public List<JobResult> RunAll(IReadOnlyList<Job> jobs, CancellationToken ct = default)
    {
        var results = new JobResult[jobs.Count];
        var done = 0;
        using var gate = new SemaphoreSlim(_parallel);
        var tasks = jobs.Select((job, index) => Task.Run(() =>
        {
            try { gate.Wait(ct); }
            catch (OperationCanceledException)
            {
                results[index] = new JobResult { Name = job.Name, ExitCode = -3, Canceled = true, LogFile = job.LogFile, Tail = { "abgebrochen" } };
                return;
            }
            try
            {
                if (ct.IsCancellationRequested)
                {
                    results[index] = new JobResult { Name = job.Name, ExitCode = -3, Canceled = true, LogFile = job.LogFile, Tail = { "abgebrochen" } };
                    return;
                }
                Status($"start  {job.Name}: {job.Description}");
                var r = RunOne(job, ct);
                results[index] = r;
                var n = Interlocked.Increment(ref done);
                Status(r.Canceled ? $"abgebrochen {job.Name}  ({n}/{jobs.Count})" : r.Ok
                    ? $"fertig {job.Name} in {Format(r.Duration)}  ({n}/{jobs.Count})"
                    : $"FEHLER {job.Name} (Code {r.ExitCode}) nach {Format(r.Duration)}  ({n}/{jobs.Count}), Protokoll: {r.LogFile}");
            }
            finally { gate.Release(); }
        })).ToArray();
        Task.WaitAll(tasks);
        return results.ToList();
    }

    private JobResult RunOne(Job job, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var tail = new Queue<string>();
        var dir = Path.GetDirectoryName(job.LogFile);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir!);
        int code;
        using (var log = new StreamWriter(job.LogFile, append: false, new UTF8Encoding(false)) { AutoFlush = true })
        {
            log.WriteLine($"# {DateTime.Now:yyyy-MM-dd HH:mm:ss}  {_exe} {string.Join(" ", job.Arguments.Select(ProcessLauncher.Quote))}");
            try
            {
                code = _launcher.Run(_exe, job.Arguments, line =>
                {
                    lock (log) log.WriteLine(line);
                    lock (tail) { tail.Enqueue(line); if (tail.Count > 15) tail.Dequeue(); }
                }, ct);
            }
            catch (Exception ex)
            {
                log.WriteLine("Start fehlgeschlagen: " + ex.Message);
                lock (tail) tail.Enqueue("Start fehlgeschlagen: " + ex.Message);
                code = -1;
            }
            log.WriteLine($"# Exitcode {code}, Dauer {sw.Elapsed}");
        }

        var canceled = ct.IsCancellationRequested && code != 0;
        if (canceled) code = -3;
        if (code == 0)
        {
            try { job.OnSuccess?.Invoke(); }
            catch (Exception ex) { lock (tail) tail.Enqueue("Nacharbeit fehlgeschlagen: " + ex.Message); code = -2; }
        }
        return new JobResult { Name = job.Name, ExitCode = code, Canceled = canceled, Duration = sw.Elapsed, LogFile = job.LogFile, Tail = tail.ToList() };
    }

    private void Status(string text)
    {
        lock (_lock) _status($"[{DateTime.Now:HH:mm:ss}] {text}");
    }

    public static string Format(TimeSpan t) => t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min {t.Seconds:00} s" : $"{t.TotalSeconds:F0} s";
}
