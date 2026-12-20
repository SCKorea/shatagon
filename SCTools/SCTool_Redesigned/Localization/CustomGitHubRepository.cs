using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using NLog;
using SCTool_Redesigned.Update;
using SCTool_Redesigned.Utils;

namespace SCTool_Redesigned.Localization
{
    class CustomGitHubRepository : IDisposable
    {
        private static readonly Logger _logger = LogManager.GetCurrentClassLogger();
        private static IDictionary<string, GitRelease[]?> _cache = new Dictionary<string, GitRelease[]?>();

        private const string GitHubApiUrl = "https://api.github.com/repos";
        private readonly HttpClient _httpClient;
        private readonly CustomUpdateInfo.Factory _gitHubUpdateInfoFactory;

        private string _repoReleasesUrl;

        public string Name { get; }
        public string Repository { get; }
        public GitHubDownloadType DownloadType { get; }
        public bool AllowPreReleases { get; set; } = true;
        public string? AuthToken { get; set; }
        public IEnumerable<UpdateInfo>? UpdateReleases { get; private set; }

        public CustomGitHubRepository(HttpClient httpClient, GitHubDownloadType downloadType, CustomUpdateInfo.Factory gitHubUpdateInfoFactory, string name, string repository)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentNullException(nameof(name));
            if (string.IsNullOrWhiteSpace(repository))
                throw new ArgumentNullException(nameof(repository));

            Name = name;
            Repository = repository;
            DownloadType = downloadType;
            _httpClient = httpClient;
            _repoReleasesUrl = $"{GitHubApiUrl}/{repository}/releases?per_page=100";
            _gitHubUpdateInfoFactory = gitHubUpdateInfoFactory;
        }

        public void Dispose() { }

        public void ChangeReleasesUrl(string newReleasesUrl)
        {
            _repoReleasesUrl = newReleasesUrl;
        }

