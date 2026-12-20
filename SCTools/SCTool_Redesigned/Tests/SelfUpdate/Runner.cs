using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Net;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using NSW.StarCitizen.Tools.Lib.Update;
using SCTool_Redesigned.Update;

internal static class Runner
{
    private static async Task<int> Main(string[] args)
    {
        try
        {
            var root = Path.GetFullPath(args[0]);
            var cases = Path.Combine(root, "cases-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(cases);
            var incoming = Path.Combine(root, "fixtures", "olisar-single", "Olisar.exe");
            await CheckDownloads(cases, incoming);
            if (OperatingSystem.IsWindows())
            {
                CheckPackages(cases, incoming);
                var bridgeApp = Path.Combine(root, "application");
                if (Directory.Exists(bridgeApp))
                {
                    CheckLegacyCompatibility(Path.Combine(bridgeApp, "Shatagon.exe"), "1.4.3.0");
                    Console.WriteLine("PASS: production 1.4.3.0 Shatagon.exe passes 1.4.2.1 verifier rules");
                }
                var olisarApp = Path.Combine(root, "olisar-application");
                if (Directory.Exists(olisarApp))
                {
                    Require(new CustomPackageVerifier().VerifyPackage(olisarApp, "1.5.0.0"), "production 1.5.0.0 Olisar.exe was rejected");
                    Console.WriteLine("PASS: production 1.5.0.0 Olisar.exe passes 1.4.3.0 verifier");
                }
                if (args.Skip(1).Contains("--unit-only"))
                {
                    Console.WriteLine("All self-update unit checks passed.");
                    return 0;
                }
                await CheckLegacyHandoffFrom1421(root, cases);
                await CheckMigration(root, cases, "single-file migration success", "bridge-single", "", "olisar-single", "1.5.0.0", "Continue");
                await CheckMigration(root, cases, "일반 빌드 with spaces", "bridge-multi", "", "olisar-single", "1.5.0.0", "Continue");
                await CheckMigration(root, cases, "pre-existing Olisar.exe replaced", "bridge-single", "", "olisar-single", "1.5.0.0", "Continue", preExistingOlisar: true);
                await CheckMigration(root, cases, "missing update", "bridge-single", "missing-update", "olisar-single", "1.4.3.0", "ExtractFilesError");
                await CheckMigration(root, cases, "startup crash rollback", "bridge-single", "startup-crash", "olisar-single", "1.4.3.0", "LaunchScriptError", preExistingOlisar: true);
                await CheckMigration(root, cases, "assembly version rollback", "bridge-single", "", "wrong-version", "1.4.3.0", "LaunchScriptError");
                await CheckMigration(root, cases, "locked Shatagon.exe", "bridge-single", "", "olisar-single", "1.4.3.0", "CopyFilesError", lockedCurrent: true);
            }
            else
            {
                Console.WriteLine("Windows PE metadata and process scenarios require Windows.");
            }
            Console.WriteLine("All bridge self-update regression checks passed.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }

    private static void CheckLegacyCompatibility(string executable, string expectedVersion)
    {
        Require(File.Exists(executable), $"Bridge executable not found: {executable}");
        using var stream = File.OpenRead(executable);
        using var reader = new PEReader(stream);
        var headers = reader.PEHeaders;
        Require(headers.PEHeader != null && headers.CoffHeader.Machine == Machine.Amd64 &&
            (headers.CoffHeader.Characteristics & Characteristics.ExecutableImage) != 0 &&
            (headers.CoffHeader.Characteristics & Characteristics.Dll) == 0, "Invalid PE64 header");
        var info = FileVersionInfo.GetVersionInfo(executable);
        Require(string.Equals(info.ProductName, "Shatagon Patcher", StringComparison.Ordinal), $"Unexpected ProductName: {info.ProductName}");
        Require(string.Equals(info.OriginalFilename, "Shatagon.dll", StringComparison.OrdinalIgnoreCase), $"Unexpected OriginalFilename: {info.OriginalFilename}");
        Require(ReleaseVersion.AreEqual(info.FileVersion!, expectedVersion), $"Unexpected FileVersion: {info.FileVersion}");
    }

    private static async Task CheckLegacyHandoffFrom1421(string root, string cases)
    {
        var directory = Path.Combine(cases, "legacy-1421-handoff");
        Directory.CreateDirectory(directory);
        foreach (var file in Directory.GetFiles(Path.Combine(root, "fixtures", "bridge-single")))
            File.Copy(file, Path.Combine(directory, Path.GetFileName(file)));
        var updatesDir = Path.Combine(directory, "updates");
        Directory.CreateDirectory(updatesDir);
        File.WriteAllText(Path.Combine(updatesDir, "marker.txt"), "cleanup-me");
        File.WriteAllText(Path.Combine(directory, "update.bat"), "legacy");
        File.WriteAllText(Path.Combine(directory, "scenario.json"), JsonConvert.SerializeObject(new
        {
            Incoming = "",
            Fault = "",
            StopAfterStartup = true
        }));

        var pipeName = "shatagon-update-" + Guid.NewGuid().ToString("N");
        using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var startInfo = new ProcessStartInfo(Path.Combine(directory, "Shatagon.exe"))
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("--update-finished");
        startInfo.ArgumentList.Add("2147480000");
        startInfo.ArgumentList.Add("0");
        startInfo.ArgumentList.Add(pipeName);

        using var process = Process.Start(startInfo)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await pipe.WaitForConnectionAsync(timeout.Token);
        using var reader = new StreamReader(pipe, Encoding.UTF8, false, 128, true);
        var reported = await reader.ReadLineAsync(timeout.Token);
        Require(reported == "1.4.3.0", $"Unexpected legacy handoff ack: {reported}");
        await process.WaitForExitAsync(timeout.Token);

        var result = JsonConvert.DeserializeObject<Result>(File.ReadAllText(Path.Combine(directory, "result.json")))!;
        Require(result.Version == "1.4.3.0" && !result.UpdateFailed && result.Status == "Continue" && result.Error == null,
            $"Unexpected legacy handoff result: {File.ReadAllText(Path.Combine(directory, "result.json"))}");
        Require(!Directory.Exists(updatesDir), "legacy handoff did not delete updates/");
        Require(!File.Exists(Path.Combine(directory, "update.bat")), "legacy handoff did not delete update.bat");
        Console.WriteLine("PASS: 1.4.2.1 -> 1.4.3.0 --update-finished pipe handshake and cleanup");
    }

    private static async Task CheckDownloads(string cases, string executable)
    {
        var payload = File.ReadAllBytes(executable);
        var digest = "sha256:" + Convert.ToHexString(SHA256.HashData(payload));
        var handler = new AssetHandler(payload, payload.Length, digest);
        using var client = new HttpClient(handler);
        using var repository = new ApplicationUpdateRepository(client, "Shatagon", "fixture/test");
        repository.AllowPreReleases = false;
        repository.SetCurrentVersion("1.4.3.0");
        using var updater = new CustomApplicationUpdater(repository, cases, new CustomPackageVerifier());
        var update = await updater.CheckForUpdateVersionAsync(CancellationToken.None);
        Require(update?.GetVersion() == "v1.5.0.0", "numeric selection or Olisar.exe filtering");
        Require(update!.DownloadUrl.EndsWith("/Olisar.exe", StringComparison.Ordinal), "unrelated asset was selected");
        var directory = Path.Combine(cases, "download");
        var downloaded = await repository.DownloadAsync(update, directory, CancellationToken.None, null);
        Require(File.ReadAllBytes(downloaded).SequenceEqual(payload), "downloaded bytes changed");
        Console.WriteLine("PASS: numeric release selection and Olisar.exe asset filtering");

        if (OperatingSystem.IsWindows())
        {
            var verified = await updater.DownloadVersionAsync(update, CancellationToken.None, new ProgressSink());
            Require(File.Exists(verified) && File.ReadAllBytes(verified).SequenceEqual(payload), "verified download path/content mismatch");
            Console.WriteLine("PASS: verified Olisar.exe release download and PE validation");
        }

        UpdateProcessHelper.HandleApplicationStartup(new[] { "--update-finished", "2147480000", "1" });
        Require(await updater.CheckForUpdateVersionAsync(CancellationToken.None) == null, "failed restart offered another automatic update");
        UpdateProcessHelper.HandleApplicationStartup([]);
        Require(await updater.CheckForUpdateVersionAsync(CancellationToken.None) != null, "a later normal start did not retry");
        Console.WriteLine("PASS: failed restart skips automatic update; normal start retries");

        foreach (var fault in new[] { "size", "digest", "interrupted" })
        {
            using var faultClient = new HttpClient(new AssetHandler(payload, payload.Length + (fault == "size" ? 1 : 0),
                fault == "digest" ? "sha256:" + new string('0', 64) : digest, fault == "interrupted"));
            using var faultRepository = new ApplicationUpdateRepository(faultClient, "Shatagon", "fixture/test");
            var candidate = (await faultRepository.GetAllAsync(CancellationToken.None))[0];
            var before = File.ReadAllBytes(downloaded);
            var rejected = false;
            try { await faultRepository.DownloadAsync(candidate, directory, CancellationToken.None, null); }
            catch (Exception exception) when (exception is IOException or InvalidDataException) { rejected = true; }
            Require(rejected, $"{fault} download was accepted");
            Require(File.ReadAllBytes(downloaded).SequenceEqual(before), $"{fault} replaced the previous download");
            Require(Directory.GetFiles(directory, "*.tmp").Length == 0, $"{fault} left a temporary download");
            Console.WriteLine($"PASS: {fault} download rejected without replacing the previous file");
        }
    }

    private static void CheckPackages(string cases, string executable)
    {
        var directory = Path.Combine(cases, "package");
        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, "Olisar.exe");
        var bytes = File.ReadAllBytes(executable);
        File.WriteAllBytes(target, bytes);
        var verifier = new CustomPackageVerifier();
        Require(verifier.VerifyPackage(directory, "v1.5.0.0"), "valid published package was rejected");
        Require(!verifier.VerifyPackage(directory, "1.5.0.1"), "file version mismatch was accepted");
        File.WriteAllText(target, "not an executable");
        Require(!verifier.VerifyPackage(directory, "1.5.0.0"), "text renamed to exe was accepted");
        var product = Encoding.Unicode.GetBytes("Patcher Olisar");
        var productOffset = bytes.AsSpan().IndexOf(product);
        Require(productOffset >= 0, "fixture product resource was not found");
        Encoding.Unicode.GetBytes("OtherApp Patch").CopyTo(bytes, productOffset);
        File.WriteAllBytes(target, bytes);
        Require(!verifier.VerifyPackage(directory, "1.5.0.0"), "another application's exe was accepted");
        bytes = File.ReadAllBytes(executable);
        var peOffset = BitConverter.ToInt32(bytes, 0x3c);
        bytes[peOffset + 4] = 0x4c;
        bytes[peOffset + 5] = 0x01;
        File.WriteAllBytes(target, bytes);
        Require(!verifier.VerifyPackage(directory, "1.5.0.0"), "wrong architecture was accepted");
        Console.WriteLine("PASS: Windows PE identity, version and architecture validation for Olisar.exe");
    }

    private static async Task CheckMigration(string root, string cases, string name, string bridgeFixture, string fault,
        string incomingFixture, string expectedVersion, string expectedStatus, bool preExistingOlisar = false, bool lockedCurrent = false)
    {
        var directory = Path.Combine(cases, name);
        Directory.CreateDirectory(directory);
        foreach (var file in Directory.GetFiles(Path.Combine(root, "fixtures", bridgeFixture)))
            File.Copy(file, Path.Combine(directory, Path.GetFileName(file)));
        var shatagonExe = Path.Combine(directory, "Shatagon.exe");
        var olisarExe = Path.Combine(directory, "Olisar.exe");
        var incomingExe = Path.Combine(root, "fixtures", incomingFixture, "Olisar.exe");
        var beforeShatagon = SHA256.HashData(File.ReadAllBytes(shatagonExe));
        var expectedOlisarHash = SHA256.HashData(File.ReadAllBytes(incomingExe));
        byte[]? beforeExistingOlisar = null;
        if (preExistingOlisar)
        {
            File.WriteAllText(olisarExe, "old-placeholder-olisar");
            beforeExistingOlisar = SHA256.HashData(File.ReadAllBytes(olisarExe));
        }

        File.WriteAllText(Path.Combine(directory, "scenario.json"), JsonConvert.SerializeObject(new
        {
            Incoming = incomingExe,
            Fault = fault
        }));

        using var targetLock = lockedCurrent ? new FileStream(shatagonExe, FileMode.Open, FileAccess.Read, FileShare.Read) : null;
        using var parent = Process.Start(new ProcessStartInfo(shatagonExe)
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true
        })!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        await parent.WaitForExitAsync(timeout.Token);
        var resultPath = Path.Combine(directory, "result.json");
        while (!File.Exists(resultPath))
            await Task.Delay(100, timeout.Token);

        var result = JsonConvert.DeserializeObject<Result>(File.ReadAllText(resultPath))!;
        Require(result.Version == expectedVersion && result.Status == expectedStatus && result.Error == null,
            $"{name}: unexpected result {File.ReadAllText(resultPath)}");
        Require(File.ReadAllText(Path.Combine(directory, "downloads.txt")) == "1", $"{name}: automatic update retried");
        Require(!Directory.Exists(Path.Combine(directory, "updates")), $"{name}: updates directory was not cleaned up");
        Require(!File.Exists(Path.Combine(directory, "Olisar.exe.old")), $"{name}: Olisar.exe.old was left behind");
        Require(!File.Exists(Path.Combine(directory, "Olisar.exe.new")), $"{name}: Olisar.exe.new was left behind");
        Require(!File.Exists(Path.Combine(directory, "Olisar.exe.prev")), $"{name}: Olisar.exe.prev was left behind");
        Require(!File.Exists(Path.Combine(directory, "Olisar.exe.failed")), $"{name}: Olisar.exe.failed was left behind");

        if (expectedVersion == "1.5.0.0")
        {
            Require(!File.Exists(shatagonExe), $"{name}: Shatagon.exe was left behind after migration");
            Require(File.Exists(olisarExe), $"{name}: Olisar.exe was not created");
            Require(SHA256.HashData(File.ReadAllBytes(olisarExe)).SequenceEqual(expectedOlisarHash), $"{name}: Olisar.exe bytes mismatch");
        }
        else
        {
            Require(File.Exists(shatagonExe), $"{name}: Shatagon.exe was not preserved on rollback");
            Require(SHA256.HashData(File.ReadAllBytes(shatagonExe)).SequenceEqual(beforeShatagon), $"{name}: Shatagon.exe bytes changed");
            if (preExistingOlisar)
            {
                Require(File.Exists(olisarExe) && SHA256.HashData(File.ReadAllBytes(olisarExe)).SequenceEqual(beforeExistingOlisar!),
                    $"{name}: pre-existing Olisar.exe was not restored on rollback");
            }
            else
            {
                Require(!File.Exists(olisarExe), $"{name}: failed Olisar.exe was left behind on rollback");
            }
        }
        Console.WriteLine($"PASS: {name}");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class Result
    {
        public string Version { get; set; } = "";
        public bool UpdateFailed { get; set; }
        public string Status { get; set; } = "";
        public string? Error { get; set; }
    }

    private sealed class ProgressSink : IDownloadProgress
    {
        public void ReportContentSize(long value) { }
        public void ReportDownloadedSize(long value) { }
    }

    private sealed class AssetHandler(byte[] payload, long expectedSize, string digest, bool interrupted = false) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            HttpContent content;
            if (request.RequestUri!.Host == "api.github.com")
            {
                object OlisarRelease(string tag, bool prerelease = false) => new
                {
                    name = tag, tag_name = tag, prerelease,
                    assets = new[]
                    {
                        new { name = "Installer.exe", browser_download_url = "https://example.invalid/Installer.exe", size = expectedSize, digest },
                        new { name = "Olisar.exe", browser_download_url = "https://example.invalid/Olisar.exe", size = expectedSize, digest }
                    }
                };
                object ShatagonRelease(string tag) => new
                {
                    name = tag, tag_name = tag, prerelease = false,
                    assets = new[]
                    {
                        new { name = "Shatagon.exe", browser_download_url = "https://example.invalid/Shatagon.exe", size = expectedSize, digest }
                    }
                };
                content = new StringContent(JsonConvert.SerializeObject(new[]
                {
                    OlisarRelease("v1.5.0.0"),
                    ShatagonRelease("1.4.3.0"),
                    ShatagonRelease("1.4.2.1"),
                    OlisarRelease("9.0.0.0", true)
                }));
            }
            else
            {
                if (!request.RequestUri.AbsolutePath.EndsWith("/Olisar.exe", StringComparison.Ordinal))
                    throw new InvalidOperationException("Unrelated release asset requested.");
                content = interrupted ? new StreamContent(new InterruptedStream(payload)) : new ByteArrayContent(payload);
                content.Headers.ContentLength = payload.Length;
                content.Headers.ContentDisposition = new("attachment") { FileName = "\"Other.exe\"" };
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private sealed class InterruptedStream(byte[] bytes) : Stream
    {
        private readonly MemoryStream _source = new(bytes);
        private bool _read;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _source.Length;
        public override long Position { get => _source.Position; set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (_read) throw new IOException("Interrupted download.");
            _read = true;
            return _source.ReadAsync(buffer[..Math.Min(128, buffer.Length)], token);
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token)
        {
            if (_read) throw new IOException("Interrupted download.");
            _read = true;
            return _source.ReadAsync(buffer, offset, Math.Min(128, count), token);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) _source.Dispose();
            base.Dispose(disposing);
        }
    }
}
