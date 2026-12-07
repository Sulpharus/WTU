using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using WTU.Ui;

namespace WTU.Core;

public enum JobKind { Install, Update, Uninstall }
public enum JobState { Queued, WaitingForAdmin, Running, Done, Failed, Cancelled }

public sealed class Job : INotifyPropertyChanged
{
    public required JobKind Kind { get; init; }
    public required string ToolId { get; init; }
    public required string ToolName { get; init; }
    public string Scope { get; init; } = "user";
    public DateTime Created { get; } = DateTime.Now;
    public CancellationTokenSource Cts { get; } = new();
    private readonly StringBuilder _log = new();

    public string Title => $"{Kind} {ToolName}" + (Scope == "machine" ? " (all users)" : "");

    private JobState _state;
    public JobState State { get => _state; set { _state = value; On(); On(nameof(IsActive)); On(nameof(StateText)); } }
    private double _progress;
    public double Progress { get => _progress; set { _progress = value; On(); } }
    private string _status = "Queued";
    public string Status { get => _status; set { _status = value; On(); } }
    public string Log { get { lock (_log) return _log.ToString(); } }
    public bool IsActive => State is JobState.Queued or JobState.Running or JobState.WaitingForAdmin;
    public string StateText => State switch
    {
        JobState.WaitingForAdmin => "Waiting for admin approval",
        _ => State.ToString(),
    };

