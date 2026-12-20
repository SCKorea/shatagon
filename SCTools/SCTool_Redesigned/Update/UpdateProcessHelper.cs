using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using NSW.StarCitizen.Tools.Lib.Helpers;
using NSW.StarCitizen.Tools.Lib.Update;

namespace SCTool_Redesigned.Update
{
    internal static class UpdateProcessHelper
    {
        private const string LegacyUpdateFinishedArgument = "--update-finished";
        private const string LegacyHelperDirectoryPrefix = "helper-";
        private const string LegacyStartupPipePrefix = "shatagon-update-";

        private const string HandoffArgument = "--update-handoff";
        private const string HandoffPipePrefix = "olisar-update-";

        internal const string CurrentExecutableName = "Shatagon.exe";
        internal const string TargetExecutableName = "Olisar.exe";
        private const string BackupExecutableName = "Olisar.exe.old";
        private const string PreviousTargetBackupName = "Olisar.exe.prev";
        private const string StagedExecutableName = "Olisar.exe.new";
        private const string FailedExecutableName = "Olisar.exe.failed";

        internal static bool UpdateFailed { get; private set; }

        internal static void HandleApplicationStartup(string[] args)
        {
            UpdateFailed = false;

            var executablePath = Environment.ProcessPath;
            var installDirectory = string.IsNullOrWhiteSpace(executablePath)
                ? null
                : Path.GetDirectoryName(executablePath);

            if (!string.IsNullOrWhiteSpace(installDirectory))
            {
                TryDeleteFile(Path.Combine(installDirectory, "update.bat"));
                TryDeleteFile(Path.Combine(installDirectory, BackupExecutableName));
                TryDeleteFile(Path.Combine(installDirectory, PreviousTargetBackupName));
                TryDeleteFile(Path.Combine(installDirectory, StagedExecutableName));
                TryDeleteFile(Path.Combine(installDirectory, FailedExecutableName));
            }

            if (args.Length is not (3 or 4) ||
                !string.Equals(args[0], LegacyUpdateFinishedArgument, StringComparison.Ordinal) ||
                !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out var helperProcessId) ||
                !int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out var updateStatus) ||
                helperProcessId <= 0)
            {
                return;
            }

            if (updateStatus != 0)
            {
                UpdateFailed = true;
                return;
            }

            // Acknowledge before waiting: the 1.4.2.1 update helper waits for this process to reach Main.
            if (args.Length == 4 && (!IsLegacyStartupPipeName(args[3]) ||
                !NotifyStartup(args[3], Assembly.GetExecutingAssembly().GetName().Version!.ToString(4))))
            {
                UpdateFailed = true;
                return;
            }

            if (string.IsNullOrWhiteSpace(installDirectory) || !WaitForHelperProcess(helperProcessId, installDirectory))
                return;

