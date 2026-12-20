using System;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using NLog;
using SCTool_Redesigned.Global;
using SCTool_Redesigned.Utils;
using SCTool_Redesigned.Update;

namespace SCTool_Redesigned.Localization
{
    internal sealed record LocalizationInstallOptions(
        string OfficialLanguage,
        bool VariantEnabled,
        bool RequireSingleEntryAsset);

    public class CustomLocalizationInstaller : ILocalizationInstaller
    {
        private static readonly Logger _logger = LogManager.GetCurrentClassLogger();
        internal static Func<LocalizationInstallOptions>? DefaultOptionsProvider { get; set; }
        private readonly Func<LocalizationInstallOptions> _optionsProvider;

        public CustomLocalizationInstaller()
            : this(() => (DefaultOptionsProvider ?? throw new InvalidOperationException("Localization install options provider is not configured."))())
        {
        }

        internal CustomLocalizationInstaller(Func<LocalizationInstallOptions> optionsProvider)
        {
            _optionsProvider = optionsProvider ?? throw new ArgumentNullException(nameof(optionsProvider));
        }

        public InstallStatus Install(string zipFileName, string destinationFolder)
        {
            if (!Directory.Exists(destinationFolder))
            {
                _logger.Error($"Install directory is not exist: {destinationFolder}");
                return InstallStatus.FileError;
            }

            DirectoryInfo? unpackDataDir = null;
            DirectoryInfo? backupDataDir = null;
            var dataPathDir = new DirectoryInfo(GameConstants.GetDataFolderPath(destinationFolder));
            var dataFolderReplaced = false;
            var installationCompleted = false;

            try
            {
                var options = _optionsProvider();
                var unpackDataDirPath = Path.Combine(destinationFolder, "temp_" + Path.GetRandomFileName());
                unpackDataDir = Directory.CreateDirectory(unpackDataDirPath);

                if (!Unpack(zipFileName, unpackDataDir.FullName, options))
                {
                    _logger.Error($"Failed unpack install package to: {unpackDataDirPath}");
                    return InstallStatus.PackageError;
                }

                if (dataPathDir.Exists)
                {
                    var backupDataDirPath = Path.Combine(destinationFolder, "backup_" + Path.GetRandomFileName());

                    Directory.Move(dataPathDir.FullName, backupDataDirPath);
                    backupDataDir = new DirectoryInfo(backupDataDirPath);
                }

                Directory.Move(GameConstants.GetDataFolderPath(unpackDataDir.FullName), dataPathDir.FullName);
                dataFolderReplaced = true;

                var userConifgPath = GameConstants.GetUserConfigPath(destinationFolder);

                if (!PatchLanguageManager.Enable(userConifgPath, options.OfficialLanguage))
                {
                    _logger.Error($"Failed to set the selected language in user.cfg: {userConifgPath}");
                    return InstallStatus.FileError;
                }

                if (backupDataDir != null)
                {
                    FileUtils.DeleteDirectoryNoThrow(backupDataDir, true);
                    backupDataDir = null;
                }

                installationCompleted = true;
            }
            catch (CryptographicException e)
            {
                _logger.Error(e, "Exception during verify core");
                _logger.Error(e.Message);

                return InstallStatus.VerifyError;
            }
            catch (IOException e)
            {
                _logger.Error(e, "I/O exception during install");
                _logger.Error(e.Message);

                return InstallStatus.FileError;
            }
            catch (Exception e)
            {
                _logger.Error(e, "Unexpected exception during install");
                _logger.Error(e.Message);

                return InstallStatus.UnknownError;
            }
            finally
            {
                if (unpackDataDir != null)
                {
                    FileUtils.DeleteDirectoryNoThrow(unpackDataDir, true);
                }
                if (backupDataDir != null)
                {
                    RestoreDirectory(backupDataDir, dataPathDir);
                }
                else if (dataFolderReplaced && !installationCompleted && Directory.Exists(dataPathDir.FullName))
                {
                    FileUtils.DeleteDirectoryNoThrow(dataPathDir, true);
                }
            }

            return InstallStatus.Success;
        }

        public UninstallStatus Uninstall(string destinationFolder)
        {
            if (!Directory.Exists(destinationFolder))
            {
                return UninstallStatus.Failed;
            }

            var userConifgPath = GameConstants.GetUserConfigPath(destinationFolder);

            if (File.Exists(userConifgPath))
            {
                if (!PatchLanguageManager.Disable(userConifgPath))
                {
                    _logger.Error($"Failed to reset the selected language in user.cfg: {userConifgPath}");
                    return UninstallStatus.Failed;
                }
            }

            var result = UninstallStatus.Success;
            var dataPathDir = new DirectoryInfo(GameConstants.GetDataFolderPath(destinationFolder));

            if (dataPathDir.Exists && !FileUtils.DeleteDirectoryNoThrow(dataPathDir, true))
                result = UninstallStatus.Partial;

            return result;
        }

