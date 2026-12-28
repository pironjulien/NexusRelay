using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace NexusRelay;

public static class DaemonSupervisor
{
    public const double MinUpSeconds = 10.0;
    public const double MaxPauseSeconds = 60.0;
    public const long LogMaxBytes = 5 * 1024 * 1024;

    public static string SpecPath()
        => Path.Join(RelayPaths.UserHome(), ".nexus", "daemons", "specs", "nexus-relay.json");

    public static string StateDir()
        => Path.Join(RelayPaths.UserHome(), ".nexus", "nexus-relay");

    public static (string Executable, List<string> Args, Dictionary<string, string> Env) ParseCommand(JsonObject spec)
    {
        var exe = spec["exe"]?.GetValue<string>()
            ?? spec["executable"]?.GetValue<string>()
            ?? throw new RelayError("missing executable in spec");
        var port = spec["port"]?.GetValue<int>() ?? throw new RelayError("missing port in spec");

        var args = new List<string>();
        if (spec["args"] is JsonArray arr)
        {
            foreach (var item in arr.OfType<JsonNode>())
                args.Add(item.ToString());
        }
        args.Add("--http");
        args.Add(port.ToString(System.Globalization.CultureInfo.InvariantCulture));

        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string k && entry.Value is string v)
                env[k] = v;
        }
        if (spec["env"] is JsonObject envObj)
        {
            foreach (var kv in envObj.Where(kv => kv.Value is not null))
                env[kv.Key] = kv.Value!.ToString();
        }
        return (exe, args, env);
    }

    public static FileStream? AcquireLock(string lockPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(lockPath)!);
        FileStream? fs = null;
        try
        {
            fs = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
            fs.Lock(0, 1);
            return fs;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            fs?.Dispose();
            return null;
        }
    }

    public static void RotateLogIfNeeded(string logPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        if (File.Exists(logPath))
        {
            try
            {
                var info = new FileInfo(logPath);
                if (info.Length > LogMaxBytes)
                {
                    File.Move(logPath, logPath + ".1", overwrite: true);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Ignore rotation failure
            }
        }
    }

    public static string RequestPath(string specFile)
    {
        try
        {
            if (File.Exists(specFile))
            {
                var spec = JsonNode.Parse(File.ReadAllText(specFile, Encoding.UTF8)) as JsonObject;
                var declared = spec?["restart_request"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(declared))
                    return declared;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        {
            // Fallback to default
        }
        return Path.Join(RelayPaths.RelayHome(), "daemon-restart.request");
    }

    public static string? TakeRequest(string? requestPath = null)
    {
        requestPath ??= Path.Join(RelayPaths.RelayHome(), "daemon-restart.request");
        var taken = requestPath + ".lancement";
        try
        {
            File.Move(requestPath, taken, overwrite: true);
            return taken;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception ex)
        {
            // Boundary: the supervisor loop never dies on a restart request it cannot take.
            Console.Error.WriteLine($"nexus-relay daemon : demande de relance non prise : {ex.Message}");
            return null;
        }
    }

    public static void Settle(string? takenPath, bool launched)
    {
        if (takenPath is null)
            return;
        try
        {
            if (launched)
            {
                if (File.Exists(takenPath))
                    File.Delete(takenPath);
            }
            else
            {
                var dir = Path.GetDirectoryName(takenPath)!;
                RelayPaths.GiveBack(takenPath, Path.Join(dir, "daemon-restart.request"));
            }
        }
        catch (Exception ex)
        {
            // Boundary: settling a request is best effort; the supervisor keeps running.
            Console.Error.WriteLine($"nexus-relay daemon : demande de relance non réglée : {ex.Message}");
        }
    }

    public static void Run(
        string? specFile = null,
        Action<double>? sleep = null,
        Func<double>? clock = null,
        int? rounds = null)
    {
        specFile ??= SpecPath();
        sleep ??= s => Thread.Sleep((int)(s * 1000));
        clock ??= () => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

        double pause = 0.0;
        int done = 0;
        while (rounds is null || done < rounds.Value)
        {
            done++;
            var taken = TakeRequest(RequestPath(specFile));
            string exe;
            List<string> args;
            Dictionary<string, string> env;
            try
            {
                var specNode = JsonNode.Parse(File.ReadAllText(specFile, Encoding.UTF8)) as JsonObject
                    ?? throw new RelayError("invalid spec JSON");
                (exe, args, env) = ParseCommand(specNode);
            }
            catch (Exception ex)
            {
                // Boundary: an unreadable spec is retried with backoff instead of stopping the supervisor.
                Settle(taken, launched: false);
                Console.Error.WriteLine($"nexus-relay daemon : spec illisible ({specFile}) : {ex.Message}");
                Log(Path.Join(StateDir(), "daemon.log"), $"supervisor: unreadable spec {specFile}: {ex.GetType().Name}: {ex.Message}");
                pause = Math.Min(MaxPauseSeconds, Math.Max(2.0, pause * 2.0));
                sleep(pause);
                continue;
            }

            double started = clock();
            var logPath = Path.Join(StateDir(), "daemon.log");
            RotateLogIfNeeded(logPath);

            int exitCode = 0;
            bool followed = false;
            Process? proc = null;
            try
            {
                var psi = new ProcessStartInfo(exe)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                foreach (var a in args)
                    psi.ArgumentList.Add(a);
                foreach (var kv in env)
                    psi.Environment[kv.Key] = kv.Value;

                // Before the start: a log that cannot be opened must not leave a daemon running that nobody follows.
                using var logStream = OpenLog(logPath);
                using var logWriter = TextWriter.Synchronized(new StreamWriter(logStream, new UTF8Encoding(false)) { AutoFlush = true });
                void Line(string text)
                {
                    try { logWriter.WriteLine($"{Stamp()} {text}"); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or ObjectDisposedException) { /* The log never stops the supervisor. */ }
                }
                proc = Process.Start(psi) ?? throw new RelayError("failed to start daemon process");
                Settle(taken, launched: true);
                proc.StandardInput.Close();

                // Every line dated, and each start and exit with its code: without them a crash loop could not be told
                // from one old error (the log had neither before 1.18.11).
                Line($"supervisor: daemon started, pid {proc.Id}, {exe}");
                // Never disposed: a line may still come from a program that outlives the daemon.
                var ended = new CountdownEvent(2);
                proc.OutputDataReceived += (_, e) => { if (e.Data is null) ended.Signal(); else Line(e.Data); };
                proc.ErrorDataReceived += (_, e) => { if (e.Data is null) ended.Signal(); else Line(e.Data); };
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();
                // The exit alone counts. A program the daemon started inherits its output: waiting for that output to close,
                // as WaitForExit() does, left the relay stopped for as long as such a program ran.
                while (!proc.WaitForExit(int.MaxValue)) { /* A daemon runs for weeks: waited for again. */ }
                ended.Wait(TimeSpan.FromSeconds(2));
                exitCode = proc.ExitCode;
                Line(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"supervisor: daemon exited with code {exitCode} after {clock() - started:0.#} s"));
                followed = true;
            }
            catch (Exception ex)
            {
                // Boundary: an engine that does not start now (held by an antivirus, being replaced) is tried again. The
                // supervisor used to end there, and the relay stayed stopped until the next sign-in.
                if (proc is null) Settle(taken, launched: false);
                Log(logPath, $"supervisor: daemon not started or not followed: {ex.GetType().Name}: {ex.Message}");
                // Started all the same: waited for, never a second one beside it.
                while (proc is not null && !proc.WaitForExit(int.MaxValue)) { /* A daemon runs for weeks: waited for again. */ }
            }
            finally { proc?.Dispose(); }

            double up = clock() - started;
            // A daemon that ran is no longer in a row of failures, whatever its exit code.
            pause = followed && up >= MinUpSeconds ? (exitCode == 0 ? 0.0 : 2.0) : Math.Min(MaxPauseSeconds, Math.Max(2.0, pause * 2.0));
            sleep(pause > 0 ? pause : 0.5);
        }
    }

    /// <summary>Local time of a daemon.log line, the format of the workstation supervisor's own daemon logs.</summary>
    public static string Stamp() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    private static Stream OpenLog(string logPath)
    {
        try { return new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, bufferSize: 0); } // No buffer: a refused line is dropped, not kept for the closing.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Stream.Null; } // The daemon matters more than its log.
    }

    private static void Log(string logPath, string line)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            using var stream = new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            writer.WriteLine($"{Stamp()} {line}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The log never stops the supervisor.
        }
    }

    public static int RunMain()
    {
        using var held = AcquireLock(Path.Join(StateDir(), "daemon.lock"));
        if (held is null)
        {
            Console.Error.WriteLine("nexus-relay daemon : déjà lancé");
            return 0;
        }
        Run();
        return 0;
    }
}
