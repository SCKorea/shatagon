using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using Newtonsoft.Json;
using NSW.StarCitizen.Tools.Lib.Update;
using SCTool_Redesigned.Update;

internal static class Program
{
    private static int Main(string[] args)
    {
        var directory = Path.GetDirectoryName(Environment.ProcessPath!)!;
        var scenario = ReadScenario(directory);

#if TARGET_FIXTURE
        if (scenario.Fault == "startup-crash" && args.Length >= 1 && args[0] == "--update-handoff")
            return 32;

        HandleOlisarHandoff(args, directory);
        var targetVersion = Assembly.GetExecutingAssembly().GetName().Version!.ToString(4);
        WriteResult(directory, targetVersion, false, "Continue", null);
        return 0;
#else
        UpdateProcessHelper.HandleApplicationStartup(args);

        var version = Assembly.GetExecutingAssembly().GetName().Version!.ToString(4);
        if (scenario.StopAfterStartup)
        {
            WriteResult(directory, version, UpdateProcessHelper.UpdateFailed, "Continue", null);
            return 0;
        }

        try
        {
            using var repository = new FixtureRepository(directory, scenario.Incoming, version);
            using var updater = new CustomApplicationUpdater(repository, directory, new CustomPackageVerifier());
            var available = updater.CheckForUpdateVersionAsync(CancellationToken.None).GetAwaiter().GetResult();
            if (available == null)
            {
                WriteResult(directory, version, UpdateProcessHelper.UpdateFailed, "Continue", null);
                return 0;
            }

            var downloaded = updater.DownloadVersionAsync(available, CancellationToken.None, new ProgressSink()).GetAwaiter().GetResult();
            if (scenario.Fault == "missing-update")
                File.Delete(downloaded);

            var status = updater.ApplyUpdateAsync(available, downloaded, CancellationToken.None).GetAwaiter().GetResult();
            if (status != InstallUpdateStatus.Success)
            {
                WriteResult(directory, version, UpdateProcessHelper.UpdateFailed, status.ToString(), null);
                return 0;
            }

            return 0;
        }
        catch (Exception exception)
        {
            WriteResult(directory, version, UpdateProcessHelper.UpdateFailed, "Continue", exception.GetType().Name);
            return 0;
        }
#endif
    }

#if TARGET_FIXTURE
    private static void HandleOlisarHandoff(string[] args, string installDirectory)
    {
        if (args.Length != 3 ||
            !string.Equals(args[0], "--update-handoff", StringComparison.Ordinal) ||
            !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out var previousProcessId) ||
            previousProcessId <= 0 ||
            !args[2].StartsWith("olisar-update-", StringComparison.Ordinal))
        {
            return;
        }

        var currentVersion = Assembly.GetExecutingAssembly().GetName().Version!.ToString(4);
        using (var pipe = new NamedPipeClientStream(".", args[2], PipeDirection.Out))
        {
            pipe.Connect(10000);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
            writer.WriteLine(currentVersion);
        }

        try
        {
            using var previousProcess = Process.GetProcessById(previousProcessId);
            previousProcess.WaitForExit(TimeSpan.FromSeconds(30));
        }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }

        var backupPath = Path.Combine(installDirectory, "Olisar.exe.old");
        var updatesDir = Path.Combine(installDirectory, "updates");
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var backupGone = !File.Exists(backupPath) || TryDeleteFile(backupPath);
            var updatesGone = !Directory.Exists(updatesDir) || TryDeleteDirectory(updatesDir);
            if (backupGone && updatesGone)
                return;
            Thread.Sleep(250);
        }
    }

    private static bool TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
#endif

    private static Scenario ReadScenario(string directory) =>
        JsonConvert.DeserializeObject<Scenario>(File.ReadAllText(Path.Combine(directory, "scenario.json")))!;

    private static void WriteResult(string directory, string version, bool updateFailed, string status, string? error)
    {
        var temporary = Path.Combine(directory, "result.tmp");
        File.WriteAllText(temporary, JsonConvert.SerializeObject(new
        {
            Version = version,
            UpdateFailed = updateFailed,
            Status = status,
            Error = error
        }));
        File.Move(temporary, Path.Combine(directory, "result.json"), true);
    }

    private sealed class Scenario
    {
        public string Incoming { get; set; } = "";
        public string Fault { get; set; } = "";
        public bool StopAfterStartup { get; set; }
    }

    private sealed class ProgressSink : IDownloadProgress
    {
        public void ReportContentSize(long value) { }
        public void ReportDownloadedSize(long value) { }
    }

    private sealed class FixtureRepository(string directory, string incoming, string currentVersion) : IUpdateRepository
    {
        private readonly GitHubUpdateInfo _update = new("Update", "1.5.0.0", "https://example.invalid/Olisar.exe");
        public string Name => "Shatagon";
        public string Repository => "fixture";
        public string RepositoryUrl => "https://example.invalid";
        public UpdateRepositoryType Type => UpdateRepositoryType.GitHub;
        public string? CurrentVersion { get; private set; } = currentVersion;
        public IEnumerable<UpdateInfo>? UpdateReleases => new[] { _update };
        public UpdateInfo? LatestUpdateInfo => _update;
        public bool AllowPreReleases { get; set; }
        public bool IsMonitorStarted => false;
        public int MonitorRefreshTime => 0;
        public void SetCurrentVersion(string version) => CurrentVersion = version;
        public Task<List<UpdateInfo>> GetAllAsync(CancellationToken token) => Task.FromResult(new List<UpdateInfo> { _update });
        public Task<IEnumerable<UpdateInfo>> RefreshUpdatesAsync(CancellationToken token) => Task.FromResult(UpdateReleases!);
        public Task<UpdateInfo?> GetLatestAsync(CancellationToken token) => Task.FromResult<UpdateInfo?>(_update);
        public Task<string> DownloadAsync(UpdateInfo update, string path, CancellationToken token, IDownloadProgress progress)
        {
            var counterPath = Path.Combine(directory, "downloads.txt");
            var count = File.Exists(counterPath) ? int.Parse(File.ReadAllText(counterPath)) : 0;
            File.WriteAllText(counterPath, (count + 1).ToString());
            var destination = Path.Combine(path, "Olisar.exe");
            File.Copy(incoming, destination, true);
            return Task.FromResult(destination);
        }
        public Task<bool> CheckAsync(CancellationToken token) => Task.FromResult(true);
        public UpdateInfo? UpdateCurrentVersion(string? fallback) => _update;
        public void Dispose() { }
        public void MonitorStart(int refreshTime) { }
        public void MonitorStop() { }
        public event EventHandler? MonitorStarted { add { } remove { } }
        public event EventHandler? MonitorStopped { add { } remove { } }
        public event EventHandler<string>? MonitorNewVersion { add { } remove { } }
    }
}
