using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using NexusRelay;

// Only this disposable WinExe is launched: no Chrome process, profile or user window is used. Its state files live
// next to it, in a folder the test publishes it to for this run alone. Every step waits for an observed event, under a
// deadline far above any machine load, never for a fixed time.
internal static partial class Program
{
    private const int DeadlineS = 60;

    public static int Main(string[] args)
    {
        string folder = AppContext.BaseDirectory;
        string ready = Path.Join(folder, "parent-ready.json");
        string child = Path.Join(folder, "child.json");
        try
        {
            if (args.SequenceEqual(new[] { "--test" }))
            {
                RunLifetimeTest(folder, broker: false); // The oracle must catch even ShellExecute=true inheriting.
                return RunLifetimeTest(folder, broker: true);
            }
            if (args.FirstOrDefault() == "--payload")
            {
                Write(child, new { pid = Environment.ProcessId, in_job = InJob() });
                string heartbeat = Path.Join(folder, "heartbeat");
                var timer = Stopwatch.StartNew();
                while (!File.Exists(Path.Join(folder, "child.stop")) && timer.Elapsed.TotalSeconds < 4 * DeadlineS)
                {
                    try { File.WriteAllText(heartbeat, timer.ElapsedTicks.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
                    catch (IOException) { /* The test reads the heartbeat concurrently: a sharing violation only skips one beat. */ }
                    Thread.Sleep(50);
                }
                return 0;
            }
            if (args.SequenceEqual(new[] { "--caller" }) || args.SequenceEqual(new[] { "--caller-direct" }))
            {
                var timer = Stopwatch.StartNew();
                while (!File.Exists(Path.Join(folder, "caller.gate")) && timer.Elapsed.TotalSeconds < DeadlineS) Thread.Sleep(10);
                if (!File.Exists(Path.Join(folder, "caller.gate"))) return 2;
                bool inJob = InJob();
                Func<ProcessStartInfo, bool>? direct = args[0] == "--caller-direct" ? info =>
                {
                    info.UseShellExecute = true;
                    using var process = Process.Start(info);
                    return process is not null;
                } : null;
                bool started = false; if (direct is not null) { var launch = new ProcessStartInfo(Environment.ProcessPath!); launch.ArgumentList.Add("--payload"); started = direct(launch); } else DetachedProcess.Start(Environment.ProcessPath!, ["--payload"], () => started = true, show: 0);
                Write(ready, new { pid = Environment.ProcessId, in_job = inJob, started });
                Thread.Sleep(4 * DeadlineS * 1000); // The test closes this fixture's job to prove caller death is harmless.
                return 0;
            }
            return 3;
        }
        catch (Exception error)
        {
            // Boundary: the fixture reports any failure to the test through its ready file.
            Write(ready, new { error = error.ToString() });
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static void Write(string path, object value)
    {
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(value));
        File.Move(path + ".tmp", path, true);
    }
    private static bool InJob()
    {
        using var process = Process.GetCurrentProcess();
        if (!IsProcessInJob(process.Handle, 0, out bool inJob)) throw new System.ComponentModel.Win32Exception();
        return inJob;
    }

    private static int RunLifetimeTest(string folder, bool broker)
    {
        string[] files = ["caller.gate", "parent-ready.json", "child.json", "heartbeat", "child.stop"];
        foreach (string file in files) File.Delete(Path.Join(folder, file));
        nint job = CreateJobObjectW(0, null);
        if (job == 0) throw new System.ComponentModel.Win32Exception();
        Process? child = null; bool callerStarted = false;
        using var caller = new Process { StartInfo = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true } };
        caller.StartInfo.ArgumentList.Add(broker ? "--caller" : "--caller-direct");
        try
        {
            var info = new ExtendedLimits { Basic = new() { LimitFlags = 0x2000 /* KILL_ON_JOB_CLOSE */ } };
            if (!SetInformationJobObject(job, 9, ref info, (uint)Marshal.SizeOf<ExtendedLimits>())) throw new System.ComponentModel.Win32Exception();
            callerStarted = caller.Start();
            if (!callerStarted || !AssignProcessToJobObject(job, caller.Handle)) throw new System.ComponentModel.Win32Exception();
            File.WriteAllText(Path.Join(folder, "caller.gate"), "assigned");
            using var report = Report(Path.Join(folder, "parent-ready.json"), "Caller did not report launch");
            if (!report.RootElement.TryGetProperty("in_job", out var inJob) || !inJob.GetBoolean() || !report.RootElement.GetProperty("started").GetBoolean())
                throw new InvalidOperationException("Caller/broker did not launch correctly: " + report.RootElement);
            using var proof = Report(Path.Join(folder, "child.json"), "Broker child did not start");
            child = Process.GetProcessById(proof.RootElement.GetProperty("pid").GetInt32());
            if (!IsProcessInJob(child.Handle, job, out bool inherited) || inherited == broker)
                throw new InvalidOperationException("Unexpected job membership for " + (broker ? "Explorer broker" : "direct ShellExecute control"));
            string heartbeat = Path.Join(folder, "heartbeat");
            Wait(() => Beat(heartbeat) is not null, DeadlineS, "Child heartbeat missing");
            CloseHandle(job); job = 0; // Only the disposable caller is owned by this kill-on-close job.
            if (!caller.WaitForExit(DeadlineS * 1000)) throw new InvalidOperationException("Closing the job did not stop the caller");
            if (broker)
            {
                // The caller is gone, so the job's kill has happened: a beat written after one read now proves the
                // child outlived it (a fixed sleep then one comparison failed when a loaded machine starved the child).
                long? afterKill = null;
                Wait(() => child.HasExited || (afterKill = Beat(heartbeat)) is not null, DeadlineS, "Child heartbeat unreadable");
                Wait(() => child.HasExited || Beat(heartbeat) > afterKill, DeadlineS, "Child heartbeat stopped");
                if (child.HasExited) throw new InvalidOperationException("User application did not survive caller/job closure");
                File.WriteAllText(Path.Join(folder, "child.stop"), "normal exit");
                if (!child.WaitForExit(DeadlineS * 1000) || child.ExitCode != 0) throw new InvalidOperationException("Fixture child did not exit normally");
            }
            else if (!child.WaitForExit(DeadlineS * 1000)) throw new InvalidOperationException("Direct-launch control survived unexpectedly; oracle cannot reproduce the regression");
            Console.WriteLine(JsonSerializer.Serialize(new { ok = true, broker, caller_in_job = true, child_in_caller_job = inherited, survived_job_close = broker, child_normal_exit = broker }));
            return 0;
        }
        finally
        {
            File.WriteAllText(Path.Join(folder, "child.stop"), "cleanup");
            if (job != 0) CloseHandle(job);
            if (child is not null) { child.WaitForExit(5000); child.Dispose(); }
            if (callerStarted) { caller.WaitForExit(5000); Console.Error.Write(caller.StandardError.ReadToEnd()); }
        }
    }

    /// <summary>The child's last beat (its elapsed ticks), or null while none is readable: the child rewrites the file
    /// every 50 ms, so it is read shared with that writer and a half-written value counts as none.</summary>
    private static long? Beat(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return long.TryParse(reader.ReadToEnd(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long beat) ? beat : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>A report another process writes once (temporary file, then rename), read as soon as it opens: just after
    /// the rename, a file system filter (antivirus, indexer) can hold it for a moment and the open fails with a sharing
    /// violation (the lifetime test failed so on 2026-12-16), so such a failure is retried until the deadline.</summary>
    private static JsonDocument Report(string path, string failure)
    {
        JsonDocument? report = null;
        Wait(() =>
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                report = JsonDocument.Parse(stream);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }, DeadlineS, failure);
        return report!;
    }

    private static void Wait(Func<bool> test, int seconds, string failure)
    {
        var timer = Stopwatch.StartNew();
        while (!test()) { if (timer.Elapsed.TotalSeconds > seconds) throw new TimeoutException(failure); Thread.Sleep(20); }
    }
    [StructLayout(LayoutKind.Sequential)] private struct BasicLimits
    {
        public long ProcessTime, JobTime; public uint LimitFlags; public nuint MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcessLimit; public nuint Affinity; public uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)] private struct IoCounters { public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes; }
    [StructLayout(LayoutKind.Sequential)] private struct ExtendedLimits { public BasicLimits Basic; public IoCounters Io; public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory; }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)] private static partial nint CreateJobObjectW(nint security, string? name);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetInformationJobObject(nint job, int informationClass, ref ExtendedLimits info, uint length);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool AssignProcessToJobObject(nint job, nint process);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseHandle(nint handle);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsProcessInJob(nint process, nint job, [MarshalAs(UnmanagedType.Bool)] out bool result);
}
