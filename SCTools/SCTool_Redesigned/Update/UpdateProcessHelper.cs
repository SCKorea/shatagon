using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using SCTool_Redesigned.Utils;

namespace SCTool_Redesigned.Update
{
    internal static class UpdateProcessHelper
    {
        private const string UpdateHandoffArgument = "--update-handoff";
        private const string LegacyExecutableName = "Shatagon.exe";
        private const string InstalledExecutableName = "Olisar.exe";
        private const string BackupExecutableName = "Olisar.exe.old";
        private const string StagedExecutableName = "Olisar.exe.new";
        private const string FailedExecutableName = "Olisar.exe.failed";
        private const string StartupPipePrefix = "olisar-update-";

        internal static void HandleApplicationStartup(string[] args)
        {
            var executablePath = Environment.ProcessPath;
            var installDirectory = string.IsNullOrWhiteSpace(executablePath)
                ? null
                : Path.GetDirectoryName(executablePath);

            if (args.Length == 3 &&
                string.Equals(args[0], UpdateHandoffArgument, StringComparison.Ordinal) &&
                int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out var previousProcessId) &&
                previousProcessId > 0 &&
                IsStartupPipeName(args[2]))
            {
                var currentVersion = Assembly.GetExecutingAssembly().GetName().Version!.ToString(4);
                // Acknowledge before waiting so the previous process can exit cleanly.
                if (NotifyStartup(args[2], currentVersion) && !string.IsNullOrWhiteSpace(installDirectory))
                {
                    if (WaitForPreviousProcess(previousProcessId, installDirectory))
                    {
                        CleanupAfterUpdate(installDirectory);
                    }
                }
                return;
            }

            if (!string.IsNullOrWhiteSpace(installDirectory))
            {
                TryDeleteFile(Path.Combine(installDirectory, "update.bat"));
                TryDeleteFile(Path.Combine(installDirectory, BackupExecutableName));
                TryDeleteFile(Path.Combine(installDirectory, StagedExecutableName));
                TryDeleteFile(Path.Combine(installDirectory, FailedExecutableName));
            }
        }

        internal static async Task<InstallUpdateStatus> ApplyUpdateAsync(
            string installDirectory,
            string downloadedExecutablePath,
            string expectedVersion,
            CancellationToken cancellationToken)
        {
            var targetPath = Path.Combine(installDirectory, InstalledExecutableName);
            var backupPath = Path.Combine(installDirectory, BackupExecutableName);
            var stagedPath = Path.Combine(installDirectory, StagedExecutableName);

            var currentExecutable = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(currentExecutable) || !File.Exists(currentExecutable) ||
                !PathsEqual(currentExecutable, targetPath))
            {
                Trace.WriteLine($"Self-update requires running {InstalledExecutableName} directly (current: {currentExecutable}).");
                return InstallUpdateStatus.InvalidPackage;
            }

            if (!File.Exists(downloadedExecutablePath))
                return InstallUpdateStatus.InvalidPackage;

            var expectedLength = new FileInfo(downloadedExecutablePath).Length;
            if (expectedLength <= 0)
                return InstallUpdateStatus.InvalidPackage;

            var expectedHash = ComputeHash(downloadedExecutablePath);

            // Preload every assembly used during swap/launch/rollback before renaming the single-file bundle.
            PreloadSwapDependencies();

            // Stage inside the install directory so swap renames stay on the same volume.
            try
            {
                File.Copy(downloadedExecutablePath, stagedPath, true);
                if (!FilesMatch(stagedPath, expectedLength, expectedHash))
                {
                    TryDeleteFile(stagedPath);
                    return InstallUpdateStatus.InvalidPackage;
                }
            }
            catch (Exception exception)
            {
                Trace.WriteLine($"Failed to stage update executable: {exception}");
                TryDeleteFile(stagedPath);
                return InstallUpdateStatus.ReplaceFailed;
            }

            var movedOriginalToBackup = false;
            var movedStagedToTarget = false;
            try
            {
                if (File.Exists(backupPath))
                    File.Delete(backupPath);

                // Windows allows renaming a running executable within the same directory.
                File.Move(targetPath, backupPath);
                movedOriginalToBackup = true;

                // Brief retry handles transient Windows Defender real-time scan locks on the newly staged executable.
                await MoveFileWithRetryAsync(stagedPath, targetPath, attempts: 10, delayMs: 200).ConfigureAwait(false);
                movedStagedToTarget = true;

                if (!FilesMatch(targetPath, expectedLength, expectedHash))
                    throw new IOException("The replaced executable failed hash verification.");
            }
            catch (Exception exception)
            {
                Trace.WriteLine($"Failed to swap update executable: {exception}");
                TryDeleteFile(stagedPath);
                if (movedOriginalToBackup)
                    await RollbackExecutableAsync(backupPath, targetPath, movedStagedToTarget).ConfigureAwait(false);
                return InstallUpdateStatus.ReplaceFailed;
            }

