using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DLSSVersionToolkit.Core.Models;
using DLSSVersionToolkit.Core.Services;

namespace DLSSVersionToolkit.Tests;

/// <summary>
/// Closes unit-test coverage gaps across OtaUpdateService, AtomicFile, SettingsService,
/// PinnedGameProfilesStore, PresetOverrideService global-sweep pinning, and ExportService.
/// </summary>
public class CoverageGapTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory().FullName;
    public void Dispose() => Directory.Delete(_root, true);

    // -------------------------------------------------------------------------
    // 1. OtaUpdateService end-to-end orchestration
    // -------------------------------------------------------------------------

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(handler(request));
    }

    private sealed class StubAuthenticode(bool valid) : IAuthenticodeVerifier
    {
        public AuthenticodeResult Verify(string path) =>
            valid ? new AuthenticodeResult { IsValid = true, Signer = "NVIDIA Corporation", Detail = "OK" }
                  : new AuthenticodeResult { IsValid = false, Signer = null, Detail = "Untrusted" };
    }

    private sealed class FakeUpgradeService : IUpgradeService
    {
        public int SyncCalls { get; private set; }
        public string? LastSourceDir { get; private set; }
        public string? LastSourceName { get; private set; }
        public string? LastNgxBase { get; private set; }
        public OperationStatus StatusToReturn { get; set; } = OperationStatus.Completed;
        public List<string> FilesToReportCopied { get; } = ["nvngx_dlss.dll"];

        public UpgradeOperation UpgradeFromStaging(string ngxBasePath) =>
            throw new NotSupportedException();

        public UpgradeOperation SyncFromDlssSDK(string zipPath, string ngxBasePath) =>
            throw new NotSupportedException();

        public UpgradeOperation SyncToNGX(string sourcePath, string sourceType, string ngxBasePath)
        {
            SyncCalls++;
            LastSourceDir = sourcePath;
            LastSourceName = sourceType;
            LastNgxBase = ngxBasePath;
            var op = new UpgradeOperation
            {
                SourcePath = sourcePath,
                TargetPath = ngxBasePath,
                Status = StatusToReturn,
                ErrorMessage = StatusToReturn == OperationStatus.Completed ? "" : "Simulated sync failure"
            };
            op.FilesCopied.AddRange(FilesToReportCopied);
            return op;
        }
    }

    private static byte[] MakeMinimalValidX64Pe()
    {
        // Minimal valid DOS + PE32+ (AMD64) header accepted by OperationGuard.VerifyDllSignature.
        var buf = new byte[2048];
        buf[0] = (byte)'M';
        buf[1] = (byte)'Z';
        const int peOffset = 0x80;
        buf[0x3C] = peOffset;
        buf[peOffset] = (byte)'P';
        buf[peOffset + 1] = (byte)'E';
        buf[peOffset + 2] = 0;
        buf[peOffset + 3] = 0;
        // COFF Machine = 0x8664 (AMD64), little-endian
        buf[peOffset + 4] = 0x64;
        buf[peOffset + 5] = 0x86;
        return buf;
    }

    [Fact]
    public async Task OtaUpdateService_EmptyNgxBasePath_SkipsNetworkAndSync()
    {
        var hit = false;
        var http = new HttpClient(new StubHttpHandler(_ => { hit = true; return new HttpResponseMessage(HttpStatusCode.OK); }));
        var fakeUpgrade = new FakeUpgradeService();
        var svc = new OtaUpdateService(
            new NvidiaOtaService(http),
            new OtaPayloadDownloader(http, new StubAuthenticode(true)),
            fakeUpgrade,
            new VersionComparer());

        var res = await svc.SyncNewerFromOtaAsync(
            new AppSettings { AllowOtaPayloadDownloads = true, OtaRedistributionAccepted = true },
            ngxBasePath: "   ",
            targetReleasePath: null);

        Assert.True(res.Permitted);
        Assert.False(res.AnyApplied);
        Assert.False(hit);
        Assert.Equal(0, fakeUpgrade.SyncCalls);
    }

    [Fact]
    public async Task OtaUpdateService_DownloadsNewerDlssAndSyncsToNgx()
    {
        var payload = MakeMinimalValidX64Pe();
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(payload));
        const string manifest = """
            [dlss]
            app_E658700 = 310.8.0
            """;

        var http = new HttpClient(new StubHttpHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.EndsWith("nvngx_server_config.txt", StringComparison.OrdinalIgnoreCase))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(manifest) };
            if (url.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sha256) };
            if (url.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        var fakeUpgrade = new FakeUpgradeService();
        var svc = new OtaUpdateService(
            new NvidiaOtaService(http),
            new OtaPayloadDownloader(http, new StubAuthenticode(true)),
            fakeUpgrade,
            new VersionComparer());

        var res = await svc.SyncNewerFromOtaAsync(
            new AppSettings { AllowOtaPayloadDownloads = true, OtaRedistributionAccepted = true, IncludePreReleaseChannel = false },
            ngxBasePath: _root,
            targetReleasePath: null);

        Assert.True(res.Permitted);
        Assert.True(res.AnyApplied);
        Assert.Single(res.Updated);
        Assert.Contains("nvngx_dlss.dll v310.8.0", res.Updated[0]);
        Assert.Equal(1, fakeUpgrade.SyncCalls);
        Assert.Equal("NvidiaOTA", fakeUpgrade.LastSourceName);
        Assert.Equal(_root, fakeUpgrade.LastNgxBase);
    }

    [Fact]
    public async Task OtaUpdateService_FailedDownload_RecordsWarningAndDoesNotCallSync()
    {
        const string manifest = """
            [dlss]
            app_E658700 = 310.8.0
            """;
        var http = new HttpClient(new StubHttpHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.EndsWith("nvngx_server_config.txt", StringComparison.OrdinalIgnoreCase))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(manifest) };
            // Sidecar missing → downloader must reject.
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        var fakeUpgrade = new FakeUpgradeService();
        var svc = new OtaUpdateService(
            new NvidiaOtaService(http),
            new OtaPayloadDownloader(http, new StubAuthenticode(true)),
            fakeUpgrade,
            new VersionComparer());

        var res = await svc.SyncNewerFromOtaAsync(
            new AppSettings { AllowOtaPayloadDownloads = true, OtaRedistributionAccepted = true },
            ngxBasePath: _root,
            targetReleasePath: null);

        Assert.True(res.Permitted);
        Assert.False(res.AnyApplied);
        Assert.Equal(0, fakeUpgrade.SyncCalls);
        Assert.NotEmpty(res.Warnings);
    }

    [Fact]
    public async Task OtaUpdateService_CompanionOnlyWithoutBaseDlss_WarnsAndSkipsSync()
    {
        var payload = MakeMinimalValidX64Pe();
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(payload));
        const string manifest = """
            [dlssg]
            app_E658700 = 310.8.0
            """;

        var http = new HttpClient(new StubHttpHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.EndsWith("nvngx_server_config.txt", StringComparison.OrdinalIgnoreCase))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(manifest) };
            if (url.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sha256) };
            if (url.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        var fakeUpgrade = new FakeUpgradeService();
        var svc = new OtaUpdateService(
            new NvidiaOtaService(http),
            new OtaPayloadDownloader(http, new StubAuthenticode(true)),
            fakeUpgrade,
            new VersionComparer());

        var res = await svc.SyncNewerFromOtaAsync(
            new AppSettings { AllowOtaPayloadDownloads = true, OtaRedistributionAccepted = true },
            ngxBasePath: _root,
            targetReleasePath: null);

        Assert.False(res.AnyApplied);
        Assert.Equal(0, fakeUpgrade.SyncCalls);
        Assert.Contains(res.Warnings, w => w.Contains("nvngx_dlss.dll", StringComparison.OrdinalIgnoreCase));
    }

    // -------------------------------------------------------------------------
    // 2. AtomicFile & SettingsService
    // -------------------------------------------------------------------------

    [Fact]
    public void AtomicFile_WriteAllText_CreatesAndOverwritesWithoutLeavingTempFiles()
    {
        var target = Path.Combine(_root, "atomic.json");

        AtomicFile.WriteAllText(target, "{\"v\":1}");
        Assert.Equal("{\"v\":1}", File.ReadAllText(target));
        Assert.Single(Directory.GetFiles(_root));

        AtomicFile.WriteAllText(target, "{\"v\":2}");
        Assert.Equal("{\"v\":2}", File.ReadAllText(target));
        Assert.Single(Directory.GetFiles(_root));
    }

    [Fact]
    public async Task AtomicFile_WriteAllTextAsync_CreatesAndOverwritesWithoutLeavingTempFiles()
    {
        var target = Path.Combine(_root, "atomic-async.json");

        await AtomicFile.WriteAllTextAsync(target, "first", CancellationToken.None);
        Assert.Equal("first", await File.ReadAllTextAsync(target));

        await AtomicFile.WriteAllTextAsync(target, "second", CancellationToken.None);
        Assert.Equal("second", await File.ReadAllTextAsync(target));
        Assert.Single(Directory.GetFiles(_root));
    }

    [Fact]
    public async Task SettingsService_RoundTripsAndRecoversFromCorruptJson()
    {
        var svc = new SettingsService(_root);

        // Missing file -> creates defaults
        var initial = await svc.LoadAsync();
        Assert.NotNull(initial);
        Assert.True(File.Exists(Path.Combine(_root, "settings.json")));

        // Save custom settings & reload
        initial.NgxBasePath = @"C:\Custom\NGX";
        initial.OtaRedistributionAccepted = true;
        await svc.SaveAsync(initial);

        var reloaded = await new SettingsService(_root).LoadAsync();
        Assert.Equal(@"C:\Custom\NGX", reloaded.NgxBasePath);
        Assert.True(reloaded.OtaRedistributionAccepted);

        // Corrupt JSON -> falls back to defaults without throwing
        await File.WriteAllTextAsync(Path.Combine(_root, "settings.json"), "{ invalid json !!!");
        var recovered = await new SettingsService(_root).LoadAsync();
        Assert.NotNull(recovered);
        Assert.False(recovered.OtaRedistributionAccepted);
    }

    // -------------------------------------------------------------------------
    // 3. PinnedGameProfilesStore edge cases & ToolkitJsonContext round-trip
    // -------------------------------------------------------------------------

    [Fact]
    public void PinnedGameProfilesStore_HandlesCorruptJsonWhitespaceAndCaseDuplicates()
    {
        var file = Path.Combine(_root, "game-overrides.json");
        File.WriteAllText(file, "{ broken json");

        var store = new PinnedGameProfilesStore(_root);
        Assert.Empty(store.GetPinnedSet());

        // Blank/whitespace names rejected
        Assert.False(store.SetPinned("", true));
        Assert.False(store.SetPinned("   ", true));

        // Duplicate entries with different casing do not duplicate
        Assert.True(store.SetPinned("Cyberpunk 2077", true));
        Assert.True(store.SetPinned("  cyberpunk 2077  ", true));
        Assert.Single(store.GetPinnedSet());

        // Source-generated JSON round-trip
        var loaded = store.Load();
        var json = JsonSerializer.Serialize(loaded, ToolkitJsonContext.Default.PinnedGameProfiles);
        var roundTripped = JsonSerializer.Deserialize(json, ToolkitJsonContext.Default.PinnedGameProfiles);
        Assert.NotNull(roundTripped);
        Assert.Single(roundTripped.PinnedProfiles);
    }

    // -------------------------------------------------------------------------
    // 4. PresetOverrideService global-sweep pinned profile skip predicate
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("Cyberpunk 2077", true)]
    [InlineData("CYBERPUNK 2077", true)]
    [InlineData("  Cyberpunk 2077  ", true)]
    [InlineData("Alan Wake 2", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void ShouldSkipProfileInGlobalSweep_ProtectsPinnedProfilesCaseInsensitively(string? profileName, bool expectedSkip)
    {
        var pinned = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Cyberpunk 2077" };
        Assert.Equal(expectedSkip, PresetOverrideService.ShouldSkipProfileInGlobalSweep(profileName, pinned));
    }

    // -------------------------------------------------------------------------
    // 5. ExportService CSV escaping & formula injection protection
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("has,comma", "\"has,comma\"")]
    [InlineData("has\"quote", "\"has\"\"quote\"")]
    [InlineData("line1\nline2", "\"line1\nline2\"")]
    [InlineData("line1\r\nline2", "\"line1\r\nline2\"")]
    [InlineData("=CMD|' /C calc'!A0", "'=CMD|' /C calc'!A0")]
    [InlineData("+1+1", "'+1+1")]
    [InlineData("@SUM(A1:A2)", "'@SUM(A1:A2)")]
    [InlineData("", "")]
    public void ExportService_EscapeCsv_HandlesSpecialCharsAndFormulaInjection(string input, string expected)
    {
        Assert.Equal(expected, ExportService.EscapeCsv(input));
    }

    [Fact]
    public void ExportService_ExportToJson_IncludesStructuredReportFields()
    {
        var path = Path.Combine(_root, "report.json");
        var scan = new ScanResult
        {
            Sources = [new DLSSVersionEntry { Source = "NGX_Release", DLSS = "310.7.0.0", Path = @"C:\Games\A,B" }],
            Warnings = ["Sample warning"],
            Errors = [],
        };

        new ExportService().ExportToJson(scan, path);
        using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
        Assert.True(doc.RootElement.TryGetProperty("exportedAt", out _));
        Assert.True(doc.RootElement.TryGetProperty("sources", out var sources));
        Assert.Equal(1, sources.GetArrayLength());
        Assert.True(doc.RootElement.TryGetProperty("warnings", out var warnings));
        Assert.Equal("Sample warning", warnings[0].GetString());
    }
}
