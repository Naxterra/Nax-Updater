using System.Globalization;
using Microsoft.Data.Sqlite;
using NaxUpdater.Core.Models;
using NaxUpdater.Core.Services;

internal static class WingetRegistrationRefreshRegression
{
    public static async Task RunAsync(Action<bool, string> assert, string fixtureDirectory)
    {
        const string installed = "14.51.36247.0";
        assert(WingetPackageService.SameInstalledRegistration(installed, ["{X86-CODE}"], installed, ["{x86-code}"]),
            "The same installed registration could not refresh its stale WinGet availability result.");
        foreach (var (version, codes) in new (string?, string[])[]
        {
            ("14.52.37029.0", ["{X86-CODE}"]),
            (installed, ["{X64-CODE}"]),
            (installed, ["{X86-CODE}", "{X64-CODE}"]),
            (installed, []),
            (null, ["{X86-CODE}"])
        })
            assert(!WingetPackageService.SameInstalledRegistration(installed, ["{X86-CODE}"], version, codes),
                "An ID lookup for a changed, missing or merged runtime registration overrode the exact product-code lookup.");
        assert(!WingetPackageService.SameInstalledRegistration("Unknown", ["{CODE}"], "Unknown", ["{CODE}"]) &&
            !WingetPackageService.SameInstalledRegistration(installed, [], installed, []),
            "Unknown versions or absent product codes justified a WinGet availability override.");

        await winget_portable_arp_key_matches_ambiguous_name_and_short_name_packages(assert, fixtureDirectory);
    }