            DeleteUpdatesDirectory(Path.Combine(installDirectory, "updates"));
        }

        internal static async Task<InstallUpdateStatus> ApplyMigrationAsync(
            string installDirectory,
            string downloadedExecutablePath,
            string expectedVersion,
            CancellationToken cancellationToken)
        {
            var currentTargetPath = Path.Combine(installDirectory, CurrentExecutableName);
            var targetPath = Path.Combine(installDirectory, TargetExecutableName);
            var backupPath = Path.Combine(installDirectory, BackupExecutableName);
            var previousTargetBackupPath = Path.Combine(installDirectory, PreviousTargetBackupName);
            var stagedPath = Path.Combine(installDirectory, StagedExecutableName);

            var currentExecutable = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(currentExecutable) || !File.Exists(currentExecutable) ||
                !PathsEqual(currentExecutable, currentTargetPath))
            {
                Trace.WriteLine($"Migration requires running {CurrentExecutableName} directly (current: {currentExecutable}).");
                return InstallUpdateStatus.ExtractFilesError;
            }

            if (!File.Exists(downloadedExecutablePath))
                return InstallUpdateStatus.ExtractFilesError;

            var expectedLength = new FileInfo(downloadedExecutablePath).Length;
            if (expectedLength <= 0)
                return InstallUpdateStatus.ExtractFilesError;

            var expectedHash = ComputeHash(downloadedExecutablePath);

            // Preload every assembly used during swap/launch/rollback before renaming the running single-file bundle.
            PreloadSwapDependencies();

            try
            {
                File.Copy(downloadedExecutablePath, stagedPath, true);
                if (!FilesMatch(stagedPath, expectedLength, expectedHash))
                {
                    TryDeleteFile(stagedPath);
                    return InstallUpdateStatus.ExtractFilesError;
                }
            }
            catch (Exception exception)
            {
                Trace.WriteLine($"Failed to stage migration executable: {exception}");
                TryDeleteFile(stagedPath);
                return InstallUpdateStatus.CopyFilesError;
            }

            var movedExistingTarget = false;
            var movedStagedToTarget = false;
            var movedCurrentToBackup = false;
            try
            {
                if (File.Exists(backupPath))
                    File.Delete(backupPath);
                if (File.Exists(previousTargetBackupPath))
                    File.Delete(previousTargetBackupPath);

                if (File.Exists(targetPath))
                {
                    File.Move(targetPath, previousTargetBackupPath);
                    movedExistingTarget = true;
                }

                // Brief retry handles transient Windows Defender real-time scan locks on the newly staged executable.
                await MoveFileWithRetryAsync(stagedPath, targetPath, attempts: 10, delayMs: 200).ConfigureAwait(false);
                movedStagedToTarget = true;

                if (!FilesMatch(targetPath, expectedLength, expectedHash))
                    throw new IOException("The migrated executable failed hash verification.");

                // Rename running Shatagon.exe to Olisar.exe.old so Olisar.exe cleans it up after handoff.
                File.Move(currentTargetPath, backupPath);
                movedCurrentToBackup = true;
            }
            catch (Exception exception)
            {
                Trace.WriteLine($"Failed to swap migration executable: {exception}");
                TryDeleteFile(stagedPath);
                if (movedCurrentToBackup || movedStagedToTarget || movedExistingTarget)
                {
                    await RollbackMigrationAsync(
                        currentTargetPath,
                        targetPath,
                        backupPath,
                        previousTargetBackupPath,
                        movedCurrentToBackup,
                        movedStagedToTarget,
                        movedExistingTarget).ConfigureAwait(false);
                }
                return InstallUpdateStatus.CopyFilesError;
            }

            try
            {
                var launched = await LaunchAndVerifyUpdatedProcessAsync(targetPath, installDirectory, expectedVersion, cancellationToken)
                    .ConfigureAwait(false);
                if (launched)
                {
                    if (movedExistingTarget)
                        TryDeleteFile(previousTargetBackupPath);
                    return InstallUpdateStatus.Success;
                }
            }
            catch (Exception exception)
            {
                Trace.WriteLine($"Unexpected failure while launching migrated application: {exception}");
            }

            await RollbackMigrationAsync(
                currentTargetPath,
                targetPath,
                backupPath,
                previousTargetBackupPath,
                movedCurrentToBackup: true,
                movedStagedToTarget: true,
                movedExistingTarget: movedExistingTarget).ConfigureAwait(false);
            return InstallUpdateStatus.LaunchScriptError;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void PreloadSwapDependencies()
        {
            _ = typeof(NamedPipeServerStream).Assembly;
            _ = typeof(Process).Assembly;
            _ = typeof(Trace).Assembly;
            _ = typeof(System.ComponentModel.Win32Exception).Assembly;
            _ = typeof(SHA256).Assembly;
            _ = typeof(CryptographicOperations).Assembly;
            _ = typeof(Task).Assembly;
            _ = typeof(FileUtils).Assembly;
            _ = typeof(InstallUpdateStatus).Assembly;
            _ = typeof(ReleaseVersion).Assembly;
        }

        private static async Task<bool> LaunchAndVerifyUpdatedProcessAsync(
            string executablePath,
            string installDirectory,
            string expectedVersion,
            CancellationToken cancellationToken)
        {
            Process? startedProcess = null;
            var verified = false;
            try
            {
                var pipeName = CreateHandoffPipeName();
                using var startupPipe = CreateStartupPipe(pipeName);
                var startInfo = new ProcessStartInfo
                {
                    FileName = executablePath,
                    WorkingDirectory = installDirectory,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                startInfo.ArgumentList.Add(HandoffArgument);
                startInfo.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
                startInfo.ArgumentList.Add(pipeName);

                startedProcess = Process.Start(startInfo);
                if (startedProcess == null)
                    return false;

                var reportedVersion = await WaitForStartupAsync(startupPipe, startedProcess, cancellationToken)
                    .ConfigureAwait(false);
                verified = reportedVersion != null && ReleaseVersion.AreEqual(reportedVersion, expectedVersion);
                return verified;
            }
            catch (Exception exception)
            {
                Trace.WriteLine($"Failed to launch migrated application: {exception}");
                return false;
            }
            finally
            {
                if (!verified && startedProcess != null)
                    StopProcess(startedProcess);
                startedProcess?.Dispose();
            }
        }

        private static async Task MoveFileWithRetryAsync(string sourcePath, string destinationPath, int attempts, int delayMs)
        {
            for (var attempt = 0; attempt < attempts; attempt++)
            {
                try
                {
                    File.Move(sourcePath, destinationPath);
                    return;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException && attempt < attempts - 1)
                {
                    Trace.WriteLine($"Move attempt {attempt + 1} failed ({sourcePath} -> {destinationPath}): {exception.Message}");
                    await Task.Delay(delayMs).ConfigureAwait(false);
                }
            }
        }

        private static async Task RollbackMigrationAsync(
            string currentTargetPath,
            string targetPath,
            string backupPath,
            string previousTargetBackupPath,
            bool movedCurrentToBackup,
            bool movedStagedToTarget,
            bool movedExistingTarget)
        {
            var failedPath = Path.Combine(Path.GetDirectoryName(targetPath)!, FailedExecutableName);
            for (var attempt = 0; attempt < 20; attempt++)
            {
                try
                {
                    if (movedStagedToTarget && File.Exists(targetPath))
                    {
                        try
                        {
                            File.Delete(targetPath);
                        }
                        catch (Exception deleteException) when (deleteException is IOException or UnauthorizedAccessException)
                        {
                            // If Defender or another scanner holds a handle preventing deletion, rename the bad exe aside.
                            TryDeleteFile(failedPath);
                            File.Move(targetPath, failedPath, true);
                        }
                    }

                    if (movedExistingTarget && File.Exists(previousTargetBackupPath) && !File.Exists(targetPath))
                        File.Move(previousTargetBackupPath, targetPath);

                    if (movedCurrentToBackup && File.Exists(backupPath) && !File.Exists(currentTargetPath))
                        File.Move(backupPath, currentTargetPath);

                    TryDeleteFile(failedPath);
                    return;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    Trace.WriteLine($"Migration rollback attempt {attempt + 1} failed: {exception.Message}");
                    await Task.Delay(250).ConfigureAwait(false);
                }
            }
        }

        private static bool WaitForHelperProcess(int processId, string installDirectory)
        {
            if (processId == Environment.ProcessId)
                return false;

            try
            {
                using var helperProcess = Process.GetProcessById(processId);
                var helperPath = helperProcess.MainModule?.FileName;
                var expectedUpdatesDirectory = Path.Combine(installDirectory, "updates");
                var helperDirectory = string.IsNullOrWhiteSpace(helperPath)
                    ? null
                    : Path.GetDirectoryName(helperPath);
                var helperDirectoryInfo = string.IsNullOrWhiteSpace(helperDirectory)
                    ? null
                    : Directory.GetParent(helperDirectory);
                if (string.IsNullOrWhiteSpace(helperPath))
                    return false;

                if (helperDirectoryInfo == null ||
                    !PathsEqual(helperDirectoryInfo.FullName, expectedUpdatesDirectory) ||
                    !Path.GetFileName(helperDirectory ?? string.Empty)
                        .StartsWith(LegacyHelperDirectoryPrefix, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(Path.GetFileName(helperPath), CurrentExecutableName, StringComparison.OrdinalIgnoreCase))
                {
                    // A different executable owns this PID, so the update helper has exited.
                    Trace.WriteLine($"The update helper process {processId} has exited; its PID now belongs to {helperPath}.");
                    return true;
                }

                return helperProcess.WaitForExit(TimeSpan.FromMinutes(2));
            }
            catch (ArgumentException)
            {
                return true;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
            catch (Exception exception)
            {
                Trace.WriteLine($"Failed while waiting for the update helper to exit: {exception}");
                return false;
            }
        }

        private static void DeleteUpdatesDirectory(string updatesDirectory)
        {
            for (var attempt = 0; attempt < 12; attempt++)
            {
                try
                {
                    if (!Directory.Exists(updatesDirectory))
                        return;

                    Directory.Delete(updatesDirectory, true);
                    return;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    Trace.WriteLine($"Update directory cleanup attempt {attempt + 1} failed: {exception.Message}");
                }

                Thread.Sleep(500);
            }
        }

        private static string CreateHandoffPipeName() => HandoffPipePrefix + Guid.NewGuid().ToString("N");

        private static bool IsLegacyStartupPipeName(string name) =>
            name.StartsWith(LegacyStartupPipePrefix, StringComparison.Ordinal) &&
            Guid.TryParseExact(name[LegacyStartupPipePrefix.Length..], "N", out _);

        private static NamedPipeServerStream CreateStartupPipe(string name) =>
            new(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

        private static async Task<string?> WaitForStartupAsync(NamedPipeServerStream pipe, Process process, CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                var exited = process.WaitForExitAsync(timeout.Token);
                var connected = pipe.WaitForConnectionAsync(timeout.Token);
                if (await Task.WhenAny(connected, exited).ConfigureAwait(false) == exited)
                    return null;
                await connected.ConfigureAwait(false);

                using var reader = new StreamReader(pipe, Encoding.UTF8, false, 128, true);
                var ready = reader.ReadLineAsync(timeout.Token).AsTask();
                return await Task.WhenAny(ready, exited).ConfigureAwait(false) == ready
                    ? await ready.ConfigureAwait(false) : null;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return null;
            }
            finally
            {
                timeout.Cancel();
            }
        }

        private static bool NotifyStartup(string pipeName, string message)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
                pipe.Connect(10000);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
                writer.WriteLine(message);
                return true;
            }
            catch (Exception exception) when (exception is IOException or TimeoutException or UnauthorizedAccessException)
            {
                Trace.WriteLine($"Failed to acknowledge application startup: {exception}");
                return false;
            }
        }

        private static void StopProcess(Process process)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill();
                    process.WaitForExit(TimeSpan.FromSeconds(10));
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                Trace.WriteLine($"Failed to stop the unsuccessful update process: {exception}");
            }
        }

        internal static bool TryParseHash(string value, out byte[] hash)
        {
            hash = [];
            if (value.Length != 64 || !value.All(Uri.IsHexDigit))
                return false;
            hash = Convert.FromHexString(value);
            return true;
        }

        internal static byte[] ComputeHash(string path)
        {
            using var stream = File.OpenRead(path);
            return SHA256.HashData(stream);
        }

        private static bool FilesMatch(string path, long expectedLength, byte[] expectedHash)
        {
            if (!File.Exists(path) || new FileInfo(path).Length != expectedLength)
                return false;

            return CryptographicOperations.FixedTimeEquals(ComputeHash(path), expectedHash);
        }

        internal static bool PathsEqual(string left, string right)
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), comparison);
        }

        private static bool TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Trace.WriteLine($"Failed to remove update file {path}: {exception.Message}");
                return false;
            }
        }
    }
}