        public LocalizationInstallationType GetInstallationType(string destinationFolder)
        {
            if (!Directory.Exists(destinationFolder))
            {
                return LocalizationInstallationType.None;
            }

            if (!Directory.Exists(GameConstants.GetDataFolderPath(destinationFolder)))
            {
                return LocalizationInstallationType.None;
            }

            var userConifgPath = GameConstants.GetUserConfigPath(destinationFolder);

            if (!File.Exists(userConifgPath))
            {
                return LocalizationInstallationType.Disabled;
            }

            return PatchLanguageManager.IsEnabled(userConifgPath)
                ? LocalizationInstallationType.Enabled
                : LocalizationInstallationType.Disabled;
        }

        public LocalizationInstallationType RevertLocalization(string destinationFolder)
        {
            var userConifgPath = GameConstants.GetUserConfigPath(destinationFolder);

            if (!File.Exists(userConifgPath))
            {
                return LocalizationInstallationType.None;
            }

            if (PatchLanguageManager.IsEnabled(userConifgPath))
            {
                return PatchLanguageManager.Disable(userConifgPath)
                    ? LocalizationInstallationType.Disabled
                    : GetInstallationType(destinationFolder);
            }
            else
            {
                var options = _optionsProvider();
                return PatchLanguageManager.Enable(userConifgPath, options.OfficialLanguage)
                    ? LocalizationInstallationType.Enabled
                    : GetInstallationType(destinationFolder);
            }
        }

        private static bool Unpack(string zipFileName, string destinationFolder, LocalizationInstallOptions options)
        {
            using var archive = ZipFile.OpenRead(zipFileName);
            var language = options.OfficialLanguage;
            var target = $"data/Localization/{language}/global.ini";
            var variantEnabled = options.VariantEnabled;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var selected = new List<(string Relative, ZipArchiveEntry Entry)>();
            var matches = 0;
            var newAsset = archive.Entries.Count == 1 &&
                archive.Entries[0].FullName.Equals(target, StringComparison.Ordinal);
            if (options.RequireSingleEntryAsset && !newAsset)
            {
                _logger.Error($"Variant ZIP must contain only {target}: {zipFileName}");
                return false;
            }

            foreach (var entry in archive.Entries)
            {
                var name = entry.FullName;
                var segments = name.Split('/');
                if (name.StartsWith('/') || name.Contains('\\') || name.Contains(':') ||
                    segments.Any(segment => segment == ".." || segment == ".") || !seen.Add(name))
                {
                    _logger.Error($"Unsafe or duplicate ZIP entry: {name}");
                    return false;
                }
                if (newAsset)
                {
                    if (entry.Length > 150L * 1024 * 1024)
                        return false;
                    selected.Add((target, entry));
                    matches++;
                    break;
                }

                // Historical and non-variant source ZIPs have either a repository root directory or start at data/.
                if (segments.Length < 2 || string.IsNullOrWhiteSpace(segments[0]))
                    continue;
                var relative = name.StartsWith("data/", StringComparison.OrdinalIgnoreCase)
                    ? name : name.Substring(segments[0].Length + 1);
                if (relative.Equals(target, StringComparison.OrdinalIgnoreCase))
                    matches++;
                if (string.IsNullOrEmpty(entry.Name) ||
                    !relative.StartsWith("data/", StringComparison.OrdinalIgnoreCase) ||
                    (variantEnabled && !relative.Equals(target, StringComparison.OrdinalIgnoreCase)))
                    continue;
                var destination = variantEnabled ? target : relative;
                if (!destinations.Add(destination) || entry.Length > 150L * 1024 * 1024)
                    return false;
                selected.Add((destination, entry));
            }

            var globalEntry = selected.SingleOrDefault(pair =>
                pair.Relative.Equals(target, StringComparison.OrdinalIgnoreCase)).Entry;
            if (matches != 1 || globalEntry == null || globalEntry.Length == 0)
            {
                _logger.Error($"ZIP must contain one valid {target}: {zipFileName}");
                return false;
            }
            foreach (var (relative, entry) in selected)
            {
                var output = Path.Combine(destinationFolder, Path.Combine(relative.Split('/')));
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                entry.ExtractToFile(output);
            }
            return true;
        }

        private static void RestoreDirectory(DirectoryInfo dir, DirectoryInfo destDir)
        {
            if (dir.Exists)
            {
                try
                {
                    FileUtils.DeleteDirectoryNoThrow(destDir, true);
                    Directory.Move(dir.FullName, destDir.FullName);
                }
                catch (Exception e)
                {
                    _logger.Error(e, $"Unable restore data from directory: {dir.FullName}");
                    _logger.Error(e.Message);

                    FileUtils.DeleteDirectoryNoThrow(dir, true);
                }
            }
        }
    }
}
