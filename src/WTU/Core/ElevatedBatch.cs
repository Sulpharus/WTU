using System.Diagnostics;

namespace WTU.Core;

/// <summary>
/// Runs several admin commands behind ONE UAC prompt: WTU writes a job file, starts
/// "WTU.exe --elevated-batch &lt;file&gt; &lt;sha256&gt;" elevated, and reads the exit codes back.
/// The elevated side checks the job file's hash (passed on the command line, which can't be changed after the prompt)
/// and the hash of every installer before running it, so nothing can be swapped in between.
/// </summary>
public static class ElevatedBatch
{
    private sealed class Job { public List<ElevatedCommand> Commands { get; set; } = []; }

    /// <summary>Unelevated side. Returns one exit code per command.</summary>
    public static async Task<int[]> RunAsync(AppPaths paths, List<ElevatedCommand> commands, CancellationToken ct)
    {
        if (WinIntegration.IsElevated)
            return await ExecuteAsync(commands, ct);

        var dir = Path.Combine(paths.Data, "batch");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"job-{Guid.NewGuid():N}.json");
        var withHashes = commands.Select(c => c with { ExeSha256 = c.ExeSha256 ?? (IsDownloaded(paths, c.Exe) ? Net.Sha256Of(c.Exe) : null) }).ToList();
        File.WriteAllText(file, JsonSerializer.Serialize(new Job { Commands = withHashes }, Settings.Json));
        var sha = Net.Sha256Of(file);
        var exe = Environment.ProcessPath!;
        try
        {
            int code = await WinIntegration.RunAsync(exe, $"--elevated-batch \"{file}\" {sha}", elevate: true, ct);
            var result = file + ".result";
            if (!File.Exists(result)) throw new InvalidOperationException($"The admin task runner failed (exit code {code}).");
            return JsonSerializer.Deserialize<int[]>(File.ReadAllText(result))!;
        }
        finally
        {
            try { File.Delete(file); File.Delete(file + ".result"); } catch { }
        }
    }

    private static bool IsDownloaded(AppPaths paths, string exe) =>
        Path.IsPathRooted(exe) && exe.StartsWith(paths.Downloads, StringComparison.OrdinalIgnoreCase);

    /// <summary>Elevated side (WTU.exe --elevated-batch). Returns the process exit code.</summary>
    public static int Execute(string file, string expectedSha)
    {
        var result = file + ".result";
        try
        {
            if (!File.Exists(file)) return 2;
            if (!string.Equals(Net.Sha256Of(file), expectedSha, StringComparison.OrdinalIgnoreCase)) return 3; // tampered
            var job = JsonSerializer.Deserialize<Job>(File.ReadAllText(file), Settings.Json)!;
            foreach (var c in job.Commands)
                if (c.ExeSha256 != null && !string.Equals(Net.Sha256Of(c.Exe), c.ExeSha256, StringComparison.OrdinalIgnoreCase)) return 4;
            var codes = ExecuteAsync(job.Commands, CancellationToken.None).GetAwaiter().GetResult();
            File.WriteAllText(result, JsonSerializer.Serialize(codes));
            return 0;
        }
        catch { return 1; }
    }

    private static async Task<int[]> ExecuteAsync(List<ElevatedCommand> commands, CancellationToken ct)
    {
        var codes = new int[commands.Count];
        for (int i = 0; i < commands.Count; i++)
        {
            try
            {
                var psi = new ProcessStartInfo(commands[i].Exe, commands[i].Args) { UseShellExecute = false, CreateNoWindow = true };
                using var p = Process.Start(psi)!;
                await p.WaitForExitAsync(ct);
                codes[i] = p.ExitCode;
            }
            catch { codes[i] = -1; }
        }
        return codes;
    }
}
