using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using SCTool_Redesigned.Global;
using SCTool_Redesigned.Localization;
using SCTool_Redesigned.Settings;
using SCTool_Redesigned.Update;
using SCTool_Redesigned.Utils;

internal static class Runner
{
    private static int _passed;

    public static async Task<int> Main()
    {
        var root = Path.Combine(Path.GetTempPath(), "shatagon-patch-workflow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await RunAsync("Korean first install, feature-composed update, rollback, toggle, and uninstall",
                () => VerifyKoreanWorkflowAsync(Path.Combine(root, "korean")));
            await RunAsync("Non-Korean (Russian) first install, update, toggle, and uninstall via source archive",
                () => VerifyNonKoreanWorkflowAsync(Path.Combine(root, "russian"), "русский", "n1ghter/sc_ru"));
            await RunAsync("Non-Korean (Simplified Chinese) download safety and installation",
                () => VerifyChineseAndDownloadSafetyAsync(Path.Combine(root, "chinese")));
            Run("GameFolders and GameInfo discovery",
                () => VerifyGameFolders(Path.Combine(root, "gamefolders")));
            Run("Legacy settings.json and scheduled UpdateInfo JSON compatibility",
                () => VerifySerializationCompatibility(Path.Combine(root, "serialization")));

            Console.WriteLine($"PASS: {_passed} patch workflow regression checks");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
        finally
        {
            FileUtils.DeleteDirectoryNoThrow(new DirectoryInfo(root), true);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Run(string name, Action test)
    {
        test();
        _passed++;
        Console.WriteLine("PASS " + name);
    }

    private static async Task RunAsync(string name, Func<Task> test)
    {
        await test();
        _passed++;
        Console.WriteLine("PASS " + name);
    }

    private static async Task VerifyKoreanWorkflowAsync(string workDir)
    {
        var gameModeDir = Path.Combine(workDir, "StarCitizen", "LIVE");
        var downloadDir = Path.Combine(workDir, "downloads");
        Directory.CreateDirectory(gameModeDir);
        Directory.CreateDirectory(downloadDir);

        var userCfgPath = GameConstants.GetUserConfigPath(gameModeDir);
        File.WriteAllText(userCfgPath, "r_DisplayInfo = 1\r\nsys_languages = english\r\n", new UTF8Encoding(false));

        var v1Base = LocalizationComposer.WriteIni([new("ui_Title", "스타 시티즌 v1"), new("item_Ship", "글라디우스")]);
        var v1Feature = LocalizationComposer.WriteIni([new("item_Ship", " (Gladius)")]);
        var v2Base = LocalizationComposer.WriteIni([new("ui_Title", "스타 시티즌 v2"), new("item_Ship", "글라디우스")]);
        var v2Feature = LocalizationComposer.WriteIni([new("item_Ship", " (Gladius MK2)")]);

        var v1Release = BuildModernReleaseFixture("1.0.0", v1Base, v1Feature);
        var v2Release = BuildModernReleaseFixture("1.1.0", v2Base, v2Feature);

        var handler = new FakeGitHubHandler();
        v1Release.Register(handler);
        v2Release.Register(handler);

        using var http = new HttpClient(handler);
        var installer = new CustomLocalizationInstaller(() => new LocalizationInstallOptions(
            "korean_(south_korea)", VariantEnabled: true, RequireSingleEntryAsset: true));
        var repo = new CustomGitHubLocalizationRepository(http, "한국어", "sckorea/sc_ko", installer)
        {
            AuthToken = "test-token"
        };

        // 1. First install (v1.0.0 with feature "ship_en")
        var loadedV1 = await repo.LoadFeaturesAsync(v1Release.UpdateInfo, CancellationToken.None);
        var progressV1 = new RecordingProgress();
        var preparedV1 = await repo.PrepareFeaturesAsync(loadedV1, ["ship_en"], downloadDir, CancellationToken.None, progressV1);
        Check(progressV1.DownloadedReports > 0, "Download progress was not reported for Korean release");

        var installV1 = repo.Installer.Install(preparedV1.ZipPath, gameModeDir);
        Check(installV1 == InstallStatus.Success, $"Korean first install failed: {installV1}");
        var globalIniPath = Path.Combine(gameModeDir, "data", "Localization", "korean_(south_korea)", "global.ini");
        Check(File.Exists(globalIniPath), "Korean global.ini was not installed");
        var contentV1 = File.ReadAllText(globalIniPath, Encoding.UTF8);
        Check(contentV1.Contains("ui_Title=스타 시티즌 v1", StringComparison.Ordinal) &&
              contentV1.Contains("item_Ship=글라디우스 (Gladius)", StringComparison.Ordinal),
            "Korean v1 composed content mismatch");
        Check(repo.Installer.GetInstallationType(gameModeDir) == LocalizationInstallationType.Enabled,
            "Korean installation should be Enabled after first install");
        var cfgAfterV1 = File.ReadAllText(userCfgPath, Encoding.UTF8);
        Check(cfgAfterV1.Contains("r_DisplayInfo = 1", StringComparison.Ordinal) &&
              cfgAfterV1.Contains("g_language=korean_(south_korea)", StringComparison.Ordinal) &&
              cfgAfterV1.Contains("g_languageAudio=english", StringComparison.Ordinal),
            "user.cfg did not preserve existing setting or apply Korean language");
        Check(Directory.GetDirectories(gameModeDir, "temp_*").Length == 0 &&
              Directory.GetDirectories(gameModeDir, "backup_*").Length == 0,
            "Temporary or backup folders remained after Korean first install");

        // 2. Disable & re-enable toggle
        Check(repo.Installer.RevertLocalization(gameModeDir) == LocalizationInstallationType.Disabled,
            "Korean disable toggle failed");
        Check(repo.Installer.GetInstallationType(gameModeDir) == LocalizationInstallationType.Disabled,
            "Korean state should be Disabled");
        Check(repo.Installer.RevertLocalization(gameModeDir) == LocalizationInstallationType.Enabled,
            "Korean re-enable toggle failed");
        Check(repo.Installer.GetInstallationType(gameModeDir) == LocalizationInstallationType.Enabled,
            "Korean state should be Enabled after re-enable");

        // 3. Rollback on invalid update package (must preserve v1 data)
        var invalidZip = Path.Combine(downloadDir, "invalid.zip");
        CreateZip(invalidZip, [("not_data/readme.txt", Encoding.UTF8.GetBytes("bad"))]);
        var invalidResult = repo.Installer.Install(invalidZip, gameModeDir);
        Check(invalidResult == InstallStatus.PackageError, $"Invalid package should return PackageError, got {invalidResult}");
        Check(File.ReadAllText(globalIniPath, Encoding.UTF8) == contentV1,
            "Invalid update package corrupted previously installed Korean data");

        // 4. Update over disabled state (v1.0.0 -> v1.1.0, base only without optional feature)
        Check(repo.Installer.RevertLocalization(gameModeDir) == LocalizationInstallationType.Disabled,
            "Disable before update failed");
        var loadedV2 = await repo.LoadFeaturesAsync(v2Release.UpdateInfo, CancellationToken.None);
        var preparedV2 = await repo.PrepareFeaturesAsync(loadedV2, [], downloadDir, CancellationToken.None, null);
        var installV2 = repo.Installer.Install(preparedV2.ZipPath, gameModeDir);
        Check(installV2 == InstallStatus.Success, $"Korean update failed: {installV2}");
        var contentV2 = File.ReadAllText(globalIniPath, Encoding.UTF8);
        Check(contentV2.Contains("ui_Title=스타 시티즌 v2", StringComparison.Ordinal) &&
              contentV2.Contains("item_Ship=글라디우스", StringComparison.Ordinal) &&
              !contentV2.Contains("Gladius", StringComparison.Ordinal),
            "Korean v2 update did not replace v1 content cleanly");
        Check(repo.Installer.GetInstallationType(gameModeDir) == LocalizationInstallationType.Enabled,
            "Updating over a disabled install should leave localization Enabled");
        Check(Directory.GetDirectories(gameModeDir, "temp_*").Length == 0 &&
              Directory.GetDirectories(gameModeDir, "backup_*").Length == 0,
            "Temporary or backup folders remained after Korean update");

        // 5. Uninstall + user.cfg cleanup (matching installProgress.xaml.cs flow)
        var uninstallResult = repo.Installer.Uninstall(gameModeDir);
        Check(uninstallResult == UninstallStatus.Success, $"Korean uninstall failed: {uninstallResult}");
        Check(PatchLanguageManager.RemoveLanguage(userCfgPath), "RemoveLanguage failed during uninstall");
        Check(!Directory.Exists(GameConstants.GetDataFolderPath(gameModeDir)), "data folder still exists after uninstall");
        Check(repo.Installer.GetInstallationType(gameModeDir) == LocalizationInstallationType.None,
            "InstallationType should be None after uninstall");
        var cfgAfterUninstall = File.ReadAllText(userCfgPath, Encoding.UTF8);
        Check(cfgAfterUninstall.Contains("r_DisplayInfo = 1", StringComparison.Ordinal),
            "Existing user setting was lost during uninstall");
        Check(!cfgAfterUninstall.Contains("g_language=", StringComparison.OrdinalIgnoreCase) &&
              !cfgAfterUninstall.Contains("sys_languages", StringComparison.OrdinalIgnoreCase),
            "g_language or sys_languages remained in user.cfg after uninstall");

        // 6. Uninstall on non-existent directory fails cleanly
        Check(repo.Installer.Uninstall(Path.Combine(workDir, "missing")) == UninstallStatus.Failed,
            "Uninstall on missing directory should return Failed");
    }

    private static async Task VerifyNonKoreanWorkflowAsync(string workDir, string displayName, string repoSlug)
    {
        var settings = new AppSettings();
        var officialLang = settings.GetOfficialLanauages()[displayName];
        var source = LocalizationSource.DefaultRussian;
        Check(source.Name == displayName && source.Repository == repoSlug && !source.HasVariant,
            $"{displayName} should be non-variant (HasVariant == false)");
        Check(!LocalizationSource.DefaultChinese.HasVariant && !LocalizationSource.DefaultPolish.HasVariant &&
              !LocalizationSource.DefaultUkrainian.HasVariant && LocalizationSource.DefaultKorean.HasVariant,
            "Default language sources should keep variant/non-variant flags");

        var gameModeDir = Path.Combine(workDir, "StarCitizen", "LIVE");
        var downloadDir = Path.Combine(workDir, "downloads");
        Directory.CreateDirectory(gameModeDir);
        Directory.CreateDirectory(downloadDir);

        var v1ZipBytes = CreateZipBytes([
            ("sc_ru-1.0.0/data/Localization/" + officialLang + "/global.ini", Encoding.UTF8.GetBytes("ui_Title=Звездный гражданин v1\n")),
            ("sc_ru-1.0.0/data/Localization/" + officialLang + "/extra.txt", Encoding.UTF8.GetBytes("v1-extra")),
            ("sc_ru-1.0.0/README.md", Encoding.UTF8.GetBytes("ignored outside data"))
        ]);
        var v2ZipBytes = CreateZipBytes([
            ("sc_ru-2.0.0/data/Localization/" + officialLang + "/global.ini", Encoding.UTF8.GetBytes("ui_Title=Звездный гражданин v2\n"))
        ]);

        var releasesJson = JsonConvert.SerializeObject(new[]
        {
            new
            {
                id = 1, name = "1.0.0", tag_name = "1.0.0", draft = false, prerelease = false,
                published_at = "2026-10-01T00:00:00Z", created_at = "2026-10-01T00:00:00Z",
                zipball_url = $"https://codeload.github.com/{repoSlug}/legacy.zip/refs/tags/1.0.0",
                assets = Array.Empty<object>()
            },
            new
            {
                id = 2, name = "2.0.0", tag_name = "2.0.0", draft = false, prerelease = false,
                published_at = "2026-10-10T00:00:00Z", created_at = "2026-10-10T00:00:00Z",
                zipball_url = $"https://codeload.github.com/{repoSlug}/legacy.zip/refs/tags/2.0.0",
                assets = Array.Empty<object>()
            }
        });

        var handler = new FakeGitHubHandler();
        handler.AddJson($"https://api.github.com/repos/{repoSlug}/releases?per_page=100", releasesJson);
        handler.AddBinary($"https://codeload.github.com/{repoSlug}/legacy.zip/refs/tags/1.0.0", v1ZipBytes, "sc_ru-1.0.0.zip");
        handler.AddBinary($"https://codeload.github.com/{repoSlug}/legacy.zip/refs/tags/2.0.0", v2ZipBytes, "sc_ru-2.0.0.zip");

        using var http = new HttpClient(handler);
        using var listingRepo = new CustomGitHubRepository(http, GitHubDownloadType.Sources,
            CustomUpdateInfo.Factory.NewWithVersionByName(), displayName, repoSlug)
        {
            AllowPreReleases = false
        };

        var releases = (await listingRepo.RefreshUpdatesAsync(CancellationToken.None)).ToArray();
        Check(releases.Select(r => r.TagName).SequenceEqual(["2.0.0", "1.0.0"]),
            "Non-Korean release listing order mismatch");

        var installer = new CustomLocalizationInstaller(() => new LocalizationInstallOptions(
            officialLang, VariantEnabled: false, RequireSingleEntryAsset: false));
        var locRepo = new CustomGitHubLocalizationRepository(http, displayName, repoSlug, installer);

        // 1. First install (v1.0.0)
        var progress = new RecordingProgress();
        var v1Path = await locRepo.DownloadAsync(releases[1], downloadDir, CancellationToken.None, progress);
        Check(progress.TotalSize == v1ZipBytes.Length && progress.LastDownloaded == v1ZipBytes.Length,
            "Non-Korean download progress mismatch");
        Check(locRepo.Installer.Install(v1Path, gameModeDir) == InstallStatus.Success,
            "Non-Korean v1 first install failed");

        var globalIniPath = Path.Combine(gameModeDir, "data", "Localization", officialLang, "global.ini");
        var extraPath = Path.Combine(gameModeDir, "data", "Localization", officialLang, "extra.txt");
        Check(File.ReadAllText(globalIniPath, Encoding.UTF8).Contains("v1", StringComparison.Ordinal),
            "Non-Korean v1 global.ini missing");
        Check(File.Exists(extraPath), "Non-Korean extra file under data/ was not extracted");
        Check(!File.Exists(Path.Combine(gameModeDir, "README.md")), "File outside data/ should not be extracted");
        Check(locRepo.Installer.GetInstallationType(gameModeDir) == LocalizationInstallationType.Enabled,
            "Non-Korean state should be Enabled");
        Check(File.ReadAllText(GameConstants.GetUserConfigPath(gameModeDir), Encoding.UTF8)
            .Contains($"g_language={officialLang}", StringComparison.Ordinal),
            "user.cfg was not updated with non-Korean language");

        // 2. Update (v1.0.0 -> v2.0.0)
        var v2Path = await locRepo.DownloadAsync(releases[0], downloadDir, CancellationToken.None, null);
        Check(locRepo.Installer.Install(v2Path, gameModeDir) == InstallStatus.Success,
            "Non-Korean v2 update failed");
        Check(File.ReadAllText(globalIniPath, Encoding.UTF8).Contains("v2", StringComparison.Ordinal),
            "Non-Korean v2 global.ini not updated");
        Check(!File.Exists(extraPath), "Stale file from v1 was not removed on v2 update");

        // 3. Toggle & Uninstall
        Check(locRepo.Installer.RevertLocalization(gameModeDir) == LocalizationInstallationType.Disabled,
            "Non-Korean disable failed");
        Check(locRepo.Installer.RevertLocalization(gameModeDir) == LocalizationInstallationType.Enabled,
            "Non-Korean re-enable failed");
        Check(locRepo.Installer.Uninstall(gameModeDir) == UninstallStatus.Success,
            "Non-Korean uninstall failed");
        Check(PatchLanguageManager.RemoveLanguage(GameConstants.GetUserConfigPath(gameModeDir)),
            "Non-Korean user.cfg cleanup failed");
        Check(locRepo.Installer.GetInstallationType(gameModeDir) == LocalizationInstallationType.None,
            "Non-Korean state should be None after uninstall");
    }

    private static async Task VerifyChineseAndDownloadSafetyAsync(string workDir)
    {
        var settings = new AppSettings();
        var officialLang = settings.GetOfficialLanauages()["简体中文"];
        var gameModeDir = Path.Combine(workDir, "StarCitizen", "PTU");
        var downloadDir = Path.Combine(workDir, "downloads");
        Directory.CreateDirectory(gameModeDir);
        Directory.CreateDirectory(downloadDir);

        // Archive without Content-Disposition filename and direct data/ prefix
        var zhZipBytes = CreateZipBytes([
            ($"data/Localization/{officialLang}/global.ini", Encoding.UTF8.GetBytes("ui_Title=星际公民\n"))
        ]);

        var handler = new FakeGitHubHandler();
        handler.AddBinary("https://example.invalid/sc_cn_zh.zip", zhZipBytes, fileName: null);
        handler.AddBinary("https://codeload.github.com/terrencetodd/sc_cn_zh/zip/1.0", zhZipBytes, fileName: "\"../../escape.zip\"");

        using var http = new HttpClient(handler);
        var installer = new CustomLocalizationInstaller(() => new LocalizationInstallOptions(
            officialLang, VariantEnabled: false, RequireSingleEntryAsset: false));
        var repo = new CustomGitHubLocalizationRepository(http, "简体中文", "terrencetodd/sc_cn_zh", installer)
        {
            AuthToken = "secret-token"
        };

        // Non-GitHub URL must NOT receive AuthToken, and missing Content-Disposition must fall back to a safe filename
        var noHeaderInfo = new UpdateInfo("1.0", "1.0", "https://example.invalid/sc_cn_zh.zip");
        var downloaded1 = await repo.DownloadAsync(noHeaderInfo, downloadDir, CancellationToken.None, null);
        Check(Path.GetDirectoryName(Path.GetFullPath(downloaded1)) == Path.GetFullPath(downloadDir),
            "Fallback download path escaped download directory");
        Check(handler.LastAuthorization == null, "AuthToken leaked to non-GitHub download host");

        // GitHub host receives AuthToken, and path-traversal Content-Disposition filename is sanitized
        var traversalInfo = new UpdateInfo("1.0", "1.0", "https://codeload.github.com/terrencetodd/sc_cn_zh/zip/1.0");
        var downloaded2 = await repo.DownloadAsync(traversalInfo, downloadDir, CancellationToken.None, null);
        Check(Path.GetDirectoryName(Path.GetFullPath(downloaded2)) == Path.GetFullPath(downloadDir) &&
              Path.GetFileName(downloaded2) == "escape.zip",
            $"Content-Disposition filename was not sanitized: {downloaded2}");
        Check(handler.LastAuthorization == "token secret-token", "AuthToken was not sent to codeload.github.com");

        Check(repo.Installer.Install(downloaded2, gameModeDir) == InstallStatus.Success,
            "Chinese direct data/ ZIP install failed");
        Check(repo.Installer.GetInstallationType(gameModeDir) == LocalizationInstallationType.Enabled,
            "Chinese installation should be Enabled");
    }

    private static void VerifyGameFolders(string workDir)
    {
        var scRoot = Path.Combine(workDir, "StarCitizen");
        var liveBin = Path.Combine(scRoot, "LIVE", "Bin64");
        var ptuBin = Path.Combine(scRoot, "PTU", "Bin64");
        var emptyMode = Path.Combine(scRoot, "EPTU");
        Directory.CreateDirectory(liveBin);
        Directory.CreateDirectory(ptuBin);
        Directory.CreateDirectory(emptyMode);

        // Copy the running executable (which has valid FileVersionInfo) as dummy StarCitizen.exe
        var hostExe = Environment.ProcessPath!;
        File.Copy(hostExe, Path.Combine(liveBin, GameConstants.GameExeName), true);
        File.Copy(hostExe, Path.Combine(ptuBin, GameConstants.GameExeName), true);

        var modes = GameFolders.GetGameModes(scRoot);
        Check(modes.Count == 2 &&
              modes.Any(m => m.Mode == "LIVE" && m.IsAvailable()) &&
              modes.Any(m => m.Mode == "PTU" && m.IsAvailable()),
            $"GameFolders.GetGameModes returned unexpected modes: {string.Join(", ", modes.Select(m => m.Mode))}");
        Check(GameFolders.SearchGameFolder(workDir) == scRoot, "SearchGameFolder did not resolve StarCitizen parent folder");
        Check(GameFolders.SearchGameFolder(scRoot) == scRoot, "SearchGameFolder did not keep StarCitizen root folder");
        Check(GameFolders.SearchGameFolder(liveBin) == scRoot, "SearchGameFolder did not resolve Bin64 folder");
    }

    private static void VerifySerializationCompatibility(string workDir)
    {
        Directory.CreateDirectory(workDir);
        const string legacySettingsJson = """
            {
              "GameFolder": "C:\\Program Files\\Roberts Space Industries\\StarCitizen",
              "GameLanguage": "한국어",
              "LIVE_Localization": {
                "Installations": [
                  {
                    "Mode": "LIVE",
                    "Repository": "sckorea/sc_ko",
                    "Type": "gitHub",
                    "InstalledVersion": "0.67.0",
                    "InstalledTag": "0.67.0",
                    "InstalledVariant": "features",
                    "InstalledFeatures": ["ship_en"],
                    "IsEnabled": true,
                    "AllowPreRelease": false
                  }
                ]
              }
            }
            """;

        var settingsPath = Path.Combine(workDir, "settings.json");
        File.WriteAllText(settingsPath, legacySettingsJson, Encoding.UTF8);
        var settings = JsonHelper.ReadFile<AppSettings>(settingsPath);
        Check(settings != null && settings.LIVE_Localization.Installations.Count == 1 &&
              settings.LIVE_Localization.Installations[0].Type == UpdateRepositoryType.GitHub,
            "Legacy settings.json failed to deserialize");
        var serialized = JsonHelper.Write(settings!);
        Check(serialized.Contains("\"Type\": \"gitHub\"", StringComparison.Ordinal),
            "UpdateRepositoryType did not serialize as camelCase \"gitHub\"");

        var latestJsonPath = Path.Combine(workDir, "latest.json");
        const string legacyLatestJson = """
            {
              "Name": "v1.4.2.0",
              "TagName": "1.4.2.0",
              "DownloadUrl": "https://github.com/SCKorea/Shatagon/releases/download/1.4.2.0/Shatagon.exe",
              "Released": "2026-10-01T00:00:00+00:00",
              "PreRelease": false
            }
            """;
        File.WriteAllText(latestJsonPath, legacyLatestJson, Encoding.UTF8);
        var scheduled = JsonHelper.ReadFile<UpdateInfo>(latestJsonPath);
        Check(scheduled != null && scheduled.GetVersion() == "1.4.2.0" &&
              scheduled.Name == "v1.4.2.0" && !scheduled.PreRelease,
            "Legacy updates/latest.json failed to deserialize into UpdateInfo");
    }

    private sealed record ModernReleaseFixture(
        CustomUpdateInfo UpdateInfo,
        Dictionary<string, byte[]> Assets)
    {
        public void Register(FakeGitHubHandler handler)
        {
            foreach (var (url, bytes) in Assets)
                handler.AddBinary(url, bytes, fileName: null);
        }
    }

    private static ModernReleaseFixture BuildModernReleaseFixture(string tag, byte[] baseIni, byte[] featureIni)
    {
        var catalogJson = Encoding.UTF8.GetBytes("""
            {
              "schema_version": 2,
              "default_selection": ["ship_en"],
              "variants": [
                {
                  "id": "ship_en",
                  "name": "함선 영문 병기",
                  "description": "함선 이름을 영문과 병기합니다.",
                  "prior": 10,
                  "generator": "ship_en"
                }
              ]
            }
            """);

        var baseZip = CreateZipBytes([("base/global.ini", baseIni)]);
        var featureZip = CreateZipBytes([("features/ship_en.ini", featureIni)]);

        var manifestObj = new
        {
            schema_version = 2,
            tag,
            target_game_version = "4.0.0",
            catalog = new
            {
                path = "variants.json",
                asset = $"sc-ko-{tag}-variants.json",
                sha256 = Sha256Hex(catalogJson)
            },
            @base = new
            {
                path = "base/global.ini",
                asset = $"sc-ko-{tag}-base.zip",
                sha256 = Sha256Hex(baseIni),
                asset_sha256 = Sha256Hex(baseZip),
                entries = LocalizationComposer.ReadIni(baseIni, "base", allowEmpty: false).Count
            },
            features = new Dictionary<string, object>
            {
                ["ship_en"] = new
                {
                    path = "features/ship_en.ini",
                    asset = $"sc-ko-{tag}-ship_en.zip",
                    sha256 = Sha256Hex(featureIni),
                    asset_sha256 = Sha256Hex(featureZip),
                    entries = LocalizationComposer.ReadIni(featureIni, "ship_en", allowEmpty: true).Count
                }
            }
        };
        var manifestJson = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(manifestObj));

        string Url(string name) => $"https://api.github.com/repos/sckorea/sc_ko/releases/assets/{tag}/{name}";
        var assets = new Dictionary<string, byte[]>
        {
            [Url($"sc-ko-{tag}-build-manifest.json")] = manifestJson,
            [Url($"sc-ko-{tag}-variants.json")] = catalogJson,
            [Url($"sc-ko-{tag}-base.zip")] = baseZip,
            [Url($"sc-ko-{tag}-ship_en.zip")] = featureZip
        };

        var releaseJson = JsonConvert.SerializeObject(new
        {
            name = tag,
            body = "Release " + tag,
            url = $"https://api.github.com/repos/sckorea/sc_ko/releases/{tag}",
            tag_name = tag,
            draft = false,
            prerelease = false,
            zipball_url = $"https://api.github.com/repos/sckorea/sc_ko/zipball/{tag}",
            published_at = "2026-10-10T00:00:00Z",
            created_at = "2026-10-10T00:00:00Z",
            assets = assets.Keys.Select(url => new
            {
                name = url[(url.LastIndexOf('/') + 1)..],
                url,
                browser_download_url = url
            }).ToArray()
        });

        var raw = JsonHelper.Read<CustomGitHubRepository.GitRelease>(releaseJson)!;
        var info = (CustomUpdateInfo)CustomUpdateInfo.Factory.NewWithVersionByName().CreateWithDownloadSourceCode(raw)!;
        return new ModernReleaseFixture(info, assets);
    }

    private static string Sha256Hex(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private static byte[] CreateZipBytes(IEnumerable<(string Name, byte[] Data)> entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                using var entryStream = archive.CreateEntry(name).Open();
                entryStream.Write(data, 0, data.Length);
            }
        }
        return stream.ToArray();
    }