    public void Append(string line)
    {
        lock (_log) _log.Append($"[{DateTime.Now:HH:mm:ss}] ").AppendLine(line);
        On(nameof(Log));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void On([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new(n));
}

/// <summary>
/// Runs install/update/uninstall jobs one after another in the background.
/// Machine-wide installs wait in "Waiting for admin approval" until <see cref="RunAdminBatchAsync"/> runs them all
/// behind a single UAC prompt.
/// </summary>
public sealed class JobQueue(AppPaths paths, Catalog catalog, Installer installer)
{
    public ObservableCollection<Job> Jobs { get; } = [];
    public event Action? Changed;
    private readonly SemaphoreSlim _worker = new(1, 1);

    public int WaitingForAdmin => Jobs.Count(j => j.State == JobState.WaitingForAdmin);
    public bool IsBusy => Jobs.Any(j => j.State is JobState.Running or JobState.Queued);
    public bool HasActiveJob(string toolId) => Jobs.Any(j => j.IsActive && j.ToolId.Equals(toolId, StringComparison.OrdinalIgnoreCase));

    public Job Enqueue(JobKind kind, ToolManifest m, string scope)
    {
        var job = new Job { Kind = kind, ToolId = m.Id, ToolName = m.Name, Scope = scope };
        bool needsBatch = kind != JobKind.Uninstall && scope == "machine" && !WinIntegration.IsElevated;
        job.State = needsBatch ? JobState.WaitingForAdmin : JobState.Queued;
        job.Status = needsBatch ? "Needs admin rights. Click \"Run admin tasks\" to approve all of them with one prompt." : "Queued";
        OnUi(() => Jobs.Insert(0, job));
        Changed?.Invoke();
        if (!needsBatch) _ = PumpAsync();
        return job;
    }

    public Job EnqueueUninstall(InstalledTool t)
    {
        var job = new Job { Kind = JobKind.Uninstall, ToolId = t.Id, ToolName = t.Name, Scope = t.MachineWide ? "machine" : "user", State = JobState.Queued };
        OnUi(() => Jobs.Insert(0, job));
        Changed?.Invoke();
        _ = PumpAsync();
        return job;
    }

    public void Cancel(Job j)
    {
        if (j.State == JobState.WaitingForAdmin || j.State == JobState.Queued) { j.State = JobState.Cancelled; j.Status = "Cancelled"; }
        else j.Cts.Cancel();
        Changed?.Invoke();
    }

    public void ClearFinished()
    {
        OnUi(() => { foreach (var j in Jobs.Where(j => !j.IsActive).ToList()) Jobs.Remove(j); });
        Changed?.Invoke();
    }

    private async Task PumpAsync()
    {
        if (!await _worker.WaitAsync(0)) return; // already pumping
        try
        {
            while (Jobs.LastOrDefault(j => j.State == JobState.Queued) is { } job)
                await RunOneAsync(job);
        }
        finally { _worker.Release(); }
        // a job may have been queued between the last check and the release
        if (Jobs.Any(j => j.State == JobState.Queued)) _ = PumpAsync();
    }

    private async Task RunOneAsync(Job job)
    {
        job.State = JobState.Running;
        Changed?.Invoke();
        var p = new Progress<JobProgress>(x => { job.Progress = x.Fraction; job.Status = x.Status; });
        try
        {
            await Task.Run(async () =>
            {
                if (job.Kind == JobKind.Uninstall)
                    await installer.UninstallAsync(job.ToolId, p, job.Append, job.Cts.Token);
                else
                {
                    var m = catalog.Find(job.ToolId) ?? throw new InvalidOperationException("This tool is no longer in the catalog.");
                    await installer.InstallAsync(m, job.Scope, p, job.Append, job.Cts.Token,
                        (cmds, ct) => ElevatedBatch.RunAsync(paths, cmds, ct));
                }
            });
            Finish(job, JobState.Done, job.Kind == JobKind.Uninstall ? "Uninstalled" : "Installed");
        }
        catch (OperationCanceledException ex) { Finish(job, JobState.Cancelled, ex.Message.Contains("declined") ? ex.Message : "Cancelled"); }
        catch (Exception ex) { job.Append("ERROR: " + ex.Message); Finish(job, JobState.Failed, ex.Message); }
    }

    /// <summary>Prepares every waiting admin job, then runs all their installers under ONE UAC prompt.</summary>
    public async Task RunAdminBatchAsync()
    {
        var jobs = Jobs.Where(j => j.State == JobState.WaitingForAdmin).Reverse().ToList();
        if (jobs.Count == 0) return;
        if (installer.NonAdminMode)
        {
            foreach (var j in jobs) Finish(j, JobState.Failed, "Non-admin mode is on; admin tasks are disabled.");
            return;
        }
        await _worker.WaitAsync();
        try
        {
            var prepared = new List<(Job job, PreparedInstall prep)>();
            foreach (var j in jobs)
            {
                j.State = JobState.Running;
                var p = new Progress<JobProgress>(x => { j.Progress = x.Fraction * 0.8; j.Status = x.Status; });
                try
                {
                    var m = catalog.Find(j.ToolId) ?? throw new InvalidOperationException("This tool is no longer in the catalog.");
                    prepared.Add((j, await Task.Run(() => installer.PrepareInstallerAsync(m, j.Scope, p, j.Append, j.Cts.Token))));
                }
                catch (Exception ex) { j.Append("ERROR: " + ex.Message); Finish(j, JobState.Failed, ex.Message); }
            }
            if (prepared.Count == 0) return;

            foreach (var (j, _) in prepared) { j.Status = "Waiting for the admin prompt…"; j.Append($"Running {prepared.Count} admin task(s) behind one prompt."); }
            var before = WinIntegration.SnapshotUninstall();
            int[] codes;
            try { codes = await ElevatedBatch.RunAsync(paths, prepared.Select(x => x.prep.Command).ToList(), CancellationToken.None); }
            catch (Exception ex)
            {
                foreach (var (j, _) in prepared)
                {
                    if (ex is OperationCanceledException) { j.State = JobState.WaitingForAdmin; j.Status = "Admin prompt declined. Run admin tasks to try again."; }
                    else { j.Append("ERROR: " + ex.Message); Finish(j, JobState.Failed, ex.Message); }
                }
                Changed?.Invoke();
                return;
            }
            for (int i = 0; i < prepared.Count; i++)
            {
                var (j, prep) = prepared[i];
                try
                {
                    Installer.CheckExitCode(prep.Manifest, codes[i], j.Append);
                    await installer.RecordInstallerResultAsync(prep.Manifest, prep.Scope, prep.Version, before, j.Append, CancellationToken.None);
                    installer.CleanDownloadsFor(prep.Manifest.Id);
                    Finish(j, JobState.Done, "Installed");
                }
                catch (Exception ex) { j.Append("ERROR: " + ex.Message); Finish(j, JobState.Failed, ex.Message); }
            }
            installer.NotifyChanged();
        }
        finally { _worker.Release(); }
        _ = PumpAsync();
    }

    private void Finish(Job j, JobState s, string status)
    {
        j.State = s;
        j.Status = status;
        if (s == JobState.Done) j.Progress = 1;
        j.Append(status);
        Changed?.Invoke();
    }

    private static void OnUi(Action a)
    {
        var d = Application.Current?.Dispatcher;
        if (d == null || d.CheckAccess()) a(); else d.Invoke(a);
    }
}