    private static async Task winget_portable_arp_key_matches_ambiguous_name_and_short_name_packages(
        Action<bool, string> assert, string fixtureDirectory)
    {
        var indexPath = Path.Combine(fixtureDirectory, "winget-portable-index.db");
        await using (var connection = new SqliteConnection($"Data Source={indexPath};Pooling=False"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE packages (rowid INTEGER PRIMARY KEY, id TEXT, name TEXT, moniker TEXT, latest_version TEXT);
                CREATE TABLE productcodes2 (package INTEGER, productcode TEXT);
                CREATE TABLE upgradecodes2 (package INTEGER, upgradecode TEXT);
                CREATE TABLE pfns2 (package INTEGER, pfn TEXT);
                CREATE TABLE norm_names2 (package INTEGER, norm_name TEXT);
                CREATE TABLE norm_publishers2 (package INTEGER, norm_publisher TEXT);
                INSERT INTO packages (rowid, id, name, moniker, latest_version) VALUES
                    (1, 'Gyan.FFmpeg', 'FFmpeg', 'ffmpeg', '9.1'),
                    (2, 'Gyan.FFmpeg.Essentials', 'FFmpeg (Essentials Build)', 'ffmpeg-essentials', '9.0.2'),
                    (3, 'Gyan.FFmpeg.Shared', 'FFmpeg (Shared)', 'ffmpeg-shared', '9.1'),
                    (4, 'astral-sh.uv', 'uv', 'uv', '0.13.15');
                INSERT INTO norm_names2 (package, norm_name) VALUES
                    (1, 'ffmpeg'), (2, 'ffmpeg'), (3, 'ffmpeg'), (4, 'uv');
                INSERT INTO norm_publishers2 (package, norm_publisher) VALUES
                    (1, 'gyan'), (2, 'gyan'), (3, 'gyan'), (4, 'astralsoftwareinc');
                """;
            await command.ExecuteNonQueryAsync();
        }

        var provider = new WingetFallbackUpdateProvider(indexPath, new StubPortableWingetPackageService());

        var ffmpeg = CreatePortableApp("FFmpeg", "Gyan", "9.0.2",
            "HKCU64 · Gyan.FFmpeg_Microsoft.Winget.Source_8wekyb3d8bbwe", verified: true);
        assert(provider.CanHandle(ffmpeg), "WinGet portable ARP key for Gyan.FFmpeg was not handled despite ambiguous name + publisher.");
        var ffmpegResult = await provider.CheckAsync(ffmpeg, CancellationToken.None);
        assert(ffmpegResult.Status == UpdateStatus.Available &&
               ffmpegResult.AvailableVersion == "9.1" &&
               ffmpegResult.ExecutionPlan?.Kind == UpdateExecutionKind.WingetPackage &&
               ffmpegResult.ExecutionPlan.WingetTarget?.PackageId == "Gyan.FFmpeg",
            "Gyan.FFmpeg portable package did not produce an available WinGet update plan.");

        var uv = CreatePortableApp("uv", "Astral Software Inc.", "0.13.10",
            "HKCU64 · astral-sh.uv_Microsoft.Winget.Source_8wekyb3d8bbwe", verified: true);
        assert(provider.CanHandle(uv), "WinGet portable ARP key for short-named astral-sh.uv was not handled.");
        var uvResult = await provider.CheckAsync(uv, CancellationToken.None);
        assert(uvResult.Status == UpdateStatus.Available &&
               uvResult.AvailableVersion == "0.13.15" &&
               uvResult.ExecutionPlan?.Kind == UpdateExecutionKind.WingetPackage &&
               uvResult.ExecutionPlan.WingetTarget?.PackageId == "astral-sh.uv",
            "astral-sh.uv portable package did not produce an available WinGet update plan.");

        var uvCurrent = uv with { NormalizedVersion = "0.13.15", InstalledVersion = "0.13.15" };
        var uvCurrentResult = await provider.CheckAsync(uvCurrent, CancellationToken.None);
        assert(uvCurrentResult.Status == UpdateStatus.Current &&
               uvCurrentResult.AvailableVersion == "0.13.15" &&
               (uvCurrentResult.Message?.Contains("WinGet portable package ID", StringComparison.Ordinal) ?? false),
            "Current portable WinGet package did not report its WinGet portable package ID match.");
        var translated = MessageCatalog.Translate(uvCurrentResult.Message, CultureInfo.GetCultureInfo("de-DE"));
        assert(translated.Contains("WinGet-Portable-Paket-ID", StringComparison.Ordinal) &&
               !translated.Contains("match to", StringComparison.Ordinal),
            "Portable WinGet match message was not translated to German: " + translated);

        // Fail-closed negative cases: unverified evidence, non-official source suffix, conflicting IDs, malformed IDs.
        var unverified = CreatePortableApp("uv", "Astral Software Inc.", "0.13.10",
            "HKCU64 · astral-sh.uv_Microsoft.Winget.Source_8wekyb3d8bbwe", verified: false);
        assert(!provider.CanHandle(unverified), "Unverified Uninstall registry evidence was accepted for portable WinGet matching.");

        var foreignSource = CreatePortableApp("uv", "Astral Software Inc.", "0.13.10",
            "HKCU64 · astral-sh.uv_Contoso.Custom.Source_123456", verified: true);
        assert(!provider.CanHandle(foreignSource), "Non-official WinGet source suffix was accepted for portable matching.");

        var conflicting = uv with
        {
            Identity = "portable:conflict",
            Evidence =
            [
                new ApplicationEvidence(EvidenceKind.Registry, "Uninstall registry", "HKCU64 · astral-sh.uv_Microsoft.Winget.Source_8wekyb3d8bbwe", true),
                new ApplicationEvidence(EvidenceKind.Registry, "Uninstall registry", "HKCU64 · Gyan.FFmpeg_Microsoft.Winget.Source_8wekyb3d8bbwe", true)
            ]
        };
        assert(!provider.CanHandle(conflicting), "Conflicting WinGet portable package IDs on one application did not fail closed.");

        var malformed = CreatePortableApp("uv", "Astral Software Inc.", "0.13.10",
            "HKCU64 · ..\\astral-sh.uv_Microsoft.Winget.Source_8wekyb3d8bbwe", verified: true);
        assert(!provider.CanHandle(malformed), "Malformed WinGet portable package ID was accepted.");
    }

    private static InstalledApplication CreatePortableApp(
        string name, string publisher, string version, string uninstallEvidence, bool verified) =>
        new(
            $"portable:{name}:{verified}:{uninstallEvidence}",
            name,
            publisher,
            version,
            version,
            "Uninstall registry",
            null,
            null,
            null,
            null,
            InstallScope.CurrentUser,
            ManagementMode.Registry,
            ConfidenceLevel.High,
            false,
            [],
            null,
            [new ApplicationEvidence(EvidenceKind.Registry, "Uninstall registry", uninstallEvidence, verified)]);

    private sealed class StubPortableWingetPackageService : IWingetPackageService
    {
        public Task<WingetPackageOffer> AssessAsync(InstalledApplication application, string packageId, string version, CancellationToken token) =>
            Task.FromResult(new WingetPackageOffer(
                new WingetUpdateTarget(
                    packageId,
                    WingetPackageService.OfficialSourceId,
                    version,
                    application.NormalizedVersion ?? string.Empty,
                    [$"{packageId}_{WingetPackageService.OfficialSourceId}"],
                    "X64",
                    "Zip",
                    string.Empty,
                    application.Scope,
                    null),
                null));

        public Task<PreparedCatalogUpdate> PrepareAsync(UpdateCheckResult update, CancellationToken token) =>
            throw new NotSupportedException();
    }
}