    private static void CreateZip(string path, IEnumerable<(string Name, byte[] Data)> entries) =>
        File.WriteAllBytes(path, CreateZipBytes(entries));

    private sealed class RecordingProgress : IDownloadProgress
    {
        public long TotalSize { get; private set; }
        public long LastDownloaded { get; private set; }
        public int DownloadedReports { get; private set; }

        public void ReportContentSize(long value) => TotalSize = value;

        public void ReportDownloadedSize(long value)
        {
            LastDownloaded = value;
            DownloadedReports++;
        }
    }

    private sealed class FakeGitHubHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, (byte[] Body, string ContentType, string? FileName)> _responses = new(StringComparer.Ordinal);
        public string? LastAuthorization { get; private set; }

        public void AddJson(string url, string json) =>
            _responses[url] = (Encoding.UTF8.GetBytes(json), "application/json", null);

        public void AddBinary(string url, byte[] bytes, string? fileName) =>
            _responses[url] = (bytes, "application/octet-stream", fileName);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastAuthorization = request.Headers.Authorization?.ToString();
            var url = request.RequestUri!.AbsoluteUri;
            if (!_responses.TryGetValue(url, out var entry))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

            var content = new ByteArrayContent(entry.Body);
            content.Headers.ContentType = new MediaTypeHeaderValue(entry.ContentType);
            content.Headers.ContentLength = entry.Body.Length;
            if (entry.FileName != null)
                content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileName = entry.FileName };
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            response.Headers.Add("X-RateLimit-Remaining", "4999");
            return Task.FromResult(response);
        }
    }
}
