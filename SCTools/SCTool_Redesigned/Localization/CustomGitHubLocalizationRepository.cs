using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using SCTool_Redesigned.Update;

namespace SCTool_Redesigned.Localization
{
    public class CustomGitHubLocalizationRepository
    {
        private readonly HttpClient _httpClient;
        private readonly string _repository;

        public string Name { get; }
        public string Repository => _repository;
        public string? AuthToken { get; set; }

        public CustomGitHubLocalizationRepository(HttpClient httpClient, string name, string repository, ILocalizationInstaller? installer = null)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentNullException(nameof(name));
            if (string.IsNullOrWhiteSpace(repository))
                throw new ArgumentNullException(nameof(repository));

            Name = name;
            _httpClient = httpClient;
            _repository = repository;
            Installer = installer ?? new CustomLocalizationInstaller();
        }

        private LocalizationReleaseClient ReleaseClient => new(_httpClient, _repository, AuthToken);

        internal Task<LocalizationRelease> LoadFeaturesAsync(CustomUpdateInfo info, CancellationToken cancellationToken)
        {
            var assets = info.Assets.Select(asset => new ReleaseAsset(asset.Name ?? "", asset.ApiUrl, asset.ZipUrl)).ToArray();
            return ReleaseClient.LoadAsync(new LocalizationReleaseInfo(info.TagName, info.DownloadUrl, assets), cancellationToken);
        }

        internal Task<PreparedLocalization> PrepareFeaturesAsync(LocalizationRelease release,
            IEnumerable<string> features, string downloadPath, CancellationToken cancellationToken, IDownloadProgress? progress)
        {
            return ReleaseClient.PrepareAsync(release, features, downloadPath, cancellationToken, update =>
            {
                if (update.Downloaded == 0) progress?.ReportContentSize(update.Total ?? 0);
                progress?.ReportDownloadedSize(update.Downloaded);
            });
        }

        public Task<string> DownloadAsync(UpdateInfo updateInfo, string downloadPath,
            CancellationToken cancellationToken, IDownloadProgress? downloadProgress)
        {
            return CustomGitHubRepository.DownloadArchiveAsync(
                _httpClient, updateInfo.DownloadUrl, AuthToken, downloadPath, cancellationToken, downloadProgress);
        }

        public ILocalizationInstaller Installer { get; }
    }
}