            try
            {
                var launched = await LaunchAndVerifyUpdatedProcessAsync(targetPath, installDirectory, expectedVersion, cancellationToken)
                    .ConfigureAwait(false);
                if (launched)
                    return InstallUpdateStatus.Success;
            }
            catch (Exception exception)
            {
                Trace.WriteLine($"Unexpected failure while launching updated application: {exception}");
            }

            await RollbackExecutableAsync(backupPath, targetPath, targetWasReplaced: true).ConfigureAwait(false);
            return InstallUpdateStatus.LaunchFailed;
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
                var pipeName = CreateStartupPipeName();
                using var startupPipe = CreateStartupPipe(pipeName);
                var startInfo = new ProcessStartInfo
                {
                    FileName = executablePath,
                    WorkingDirectory = installDirectory,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                startInfo.ArgumentList.Add(UpdateHandoffArgument);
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
                Trace.WriteLine($"Failed to launch updated application: {exception}");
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

        private static async Task RollbackExecutableAsync(string backupPath, string targetPath, bool targetWasReplaced)
        {
            var failedPath = Path.Combine(Path.GetDirectoryName(targetPath)!, FailedExecutableName);
            for (var attempt = 0; attempt < 20; attempt++)
            {
                try
                {
                    if (targetWasReplaced && File.Exists(targetPath))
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

                    if (File.Exists(backupPath))
                        File.Move(backupPath, targetPath);

                    TryDeleteFile(failedPath);
                    return;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    Trace.WriteLine($"Update rollback attempt {attempt + 1} failed: {exception.Message}");
                    await Task.Delay(250).ConfigureAwait(false);
                }
            }
        }

        private static bool WaitForPreviousProcess(int processId, string installDirectory)
        {
            if (processId == Environment.ProcessId)
                return false;

            var targetPath = Path.Combine(installDirectory, InstalledExecutableName);
            var backupPath = Path.Combine(installDirectory, BackupExecutableName);
            var legacyPath = Path.Combine(installDirectory, LegacyExecutableName);

            try
            {
                using var previousProcess = Process.GetProcessById(processId);
                var previousPath = previousProcess.MainModule?.FileName;
                if (string.IsNullOrWhiteSpace(previousPath))
                    return false;

                if (!PathsEqual(previousPath, targetPath) &&
                    !PathsEqual(previousPath, backupPath) &&
                    !PathsEqual(previousPath, legacyPath))
                {
                    // Previous process already exited and PID was reused.
                    return true;
                }

                return previousProcess.WaitForExit(TimeSpan.FromSeconds(30));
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
                Trace.WriteLine($"Failed while waiting for previous application to exit: {exception}");
                return false;
            }
        }

        private static void CleanupAfterUpdate(string installDirectory)
        {
            var backupPath = Path.Combine(installDirectory, BackupExecutableName);
            var updatesDirectory = Path.Combine(installDirectory, "updates");

            TryDeleteFile(Path.Combine(installDirectory, "update.bat"));
            TryDeleteFile(Path.Combine(installDirectory, StagedExecutableName));
            TryDeleteFile(Path.Combine(installDirectory, FailedExecutableName));

            for (var attempt = 0; attempt < 20; attempt++)
            {
                var backupGone = !File.Exists(backupPath) || TryDeleteFile(backupPath);
                var updatesGone = !Directory.Exists(updatesDirectory) || TryDeleteDirectory(updatesDirectory);
                if (backupGone && updatesGone)
                    return;

                Thread.Sleep(250);
            }
        }

        private static string CreateStartupPipeName() => StartupPipePrefix + Guid.NewGuid().ToString("N");

        private static bool IsStartupPipeName(string name) =>
            name.StartsWith(StartupPipePrefix, StringComparison.Ordinal) &&
            Guid.TryParseExact(name[StartupPipePrefix.Length..], "N", out _);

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

        private static bool TryDeleteDirectory(string path)
        {
            try
            {
                if (Directory.Exists(path))
                    Directory.Delete(path, true);
                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Trace.WriteLine($"Failed to remove update directory {path}: {exception.Message}");
                return false;
            }
        }
    }
}
