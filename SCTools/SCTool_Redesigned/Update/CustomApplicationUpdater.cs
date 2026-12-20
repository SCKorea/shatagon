using System.IO;
using NLog;
using NSW.StarCitizen.Tools.Lib.Helpers;
using NSW.StarCitizen.Tools.Lib.Update;

namespace SCTool_Redesigned.Update
{
    public class CustomApplicationUpdater : IDisposable
    {
        private static readonly Logger _logger = LogManager.GetCurrentClassLogger();
        private readonly IUpdateRepository _updateRepository;
        private readonly IPackageVerifier _packageVerifier;
        private readonly string _executableDir;
        private readonly string _updatesStoragePath;
        private readonly string _downloadedExecutablePath;
        private readonly string _currentVersion;

        public interface IPackageVerifier
        {
            bool VerifyPackage(string path, string? expectedVersion = null);
        }

        public bool AllowPreReleases
        {
            get => _updateRepository.AllowPreReleases;
            set => _updateRepository.AllowPreReleases = value;
        }

        public CustomApplicationUpdater(IUpdateRepository updateRepository, string executableDir,
            IPackageVerifier packageVerifier)
        {
            if (updateRepository.CurrentVersion == null)
                throw new InvalidOperationException("update repository current version is not set");
            _updateRepository = updateRepository;
            _executableDir = executableDir;
            _packageVerifier = packageVerifier;
            _updatesStoragePath = Path.Combine(_executableDir, "updates");
            _downloadedExecutablePath = Path.Combine(_updatesStoragePath, CustomPackageVerifier.ExecutableName);
            _currentVersion = _updateRepository.CurrentVersion;
        }

        public void Dispose() => _updateRepository.Dispose();

        public async Task<UpdateInfo?> CheckForUpdateVersionAsync(CancellationToken cancellationToken)
        {
            if (UpdateProcessHelper.UpdateFailed)
                return null;

            if (!ReleaseVersion.TryParse(_currentVersion, out var currentVersion))
            {
                _logger.Warn($"Cannot compare current application version: {_currentVersion}");
                return null;
            }

            var releases = await _updateRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);
            UpdateInfo? newestUpdateInfo = null;
            var newestVersion = currentVersion;

            foreach (var release in releases)
            {
                if (!_updateRepository.AllowPreReleases && release.PreRelease)
                    continue;

                if (!ReleaseVersion.TryParse(release.GetVersion(), out var releaseVersion))
                {
                    _logger.Warn($"Ignoring release with an invalid version: {release.GetVersion()}");
                    continue;
                }

                if (releaseVersion > newestVersion)
                {
                    newestVersion = releaseVersion;
                    newestUpdateInfo = release;
                }
            }

            return newestUpdateInfo;
        }

        public async Task<string> DownloadVersionAsync(UpdateInfo version, CancellationToken cancellationToken, IDownloadProgress? downloadProgress)
        {
            if (!ReleaseVersion.IsNewer(version.GetVersion(), _currentVersion))
                throw new InvalidOperationException($"Refusing to download non-newer version {version.GetVersion()} over {_currentVersion}.");

            Directory.CreateDirectory(_updatesStoragePath);

            var downloadedFilePath = await _updateRepository.DownloadAsync(version, _updatesStoragePath, cancellationToken, downloadProgress!)
                .ConfigureAwait(false);
            if (!File.Exists(downloadedFilePath))
                throw new FileNotFoundException("The downloaded update executable was not found.", downloadedFilePath);

            var updatesDirectory = Path.GetFullPath(_updatesStoragePath);
            var downloadedFullPath = Path.GetFullPath(downloadedFilePath);
            var downloadedDirectory = Path.GetDirectoryName(downloadedFullPath);
            if (downloadedDirectory == null || !UpdateProcessHelper.PathsEqual(downloadedDirectory, updatesDirectory))
                throw new InvalidDataException("The downloaded update is outside the updates directory.");

            if (!string.Equals(Path.GetExtension(downloadedFullPath), ".exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The downloaded update is not an executable file.");

            if (!UpdateProcessHelper.PathsEqual(downloadedFullPath, _downloadedExecutablePath))
                throw new InvalidDataException("The downloaded asset is not Olisar.exe.");

            if (!_packageVerifier.VerifyPackage(_updatesStoragePath, version.GetVersion()))
                throw new InvalidDataException("The downloaded update does not contain a valid Olisar.exe executable.");

            return _downloadedExecutablePath;
        }

        public async Task<InstallUpdateStatus> ApplyUpdateAsync(UpdateInfo version, string downloadedExecutablePath, CancellationToken cancellationToken)
        {
            _logger.Info($"Applying bridge migration to Olisar version: {version.GetVersion()}");

            if (!ReleaseVersion.IsNewer(version.GetVersion(), _currentVersion) ||
                !File.Exists(downloadedExecutablePath) ||
                !UpdateProcessHelper.PathsEqual(downloadedExecutablePath, _downloadedExecutablePath))
            {
                _logger.Error($"Update package is missing or invalid: {downloadedExecutablePath}");
                CleanupUpdatesDirectory();
                return InstallUpdateStatus.ExtractFilesError;
            }

            var status = await UpdateProcessHelper.ApplyMigrationAsync(
                _executableDir, downloadedExecutablePath, version.GetVersion(), cancellationToken).ConfigureAwait(false);

            if (status != InstallUpdateStatus.Success)
            {
                _logger.Error($"Bridge migration failed with status {status}; cleaning up update staging.");
                CleanupUpdatesDirectory();
            }

            return status;
        }

        private void CleanupUpdatesDirectory()
        {
            var updatesDir = new DirectoryInfo(_updatesStoragePath);
            if (updatesDir.Exists)
                FileUtils.DeleteDirectoryNoThrow(updatesDir, true);
        }
    }
}