        public async Task<bool> UpdateAsync(CancellationToken cancellationToken)
        {
            using var requestMessage = buildRequestMessage(_repoReleasesUrl);
            using var response = await _httpClient.SendAsync(requestMessage, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            int rateRemain = 60;

            if (response.Headers.Contains("X-RateLimit-Remaining"))
            {
                rateRemain = int.Parse(response.Headers.GetValues("X-RateLimit-Remaining").First());
            }

            if (rateRemain >= 0)
            {
                var content = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

                _cache[_repoReleasesUrl] = JsonHelper.Read<GitRelease[]>(content);

                return true;
            }

            return false;
        }

        public async Task<GitRelease[]?> GetReleasesAsync(bool cache, CancellationToken cancellationToken)
        {
            if (!cache || !_cache.ContainsKey(_repoReleasesUrl))
            {
                await UpdateAsync(cancellationToken);
            }

            return _cache[_repoReleasesUrl];
        }

        public async Task<bool> CheckAsync(CancellationToken cancellationToken)
        {
            var cache = _cache;

            if (await UpdateAsync(cancellationToken))
            {
                return true;
            }

            _cache = cache;

            return false;
        }

        public async Task<IEnumerable<UpdateInfo>> RefreshUpdatesAsync(CancellationToken cancellationToken)
        {
            var releases = await GetAllAsync(cancellationToken).ConfigureAwait(false);
            UpdateReleases = SortAndFilterReleases(releases).ToList();
            return UpdateReleases;
        }

        public Task<string> DownloadAsync(UpdateInfo updateInfo, string downloadPath, CancellationToken cancellationToken, IDownloadProgress? downloadProgress) =>
            DownloadArchiveAsync(_httpClient, updateInfo.DownloadUrl, AuthToken, downloadPath, cancellationToken, downloadProgress);

        internal static async Task<string> DownloadArchiveAsync(HttpClient httpClient, string downloadUrl, string? authToken,
            string downloadPath, CancellationToken cancellationToken, IDownloadProgress? downloadProgress)
        {
            Directory.CreateDirectory(downloadPath);
            using var requestMessage = BuildDownloadRequestMessage(downloadUrl, authToken);
            using var response = await httpClient.SendAsync(requestMessage,
                HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            await using var contentStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            if (downloadProgress != null && response.Content.Headers.ContentLength.HasValue)
            {
                downloadProgress.ReportContentSize(response.Content.Headers.ContentLength.Value);
            }

            var rawFileName = response.Content.Headers.ContentDisposition?.FileNameStar
                ?? response.Content.Headers.ContentDisposition?.FileName;
            var safeFileName = string.IsNullOrWhiteSpace(rawFileName)
                ? $"localization-{Guid.NewGuid():N}.zip"
                : Path.GetFileName(rawFileName.Trim().Trim('"'));
            if (string.IsNullOrWhiteSpace(safeFileName))
            {
                safeFileName = $"localization-{Guid.NewGuid():N}.zip";
            }

            var tempFileName = Path.Combine(downloadPath, safeFileName);
            try
            {
                await using var fileStream = File.Create(tempFileName);
                if (downloadProgress != null)
                {
                    await contentStream.CopyToAsync(fileStream, 0x4000, cancellationToken,
                        new Progress<long>(downloadProgress.ReportDownloadedSize)).ConfigureAwait(false);
                }
                else
                {
                    await contentStream.CopyToAsync(fileStream, 0x4000, cancellationToken).ConfigureAwait(false);
                }
            }
            catch
            {
                if (File.Exists(tempFileName) && !FileUtils.DeleteFileNoThrow(tempFileName))
                    _logger.Warn($"Failed remove temporary file: {tempFileName}");
                throw;
            }
            return tempFileName;
        }

        public async Task<List<UpdateInfo>> GetAllAsync(CancellationToken cancellationToken)
        {
            var releases = await GetReleasesAsync(false, cancellationToken);

            if (releases != null && releases.Any())
            {
                var visibleReleases = AllowPreReleases ? releases : releases.Where(release =>
                    release.Draft != true && release.PreRelease != true);
                return DownloadType switch
                {
                    GitHubDownloadType.Assets => GetAssetUpdates(visibleReleases).ToList(),
                    GitHubDownloadType.Sources => GetSourceCodeUpdates(visibleReleases).ToList(),
                    _ => throw new NotSupportedException("Not supported download type"),
                };
            }
            return Enumerable.Empty<UpdateInfo>().ToList();
        }

        private IEnumerable<UpdateInfo> SortAndFilterReleases(IEnumerable<UpdateInfo> releases)
        {
            if (AllowPreReleases)
                return releases.OrderByDescending(v => v.GetVersion()).ThenByDescending(v => v.Released);
            return releases.Where(v => !v.PreRelease).OrderByDescending(v => v.GetVersion()).ThenByDescending(v => v.Released);
        }

        private IEnumerable<UpdateInfo> GetSourceCodeUpdates(IEnumerable<GitRelease> releases)
        {
            foreach (var r in releases)
            {
                var info = _gitHubUpdateInfoFactory.CreateWithDownloadSourceCode(r);
                if (info != null)
                    yield return info;
            }
        }

        private IEnumerable<UpdateInfo> GetAssetUpdates(IEnumerable<GitRelease> releases)
        {
            foreach (var r in releases)
            {
                var info = _gitHubUpdateInfoFactory.CreateWithDownloadAsset(r);
                if (info != null)
                    yield return info;
            }
        }

        private HttpRequestMessage buildRequestMessage(string requestUri)
        {
            var requestMessage = new HttpRequestMessage(HttpMethod.Get, requestUri);

            if (AuthToken != null && Uri.TryCreate(requestUri, UriKind.Absolute, out var uri) &&
                uri.Scheme == Uri.UriSchemeHttps && uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase))
            {
                requestMessage.Headers.Authorization = new AuthenticationHeaderValue("token", AuthToken);
            }

            return requestMessage;
        }

        private static HttpRequestMessage BuildDownloadRequestMessage(string requestUri, string? authToken)
        {
            var requestMessage = new HttpRequestMessage(HttpMethod.Get, requestUri);

            if (!string.IsNullOrEmpty(authToken) && Uri.TryCreate(requestUri, UriKind.Absolute, out var uri) &&
                uri.Scheme == Uri.UriSchemeHttps &&
                (uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase) ||
                 uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
                 uri.Host.Equals("codeload.github.com", StringComparison.OrdinalIgnoreCase)))
            {
                requestMessage.Headers.Authorization = new AuthenticationHeaderValue("token", authToken);
            }

            return requestMessage;
        }

        #region Git objects
        public class GitRelease
        {
            [JsonProperty("id")]
            public int? Id { get; private set; }
            [JsonProperty("name")]
            public string? Name { get; private set; }
            [JsonProperty("body")]
            public string? Body { get; }
            [JsonProperty("url")]
            public string? Url { get; }
            [JsonProperty("tag_name")]
            public string? TagName { get; }
            [JsonProperty("draft")]
            public bool? Draft { get; private set; }
            [JsonProperty("prerelease")]
            public bool? PreRelease { get; private set; }
            [JsonProperty("zipball_url")]
            public string? ZipUrl { get; }
            [JsonProperty("published_at")]
            public DateTimeOffset? Published { get; private set; }
            [JsonProperty("created_at")]
            public DateTimeOffset Created { get; private set; }
            [JsonProperty("assets")]
            public GitAsset[] Assets { get; private set; } = new GitAsset[0];

            [JsonConstructor]
            public GitRelease(string name, string body, string url, string tagName, string zipUrl)
            {
                Name = name;
                Body = body;
                Url = url;
                TagName = tagName;
                ZipUrl = zipUrl;
            }
        }

        public class GitAsset
        {
            [JsonProperty("name")]
            public string? Name { get; private set; }
            [JsonProperty("url")]
            public string? ApiUrl { get; private set; }
            [JsonProperty("browser_download_url")]
            public string? ZipUrl { get; private set; }
        }
        #endregion
    }
}
