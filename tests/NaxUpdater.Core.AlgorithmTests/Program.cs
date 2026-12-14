using NaxUpdater.Core.Models;
using NaxUpdater.Core.Services;
using Microsoft.Data.Sqlite;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Windows.ApplicationModel.Store.Preview.InstallControl;

if (args.Contains("--nax-desktop-launch"))
{
    UpdateHostLifetime.TryDetachFromLauncher(args, Environment.ProcessPath!, 0);
    return;
}
if (args is ["--close-fixture-worker", var report])
{
    await ProcessLifetimeRegression.RunWorkerAsync(report);
    return;
}

var checks = 0;
void Assert(bool condition, string message) { checks++; if (!condition) throw new InvalidOperationException(message); }
var pairs = new (string Left, string Right, int Order)[]
{
    ("1.0.0","1.0",0), ("1.0.0+build9","1.0.0",0),
    ("155.0b10","155.0b9",1), ("26.09.01.0","260819",1),
    ("1.0.0+20260904200000000000","1.0.0",0), ("9999999999999999999999.0","9999999999999999999998.9",1),
    ("1.0.0-rc.10","1.0.0-rc.9",1), ("1.0.0-preview.7","1.0.0", -1),
    ("1.0.0","1.0.0-rc.9",1), ("26.08.19.0","260819",0),
    ("v2.55.0.windows.5","2.55.0.5",0), ("1.318.0-38354","1.318.0.38354",0),
    ("155.0esr","155.0",0), ("1, 2, 3, 0","1.2.3",0)
};
foreach (var pair in pairs)
{
    Assert(Math.Sign(VersionOrder.Compare(pair.Left, pair.Right)) == pair.Order, $"Wrong version order: {pair.Left} / {pair.Right}");
    Assert(Math.Sign(VersionOrder.Compare(pair.Right, pair.Left)) == -pair.Order, $"Version comparison is not antisymmetric: {pair.Left}");
}
Assert(WingetPackageService.Copy(new IndexedOnlyList()).SequenceEqual(["first", "second"]),
    "WinGet COM collection handling still requires an unsupported iterator.");
var gpuBefore = new InstalledHardwareDriver(
    @"pnp:PCI\VEN_10DE&DEV_2C02\GPU-A", "NVIDIA GeForce RTX 5080", "Display", "NVIDIA", "NVIDIA",
    "32.0.16.1656", null, @"PCI\VEN_10DE&DEV_2C02", "oem82.inf");
var gpuAfter = gpuBefore with { InstalledVersion = "32.0.16.1664", InfName = "oem182.inf" };
var beforeKey = DriverUpdateIdentity.ForGroup("NVIDIA|oem82.inf|32.0.16.1656", [gpuBefore]);
var afterKey = DriverUpdateIdentity.ForGroup("NVIDIA|oem182.inf|32.0.16.1664", [gpuAfter]);
Assert(beforeKey == afterKey, "Updating an INF/version changed the physical GPU identity.");
Assert(DriverUpdateIdentity.ForGroup("NVIDIA|oem182.inf|32.0.16.1664",
    [gpuAfter with { Identity = @"pnp:PCI\VEN_10DE&DEV_2C02\GPU-B" }]) != afterKey,
    "Different GPU instances received the same update identity.");
Assert(DriverUpdateIdentity.InstalledReleaseVersion(gpuAfter) == "616.64", "Recovery compared a Windows driver version with an NVIDIA release number.");
Assert(DriverUpdateIdentity.InstalledReleaseVersion(gpuAfter with { DeviceClass = "MEDIA", InstalledVersion = "1.4.6.3" }) == "1.4.6.3",
    "NVIDIA audio-driver version was incorrectly normalized as a graphics driver.");
var currentGpu = gpuAfter with { Identity = afterKey };
var legacyIdentity = "driver-package:NVIDIA|oem82.inf|32.0.16.1656";
var retainedOld = gpuBefore with { Identity = legacyIdentity, IsPresent = false };
var recovered = DriverUpdateIdentity.Find([retainedOld, currentGpu], legacyIdentity, "driver:" + legacyIdentity,
    gpuBefore.DeviceName, "manufacturer-driver:nvidia");
Assert(recovered == currentGpu && DriverUpdateIdentity.InstalledReleaseVersion(recovered) == "616.64",
    "The existing NVIDIA journal did not migrate to the unique current GPU.");
Assert(DriverUpdateIdentity.Find([currentGpu], beforeKey, "driver:" + beforeKey,
    gpuBefore.DeviceName, "manufacturer-driver:nvidia") == currentGpu, "Post-install verification lost the stable device.");
Assert(DriverUpdateIdentity.Find([currentGpu, currentGpu with { Identity = "another-gpu" }], legacyIdentity,
    "driver:" + legacyIdentity, gpuBefore.DeviceName, "manufacturer-driver:nvidia") is null,
    "An ambiguous legacy GPU record was silently marked successful.");
Assert(DriverUpdateIdentity.Find([retainedOld], legacyIdentity, "driver:" + legacyIdentity,
    gpuBefore.DeviceName, "manufacturer-driver:nvidia") is null, "A retained driver-store registration was treated as a live GPU.");
Assert(DriverUpdateIdentity.Find([currentGpu], legacyIdentity, "driver:" + legacyIdentity,
    "A different GPU", "manufacturer-driver:nvidia") is null, "Legacy recovery accepted a different device model.");
var fixture = Path.Combine(Path.GetTempPath(), "NaxUpdater-algorithms-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(fixture);
try
{
    string Pe(string file, ushort machine)
    {
        var path = Path.Combine(fixture, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var bytes = new byte[256];
        BitConverter.GetBytes((ushort)0x5a4d).CopyTo(bytes, 0);
        BitConverter.GetBytes(128).CopyTo(bytes, 0x3c);
        BitConverter.GetBytes(0x4550).CopyTo(bytes, 128);
        BitConverter.GetBytes(machine).CopyTo(bytes, 132);
        File.WriteAllBytes(path, bytes);
        return path;
    }
    var x64 = Pe("x64/app.exe", 0x8664);
    var x86 = Pe("x86/app.exe", 0x14c);
    var arm = Pe("arm64/app.exe", 0xaa64);
    var catalog = await UpdateProviderCatalogLoader.LoadAsync(Path.Combine(AppContext.BaseDirectory, "Configuration/update-providers.json"));
    var recipe = catalog.GitHub.Single(r => r.Id == "Windscribe.Windscribe");
    object Release(string version = "2.24.12", string assetVersion = "2.24.12", string arch = "amd64", bool prerelease = false) => new
    {
        tag_name = "v" + version,
        prerelease,
        draft = false,
        html_url = "https://github.com/Windscribe/Desktop-App/releases/tag/v" + version,
        assets = new[]{new { name=$"Windscribe_{assetVersion}_{arch}.exe",
            browser_download_url=$"https://github.com/Windscribe/Desktop-App/releases/download/v{version}/Windscribe_{assetVersion}_{arch}.exe",
            digest="sha256:"+new string('a',64) }}
    };
    async Task<UpdateCheckResult> CheckGithub(string path, InstallScope scope, object release)
    {
        using var client = new HttpClient(new Handler(_ => Json(release)));
        var app = App("Windscribe", "Windscribe Limited", "2.24.10", path, scope);
        return (await new UpdateCheckService([new GitHubReleaseUpdateProvider(client, recipe)]).CheckAsync(Snapshot(app))).Results.Single();
    }
    Assert((await CheckGithub(x64, InstallScope.Machine, Release())).IsInstallable, "A valid x64 Windscribe update was lost.");
    Assert(!(await CheckGithub(x86, InstallScope.Machine, Release())).IsInstallable, "x86 install received an x64 update.");
    Assert(!(await CheckGithub(x64, InstallScope.CurrentUser, Release())).IsInstallable, "User install received a machine update.");
    var armUpdate = await CheckGithub(arm, InstallScope.Machine, Release(arch: "arm64"));
    Assert(armUpdate.IsInstallable && armUpdate.Architecture == "arm64" &&
        armUpdate.ExecutionPlan!.DownloadUri!.LocalPath.EndsWith("_arm64.exe"), "ARM64 update did not select the ARM64 asset.");
    Assert((await CheckGithub(x64, InstallScope.Machine, Release(assetVersion: "99.0.0"))).Status == UpdateStatus.Error, "Tag/asset mismatch was accepted.");
    Assert(!(await CheckGithub(x64, InstallScope.Machine, Release(prerelease: true))).IsInstallable, "Prerelease was offered on stable channel.");

    using var key = RSA.Create(2048);
    var ui = Pe("ivpn/ui/IVPN Client.exe", 0x8664);
    var icon = Path.Combine(fixture, "ivpn/icon.ico");
    File.WriteAllBytes(icon, [0]);
    var url = "https://repo.ivpn.net/windows/bin/IVPN-Client-v3.15.15.exe";
    var feed = JsonSerializer.SerializeToUtf8Bytes(new { generic = new { version = "3.15.15", downloadLink = url, signature = url + ".sign.sha256.base64" } });
    var signature = Convert.ToBase64String(key.SignData(feed, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    var fallbackCalls = 0;
    using var ivpnClient = new HttpClient(new Handler(request =>
        request.RequestUri!.Host == "api.github.com" ? new HttpResponseMessage(HttpStatusCode.Forbidden) :
        request.RequestUri.AbsolutePath.EndsWith(".base64") ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(signature) } :
        new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(feed) }));
    var ivpn = new IvpnUpdateProvider(ivpnClient, key.ExportSubjectPublicKeyInfoPem(), (endpoint, token) =>
    {
        fallbackCalls++;
        Assert(endpoint == "repos/ivpn/desktop-app/releases/tags/v3.15.15", "IVPN queried an unrelated API path.");
        return Task.FromResult<string?>(JsonSerializer.Serialize(new
        {
            tag_name = "v3.15.15",
            draft = false,
            prerelease = false,
            body = $"[Download]({url})\nSHA256: {new string('b', 64)}"
        }));
    });
    var ivpnApp = App("IVPN Client", "IVPN Limited", "3.15.13", icon, InstallScope.Machine);
    var ivpnResult = (await new UpdateCheckService([ivpn]).CheckAsync(Snapshot(ivpnApp))).Results.Single();
    Assert(ivpnResult.IsInstallable && fallbackCalls == 1, "GitHub rate limit still blocks a recoverable IVPN offer.");
    Assert(ivpnResult.ExecutionPlan!.RunningExecutablePaths!.SequenceEqual([Path.GetFullPath(ui)]), "IVPN process binding did not use its actual UI path.");
    feed[0] ^= 1;
    Assert((await ivpn.CheckAsync(ivpnApp, CancellationToken.None)).Status == UpdateStatus.Error, "Tampered IVPN feed was accepted.");
    feed[0] ^= 1;

    var index = Path.Combine(fixture, "index.db");
    using (var db = new SqliteConnection($"Data Source={index};Pooling=False"))
    {
        db.Open();
        using var sql = db.CreateCommand();
        sql.CommandText = """
            CREATE TABLE packages(rowid INTEGER PRIMARY KEY,id TEXT,name TEXT,moniker TEXT,latest_version TEXT);
            CREATE TABLE productcodes2(productcode TEXT,package INTEGER);
            INSERT INTO packages VALUES(1,'Fixture.App','Fixture App','','2.0.0');
            INSERT INTO productcodes2 VALUES('{11111111-2222-3333-4444-555555555555}',1);
            INSERT INTO packages VALUES(2,'Microsoft.DotNet.DesktopRuntime.9','Microsoft Windows Desktop Runtime - 9.0.23 (x86)','','9.0.23');
            INSERT INTO productcodes2 VALUES('{22222222-2222-3333-4444-555555555555}',2);
            INSERT INTO packages VALUES(3,'Google.GeminiDesktop','Gemini','','1.21.1');
            INSERT INTO productcodes2 VALUES('Gemini',3);
            """;
        sql.ExecuteNonQuery();
    }
    var target = new WingetUpdateTarget("Fixture.App", WingetPackageService.OfficialSourceId, "2.0.0", "1.0.0",
        ["{11111111-2222-3333-4444-555555555555}"], "X64", "Msi", "", InstallScope.Machine, fixture);
    var packages = new Packages(target);
    var fixtureApp = App("Fixture App", "Fixture", "1.0.0", x64, InstallScope.Machine) with
    {
        Evidence = [new(EvidenceKind.Registry, "Uninstall registry", "LocalMachine Registry64 · {11111111-2222-3333-4444-555555555555}", true)]
    };
    var fallbackProvider = new WingetFallbackUpdateProvider(index, packages);
    var offer = (await new UpdateCheckService([fallbackProvider]).CheckAsync(Snapshot(fixtureApp))).Results.Single();
    Assert(offer.IsInstallable && offer.ExecutionPlan!.Kind == UpdateExecutionKind.WingetPackage, "WinGet fallback still disables automatic updates.");
    Assert(UpdatePlanValidator.Validate(offer, DateTimeOffset.UtcNow) is null, "WinGet plan failed validation.");
    var olderRuntime = App("Microsoft Windows Desktop Runtime - 9.0.3 (x86)", "Microsoft Corporation",
        "9.0.3", x64, InstallScope.Machine) with
    {
        Evidence = [new(EvidenceKind.Registry, "Uninstall registry", "LocalMachine Registry32 · {22222222-2222-3333-4444-555555555555}", true)]
    };
    var runtimeTarget = target with
    {
        PackageId = "Microsoft.DotNet.DesktopRuntime.9", Version = "9.0.23", InstalledCatalogVersion = "9.0.3", Architecture = "X86",
        InstalledProductCodes = ["{22222222-2222-3333-4444-555555555555}"]
    };
    var runtimePackages = new Packages(runtimeTarget);
    var runtimeProvider = new WingetFallbackUpdateProvider(index, runtimePackages)
    {
        ReadDesktopRuntimeVersions = architecture => architecture == "x86"
            ? [new Version(9, 0, 3), new Version(9, 0, 23), new Version(10, 0, 1)]
            : []
    };
    var existingPatch = await runtimeProvider.CheckAsync(olderRuntime, CancellationToken.None);
    Assert(existingPatch is
        {
            InstalledVersion: "9.0.3", AvailableVersion: "9.0.23", Status: UpdateStatus.Current, ExecutionPlan: null,
            AvailabilityReason: UpdateAvailabilityReason.DesktopRuntimePatchInstalled
        } && runtimePackages.AssessCount == 0, "WinGet still offered a duplicate .NET 9 x86 patch.");
    var otherArchitecture = olderRuntime with { DisplayName = "Microsoft Windows Desktop Runtime - 9.0.3 (x64)" };
    Assert((await runtimeProvider.CheckAsync(otherArchitecture, CancellationToken.None)).IsInstallable && runtimePackages.AssessCount == 1,
        "An x86 runtime suppressed a legitimate x64 update.");
    var missingTargetProvider = new WingetFallbackUpdateProvider(index, runtimePackages)
    {
        ReadDesktopRuntimeVersions = _ => [new Version(9, 0, 22), new Version(9, 1, 23), new Version(10, 0, 23)]
    };
    Assert((await missingTargetProvider.CheckAsync(olderRuntime, CancellationToken.None)).IsInstallable && runtimePackages.AssessCount == 2,
        "An older patch or a different runtime line suppressed a legitimate update.");
    var geminiLauncher = Pe("Gemini/Gemini.exe", 0x014c);
    var geminiPayload = Pe("Gemini/app-1.19.0/Gemini.exe", 0x8664);
    _ = Pe("Gemini/app-1.18.0/Gemini.exe", 0xaa64);
    _ = Pe("Gemini/app-1.20.0/Gemini.exe", 0);
    var gemini = App("Gemini", "Google LLC", "1.19.0", geminiLauncher, InstallScope.CurrentUser) with
    {
        Evidence = [new(EvidenceKind.Registry, "Uninstall registry", "CurrentUser Registry64 · Gemini", true)]
    };
    Assert(InstalledApplicationMetadata.Architecture(gemini) == "x64" &&
           InstalledApplicationMetadata.Architecture(gemini with { NormalizedVersion = "1.18.0" }) == "arm64" &&
           InstalledApplicationMetadata.Architecture(gemini with { NormalizedVersion = "1.20.0" }) == "x86" &&
           InstalledApplicationMetadata.Architecture(gemini with { DisplayName = "Antigravity" }) == "x86",
        "WinGet's installed architecture did not follow the matching Gemini payload, or changed another product's result.");
    var geminiTarget = new WingetUpdateTarget("Google.GeminiDesktop", WingetPackageService.OfficialSourceId, "1.21.1", "1.19.0",
        ["Gemini"], "X64", "Nullsoft", "", InstallScope.CurrentUser, Path.GetDirectoryName(geminiLauncher));
    var geminiOffer = (await new UpdateCheckService([new WingetFallbackUpdateProvider(index, new Packages(geminiTarget))])
        .CheckAsync(Snapshot(gemini))).Results.Single();
    Assert(geminiOffer.IsInstallable &&
           geminiOffer.ExecutionPlan?.WingetTarget is { PackageId: "Google.GeminiDesktop", Architecture: "X64", Version: "1.21.1" } &&
           geminiOffer.ExecutionPlan.RunningExecutablePaths is { Count: 2 } runningPaths &&
           runningPaths.Contains(Path.GetFullPath(geminiLauncher), StringComparer.OrdinalIgnoreCase) &&
           runningPaths.Contains(Path.GetFullPath(geminiPayload), StringComparer.OrdinalIgnoreCase),
        $"WinGet's Gemini plan did not include the selected update and both exact executable paths: {geminiOffer.Status}, {geminiOffer.Message}");
    var execution = new UpdateExecutionService(wingetPackageService: packages);
    using var downloadClient = new HttpClient(new Handler(_ => throw new Exception("Catalog updates must use the package manager.")));
    var backend = new DefaultUpdateTransactionBackend(execution, new UpdatePackageDownloader(downloadClient, new NativeAuthenticodeVerifier()), (previous, token) =>
        Task.FromResult<UpdateCheckResult?>(packages.Applied ? previous with { InstalledVersion = "2.0.0", Status = UpdateStatus.Current, ExecutionPlan = null } : offer));
    var transaction = await new UpdateTransactionCoordinator(backend).ApplyAsync(offer, fixture);
    Assert(transaction.IsSuccess && packages.ApplyCount == 1, "Native catalog transaction did not apply and verify through the normal coordinator.");
    packages.Applied = false;
    var prepared = await execution.PrepareAsync(offer, null);
    var altered = offer with { ExecutionPlan = offer.ExecutionPlan! with { WingetTarget = target with { Version = "3.0.0" } } };
    try { await execution.ExecutePreparedAsync(altered, prepared); Assert(false, "Changed target executed."); }
    catch (InvalidOperationException) { Assert(packages.ApplyCount == 1, "Changed target caused an application call."); }

    var options = WingetPackageService.CreateOptions(null, InstallScope.CurrentUser, fixture);
    Assert(!options.AllowHashMismatch && !options.Force && !options.AllowUpgradeToUnknownVersion &&
        options.PreferredInstallLocation == fixture, "WinGet options weaken integrity or lose the existing location.");
    var mixed = new UpdateCheckSnapshot(DateTimeOffset.UtcNow,
        [offer,offer with{Status=UpdateStatus.Current,ExecutionPlan=null},
         offer with{Status=UpdateStatus.ManagedExternally,ExecutionPlan=null},
         offer with{Status=UpdateStatus.Unsupported,ExecutionPlan=null},
         offer with{Status=UpdateStatus.Error,ExecutionPlan=null}], 1);
    Assert(mixed.CheckedVersionCount == 2 && mixed.ManagedExternallyCount == 1 && mixed.FailedCheckCount == 1 &&
        mixed.InstallableUpdateCount == 1 && !mixed.AllCurrent, "Coverage counts include unchecked or failed rows.");
    Assert(new UpdateCheckSnapshot(DateTimeOffset.UtcNow, [], 0).AllCurrent == false, "Empty scan claims all apps are current.");
    var newerInstall = App("Windscribe", "Windscribe Limited", "3.0.0", x64, InstallScope.Machine);
    using (var client = new HttpClient(new Handler(_ => Json(Release()))))
    {
        var result = (await new UpdateCheckService([new GitHubReleaseUpdateProvider(client, recipe)]).CheckAsync(Snapshot(newerInstall))).Results.Single();
        Assert(result.Status == UpdateStatus.Current && result.AvailableVersion is null, "Older release still appears as available.");
    }
    using (var blockedProvider = new BlockingDiscoveryProvider())
    {
        var responsiveService = new UpdateCheckService([blockedProvider], providerTimeout: TimeSpan.FromMilliseconds(120));
        var returned = new TaskCompletionSource<Task<UpdateCheckSnapshot>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var progressStates = new System.Collections.Concurrent.ConcurrentQueue<UpdateCheckProgress>();
        var hung = fixtureApp with { Identity = "hung-fixture", DisplayName = "Hung fixture" };
        var healthy = fixtureApp with { Identity = "healthy-fixture", DisplayName = "Healthy fixture" };
        var uiThread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new NonPumpingContext());
            try
            {
                returned.SetResult(responsiveService.CheckAsync(new(DateTimeOffset.UtcNow, [hung, healthy], [], []),
                progress: new ImmediateProgress(progressStates.Enqueue)));
            }
            catch (Exception error) { returned.SetException(error); }
        })
        { IsBackground = true };
        uiThread.SetApartmentState(ApartmentState.STA);
        uiThread.Start();
        try
        {
            var backgroundScan = await returned.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var checkedRows = await backgroundScan.WaitAsync(TimeSpan.FromSeconds(3));
            Assert(blockedProvider.DiscoveryThreadId != uiThread.ManagedThreadId, "Provider discovery ran on the UI thread.");
            Assert(checkedRows.Results.Single(row => row.ApplicationIdentity == hung.Identity).Status == UpdateStatus.Error,
                "A blocking native discovery call did not time out.");
            Assert(checkedRows.Results.Single(row => row.ApplicationIdentity == healthy.Identity).Status == UpdateStatus.Current,
                "A blocked provider prevented another application from completing.");
            Assert(progressStates.Any(state => state.Completed == 2 && state.Total == 2), "Scan completion progress was not reported.");
        }
        finally { blockedProvider.Release(); uiThread.Join(2000); }
    }
    using (var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50)))
    {
        var service = new UpdateCheckService([new AsyncHangProvider()]);
        var canceled = false;
        try { await service.CheckAsync(Snapshot(fixtureApp), cancellation.Token).WaitAsync(TimeSpan.FromSeconds(2)); }
        catch (OperationCanceledException) { canceled = true; }
        Assert(canceled, "Cancel did not promptly stop waiting for a provider.");
    }
    var catalogTimeout = await new UpdateCheckService([new HungCatalogProvider()], sourceTimeout: TimeSpan.FromMilliseconds(60))
        .CheckAsync(Snapshot(fixtureApp)).WaitAsync(TimeSpan.FromSeconds(2));
    Assert(catalogTimeout.Results.Single().Status == UpdateStatus.Error &&
        catalogTimeout.Results.Single().Message!.Contains("timed out"), "Source refresh has no effective timeout.");

    // A newer package in the public catalog is no update while the Store offers none.
    using (var rolloutClient = new HttpClient(new Handler(_ => Json(new
        {
            Product = new
            {
                DisplaySkuAvailabilities = new[] { new { Sku = new { Properties = new { Packages = new[] {
            new { PackageFamilyName = "Contoso.Notes_2p2nqsd0c76g0", PackageFullName = "Contoso.Notes_26.901.5003.0_x64__2p2nqsd0c76g0",
                Architectures = new[]{"x64"} } } } } } }
            }
        }))))
    {
        var storeApp = fixtureApp with
        {
            Identity = "msix:Contoso.Notes_2p2nqsd0c76g0",
            DisplayName = "Contoso Notes",
            ManagementMode = ManagementMode.Msix,
            InstalledVersion = "26.901.4073.0",
            NormalizedVersion = "26.901.4073.0"
        };
        var rollout = await new MsixStoreUpdateProvider(rolloutClient, new NoStoreUpdate())
            .CheckAsync(storeApp, CancellationToken.None);
        Assert(rollout.Status != UpdateStatus.Available && rollout.AvailableVersion is null && !rollout.IsInstallable,
            "A catalog listing without a Store offer was displayed as an update.");
    }
    var nativeTarget = new PublishedStorePackage("9ZZZFIXTURE1", "0010", "Contoso.Notes_2p2nqsd0c76g0",
        "26.901.5003.0", "Contoso.Notes_26.901.5003.0_x64__2p2nqsd0c76g0", "x64");
    var nativeClient = new FakeNativeStore(nativeTarget);
    using (var wslClient = new HttpClient(new Handler(_ => Json(new
    {
        tag_name = "2.7.13",
        html_url = "https://github.com/microsoft/WSL/releases/tag/2.7.13",
        draft = false,
        prerelease = false
    }))))
    {
        var wslExecutable = Path.Combine(fixture, "wsl.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), wslExecutable);
        var wslApp = fixtureApp with
        {
            Identity = "msix:" + WslUpdateProvider.PackageFamily,
            DisplayName = "Windows-Subsystem für Linux",
            ManagementMode = ManagementMode.Msix,
            InstalledVersion = "2.7.12.0",
            NormalizedVersion = "2.7.12.0",
            PrimaryInstallPath = wslExecutable,
            Evidence = [new(EvidenceKind.MsixPackage, "MSIX package architecture", "x64", true)]
        };
        var wslProvider = new WslUpdateProvider(wslClient);
        var wslOffer = (await new UpdateCheckService([new MsixStoreUpdateProvider(wslClient, new NoStoreUpdate()), wslProvider])
            .CheckAsync(Snapshot(wslApp))).Results.Single();
        Assert(wslOffer.IsInstallable && wslOffer.ProviderId == "wsl-native" && wslOffer.AvailableVersion == "2.7.13",
            "Generic Store classification still hides Microsoft's newer WSL release.");
        Assert(wslOffer.ExecutionPlan!.Arguments.SequenceEqual(["--update", "--web-download"]) &&
            wslOffer.ExecutionPlan.RequiresElevation && wslOffer.ExecutionPlan.RunningProcessNames.Count == 0,
            "WSL native plan has incorrect update, elevation or distribution shutdown arguments.");
        Assert(!wslProvider.CanHandle(wslApp with { Identity = "msix:CanonicalGroupLimited.Ubuntu_79rhkp1fndgsc" }),
            "WSL updater claimed a Linux distribution.");
        Assert((await wslProvider.CheckAsync(wslApp with { NormalizedVersion = "2.7.13.0" }, CancellationToken.None)).Status == UpdateStatus.Current,
            "Padded WSL version was treated as another update.");
        Assert(wslOffer.ExecutionPlan.NativeExecutable == wslExecutable && wslOffer.ExecutionPlan.ExpectedSigner == "Microsoft Corporation",
            "WSL plan did not bind the installed executable and Microsoft publisher.");
    }
    using (var previewClient = new HttpClient(new Handler(_ => Json(new
    {
        tag_name = "2.8.0",
        html_url = "https://github.com/microsoft/WSL/releases/tag/2.8.0",
        prerelease = true
    }))))
    {
        var provider = new WslUpdateProvider(previewClient);
        try
        {
            await provider.CheckAsync(fixtureApp with { Identity = "msix:" + WslUpdateProvider.PackageFamily, ManagementMode = ManagementMode.Msix }, CancellationToken.None);
            Assert(false, "WSL preview release was accepted.");
        }
        catch (InvalidOperationException) { Assert(true, "Preview release rejected."); }
    }
    foreach (var inconsistentName in new[] {
        "Contoso.Notes_26.901.5003.0_arm64__2p2nqsd0c76g0",
        "Contoso.Notes_26.901.5003.0_x64__differentpublisher" })
    {
        using var invalidPackage = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            Product = new
            {
                ProductId = nativeTarget.ProductId,
                DisplaySkuAvailabilities = new[] { new { Sku = new {
                SkuId = "0010", Properties = new { Packages = new[] { new {
                    PackageFamilyName = nativeTarget.PackageFamilyName, PackageFullName = inconsistentName, Architectures = new[]{"x64"}
                } } } } } }
            }
        }));
        Assert(MicrosoftStoreProductMetadataClient.ParsePublishedPackage(invalidPackage.RootElement,
            nativeTarget.ProductId, nativeTarget.PackageFamilyName, "x64", "26.901.4073.0") is null,
            "Conflicting package-full-name architecture or publisher was accepted.");
    }
    var nativeService = new NativeStoreUpdateService(nativeClient,
        (p, t) => Task.FromResult<PublishedStorePackage?>(p), (_, _) => Task.CompletedTask);
    using (var nativeMetadata = new HttpClient(new Handler(request => request.RequestUri!.AbsolutePath.EndsWith("/lookup")
        ? Json(new { Products = new[] { new { ProductId = "9ZZZFIXTURE1" } } })
        : Json(new
        {
            Product = new
            {
                ProductId = "9ZZZFIXTURE1",
                DisplaySkuAvailabilities = new[] {
            new { Sku = new { SkuId = "0010", Properties = new { Packages = new[] {
                new { PackageFamilyName = nativeTarget.PackageFamilyName, PackageFullName = nativeTarget.PackageFullName, Architectures = new[]{"x64"} },
                new { PackageFamilyName = nativeTarget.PackageFamilyName, PackageFullName = "Contoso.Notes_26.901.5280.0_arm64__2p2nqsd0c76g0", Architectures = new[]{"arm64"} }
            } } } } }
            }
        }))))
    {
        var app = fixtureApp with
        {
            Identity = "msix:" + nativeTarget.PackageFamilyName,
            DisplayName = "Contoso Notes",
            ManagementMode = ManagementMode.Msix,
            InstalledVersion = "26.901.4073.0",
            NormalizedVersion = "26.901.4073.0",
            Evidence = [new(EvidenceKind.MsixPackage, "MSIX package architecture", "x64", true)]
        };
        var selected = (await new UpdateCheckService([new MsixStoreUpdateProvider(nativeMetadata, new NoStoreUpdate(), nativeService)])
            .CheckAsync(Snapshot(app))).Results.Single();
        Assert(selected.IsInstallable && selected.AvailableVersion == "26.901.5003.0", "An already published Store update was not offered.");
        Assert(selected.AvailabilityReason == UpdateAvailabilityReason.None &&
            selected.ExecutionPlan?.NativeStoreTarget == nativeTarget, "Published update selected the wrong architecture, SKU or availability reason.");
        var noOfferClient = new FakeNativeStore(nativeTarget) { ReturnNoOffer = true };
        var noOfferService = new NativeStoreUpdateService(noOfferClient, (p, t) => Task.FromResult<PublishedStorePackage?>(p));
        var awaitingOffer = await new MsixStoreUpdateProvider(nativeMetadata, new NoStoreUpdate(), noOfferService)
            .CheckAsync(app, CancellationToken.None);
        Assert(awaitingOffer.Status == UpdateStatus.Current && awaitingOffer.AvailableVersion is null &&
            awaitingOffer.AvailabilityReason == UpdateAvailabilityReason.NoApplicableStoreUpdate && !awaitingOffer.IsInstallable,
            "A catalog-only build was displayed as an update for this installation.");
        var noOfferCounts = new UpdateCheckSnapshot(DateTimeOffset.UtcNow, [awaitingOffer], 0);
        Assert(noOfferCounts.KnownReleaseCount == 0 && noOfferCounts.InstallableUpdateCount == 0 &&
            noOfferCounts.FailedCheckCount == 0 && noOfferCounts.CheckedVersionCount == 1,
            "Catalog-only builds affected update or error counts.");
        var failedNative = new NativeStoreUpdateService(new FakeNativeStore(nativeTarget with { PackageFamilyName = "Wrong_family" }),
            (p, t) => Task.FromResult<PublishedStorePackage?>(p));
        var failedOffer = await new MsixStoreUpdateProvider(nativeMetadata, new NoStoreUpdate(), failedNative).CheckAsync(app, CancellationToken.None);
        Assert(failedOffer.Status == UpdateStatus.Error && failedOffer.AvailableVersion is null,
            "A genuine native verification failure was hidden as no applicable update.");
        Assert(nativeClient.StartCount == 0 && !NativeStoreUpdateService.QueryOptions().AutomaticallyDownloadAndInstallUpdateIfFound,
            "Checking for updates started a Store installation.");
        Assert(NativeStoreUpdateService.QueryOptions(true).AutomaticallyDownloadAndInstallUpdateIfFound,
            "Explicit apply cannot start the approved Store update.");
        Assert(!NativeStoreUpdateService.QueryOptions().AllowForcedAppRestart && NativeStoreUpdateService.QueryOptions(true).AllowForcedAppRestart,
            "Only an approved Store apply may let Windows stop the package's apps and services.");
        // Do not close any real package process while exercising the simulated apply boundary.
        var approved = selected with { ExecutionPlan = selected.ExecutionPlan! with { RunningProcessNames = [], RunningExecutablePaths = [] } };
        var nativeExecution = new UpdateExecutionService(nativeStoreService: nativeService);
        var nativePrepared = await nativeExecution.PrepareAsync(approved, null);
        Assert(nativeClient.StartCount == 0, "Preparing the native Store transaction started installation.");
        var changed = approved with
        {
            ExecutionPlan = approved.ExecutionPlan! with
            {
                NativeStoreTarget = nativeTarget with { Version = "26.901.5280.0" }
            }
        };
        try { await nativeExecution.ExecutePreparedAsync(changed, nativePrepared); Assert(false, "Changed Store target executed."); }
        catch (InvalidOperationException) { Assert(nativeClient.StartCount == 0, "A changed target started installation."); }
        var nativeBackend = new DefaultUpdateTransactionBackend(nativeExecution,
            new UpdatePackageDownloader(downloadClient, new NativeAuthenticodeVerifier()),
            (previous, t) => Task.FromResult<UpdateCheckResult?>(nativeClient.Completed
                ? approved with { InstalledVersion = nativeTarget.Version, Status = UpdateStatus.Current, ExecutionPlan = null }
                : approved));
        var applied = await new UpdateTransactionCoordinator(nativeBackend).ApplyAsync(approved, fixture);
        Assert(applied.IsSuccess && nativeClient.StartCount == 1 && nativeClient.PolledStates >= 3,
            "Store apply did not wait for completion and verify the installed target.");
        var drift = new NativeStoreUpdateService(new FakeNativeStore(nativeTarget),
            (p, t) => Task.FromResult<PublishedStorePackage?>(p with { Version = "26.901.5280.0" }));
        try { await drift.PrepareAsync(nativeTarget, CancellationToken.None); Assert(false, "Changed published package was accepted."); }
        catch (InvalidOperationException) { Assert(true, "Published package drift blocked."); }
        var wrongItem = new FakeNativeStore(nativeTarget with { PackageFamilyName = "Wrong.Package_family" });
        var wrongService = new NativeStoreUpdateService(wrongItem, (p, t) => Task.FromResult<PublishedStorePackage?>(p));
        Assert(!(await wrongService.CheckAsync(nativeTarget, CancellationToken.None)).IsAvailable && wrongItem.StartCount == 0,
            "A different Store package family was accepted.");
        foreach (var terminalState in new[] { AppInstallState.Error, AppInstallState.Canceled })
        {
            var failedClient = new FakeNativeStore(nativeTarget) { FinalState = terminalState };
            var failedService = new NativeStoreUpdateService(failedClient,
                (p, t) => Task.FromResult<PublishedStorePackage?>(p), (_, _) => Task.CompletedTask);
            var failed = await (await failedService.PrepareAsync(nativeTarget, CancellationToken.None)).ApplyAsync(CancellationToken.None);
            Assert(!failed.IsSuccess && failedClient.PolledStates >= 3,
                $"Store {terminalState} was reported as a successful update.");
        }
        var unchangedClient = new FakeNativeStore(nativeTarget);
        var unchangedService = new NativeStoreUpdateService(unchangedClient,
            (p, t) => Task.FromResult<PublishedStorePackage?>(p), (_, _) => Task.CompletedTask);
        var unchangedBackend = new DefaultUpdateTransactionBackend(new UpdateExecutionService(nativeStoreService: unchangedService),
            new UpdatePackageDownloader(downloadClient, new NativeAuthenticodeVerifier()),
            (previous, t) => Task.FromResult<UpdateCheckResult?>(approved));
        var unverified = await new UpdateTransactionCoordinator(unchangedBackend, verificationAttempts: 1)
            .ApplyAsync(approved, fixture);
        Assert(!unverified.IsSuccess && unchangedClient.Completed,
            "Store completion alone was accepted without observing the installed target version.");
    }
    {
        // A runtime installed by the Python install manager is owned by it: Chocolatey's
        // name-matched "python" package updates the separate python.org installer instead.
        var pyManaged = App("Python 3.14.7", "Python Software Foundation", "3.14.7", @"C:\py\python.exe", InstallScope.CurrentUser) with
        {
            Evidence = [new(EvidenceKind.Registry, "Uninstall registry", "CurrentUser Registry64 · pymanager-pythoncore-3.14-64", true)]
        };
        Assert(PythonInstallManagerUpdateProvider.InstallId(pyManaged) == "pythoncore-3.14-64",
            "A Python install manager runtime was not recognized from its uninstall entry.");
        var pyClassified = ExternalManagementClassifier.Classify(pyManaged);
        Assert(pyClassified.BlockedProviders.Contains("chocolatey-fallback") && pyClassified.BlockedProviders.Contains("winget-fallback"),
            "Name-matched catalogs were allowed to claim a Python install manager runtime.");
        Assert(PythonInstallManagerUpdateProvider.InstallId(App("Python 3.14.8 (64-bit)", "Python Software Foundation", "3.14.8",
            @"C:\py\python.exe", InstallScope.Machine)) is null,
            "A python.org installer entry was treated as a Python install manager runtime.");
    }
    await StoreFulfillmentRegression.RunAsync(Assert);
    await StoreQueueOrchestrationRegression.RunAsync(Assert);
    RecoveryRegression.Run(Assert);
    MessageCatalogRegression.Run(Assert);
    await StoreSchedulingRegression.RunAsync(Assert);
    await CoverageRegression.RunAsync(Assert);
    await ChocolateyNextcloudRegression.RunAsync(Assert, fixture);
    await ChocolateyDependencyRegression.RunAsync(Assert, fixture);
    await DriverTimeoutRegression.RunAsync(Assert);
    await VanishedFeedRegression.RunAsync(Assert, fixture);
    await StoreCacheAndFeedRegression.RunAsync(Assert, fixture);
    await GitHubRecipeRegression.RunAsync(Assert);
    await OfficialSiteRegression.RunAsync(Assert);
    await SnagitHistoryRegression.RunAsync(Assert);
    CollectionRefreshRegression.Run(Assert);
    await WingetRegistrationRefreshRegression.RunAsync(Assert, fixture);
    await StagedRolloutRegression.RunAsync(Assert, fixture);
    await NvidiaSeriesRegression.RunAsync(Assert);
    SupersededRegistrationRegression.Run(Assert);
    await ReviewFindingsRegression.RunAsync(Assert);
    await WinRarRegression.RunAsync(Assert);
    await KyoceraRegression.RunAsync(Assert);
    DriverCatalogRegression.Run(Assert);
    await IntelPackageRegression.RunAsync(Assert);
    TpLinkRegression.Run(Assert);
    await ReleaseReviewRegression.RunAsync(Assert);
    await SecondReviewRegression.RunAsync(Assert);
    await AppReviewRegression.RunAsync(Assert, fixture);
    await RetryChecksRegression.RunAsync(Assert);
    await RefreshSchedulingRegression.RunAsync(Assert);
    await StoreBatchRegression.RunAsync(Assert, fixture);
    await DriverCoverageRegression.RunAsync(Assert);
    await DriverSourceRegression.RunAsync(Assert, fixture);
    await MsiAudioRegression.RunAsync(Assert);
    MsiScopeRegression.Run(Assert);
    AtomicFileRegression.Run(Assert);
    await ReleaseAuditRegression.RunAsync(Assert);
    // WinGet's COM server exits after installing a fresh catalog package; only its
    // "server gone" RPC errors are retried on a new server.
    Assert(WingetFallbackUpdateProvider.IsServerGone(new System.Runtime.InteropServices.COMException("gone", unchecked((int)0x800706BE))) &&
           WingetFallbackUpdateProvider.IsServerGone(new System.Runtime.InteropServices.COMException("gone", unchecked((int)0x800706BA))) &&
           !WingetFallbackUpdateProvider.IsServerGone(new System.Runtime.InteropServices.COMException("denied", unchecked((int)0x80070005))) &&
           !WingetFallbackUpdateProvider.IsServerGone(new InvalidOperationException()),
        "WinGet server-exit errors were not told apart from real refresh failures.");
    // winget_refresh_retries_until_a_server_stays_up: the catalog package registration
    // made two servers exit in a row; the third answered.
    {
        var calls = 0;
        var pauses = 0;
        var gone = new System.Runtime.InteropServices.COMException("gone", unchecked((int)0x800706BE));
        var answer = await WingetFallbackUpdateProvider.RetryWhileServerRestartsAsync(
            () => ++calls <= 2 ? Task.FromException<int>(gone) : Task.FromResult(42),
            (_, _) => { pauses++; return Task.CompletedTask; }, CancellationToken.None);
        Assert(answer == 42 && calls == 3 && pauses == 2, "WinGet refresh gave up while its server was still restarting.");
        calls = 0;
        Exception? lastFailure = null;
        try
        {
            await WingetFallbackUpdateProvider.RetryWhileServerRestartsAsync(
                () => { calls++; return Task.FromException<int>(gone); }, (_, _) => Task.CompletedTask, CancellationToken.None);
        }
        catch (Exception exception) { lastFailure = exception; }
        Assert(lastFailure is not null && calls == WingetFallbackUpdateProvider.ServerRestartAttempts,
            "WinGet refresh retried without end, or did not pass on the last failure.");
        calls = 0;
        lastFailure = null;
        try
        {
            await WingetFallbackUpdateProvider.RetryWhileServerRestartsAsync(
                () => { calls++; return Task.FromException<int>(new System.Runtime.InteropServices.COMException("denied", unchecked((int)0x80070005))); },
                (_, _) => Task.CompletedTask, CancellationToken.None);
        }
        catch (Exception exception) { lastFailure = exception; }
        Assert(lastFailure is not null && calls == 1, "A real WinGet failure was retried as if the server had exited.");
    }
    await SecurityHardeningRegression.RunAsync(Assert, fixture);
    string approvedDirectory = Directory.CreateDirectory(Path.Combine(fixture, "approved-files")).FullName;
    string approvedInstaller = Path.Combine(approvedDirectory, "installer.exe");
    string stageDirectory = Directory.CreateDirectory(Path.Combine(fixture, "sealed-stage")).FullName;
    byte[] approvedBytes = [10, 20, 30];
    File.WriteAllBytes(approvedInstaller, approvedBytes);
    File.WriteAllText(Path.Combine(approvedDirectory, "unlisted.txt"), "A file outside the approved payload");
    string approvedHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(approvedBytes));
    string stagedInstaller = await PrivilegedUpdateHost.StageAsync(stageDirectory, "installer.exe",
        [new(approvedInstaller, "installer.exe", approvedHash)], ["EmptyConfig"]);
    Assert(File.ReadAllBytes(stagedInstaller).SequenceEqual(approvedBytes) && Directory.GetFiles(stageDirectory).Length == 1 &&
        Directory.Exists(Path.Combine(stageDirectory, "EmptyConfig")), "Protected staging must keep the approved files and directories.");
    string changedDirectory = Directory.CreateDirectory(Path.Combine(fixture, "changed-stage")).FullName;
    File.WriteAllText(approvedInstaller, "Changed fixture");
    bool rejected = false;
    try
    {
        await PrivilegedUpdateHost.StageAsync(changedDirectory, "installer.exe",
            [new(approvedInstaller, "installer.exe", approvedHash)]);
    }
    catch (UpdateExecutionRefusedException) { rejected = true; }
    Assert(rejected, "Staging must reject files whose content differs from the approved hash.");
    foreach (string address in new[] { "127.0.0.1", "10.0.0.1", "169.254.1.1", "192.168.1.1", "::1", "::ffff:127.0.0.1", "fd00::1" })
        Assert(!ScopedUpdateHttp.IsPublicAddress(System.Net.IPAddress.Parse(address)), "The update transport must refuse non-public addresses.");
    foreach (string address in new[] { "1.1.1.1", "2606:4700:4700::1111" })
        Assert(ScopedUpdateHttp.IsPublicAddress(System.Net.IPAddress.Parse(address)), "The update transport must accept public IPv4 and IPv6.");
    await ProcessLifetimeRegression.RunAsync(Assert, fixture);
    Console.WriteLine($"Algorithm regression tests passed: {checks} assertions. No real installers executed.");
}
finally { Directory.Delete(fixture, true); }

static InstalledApplication App(string name, string publisher, string version, string path, InstallScope scope) => new(
    "fixture:" + name, name, publisher, version, version, "fixture", path, "fixture", null, null, scope,
    ManagementMode.Registry, ConfidenceLevel.High, false, [], null, []);
static InventorySnapshot Snapshot(InstalledApplication app) => new(DateTimeOffset.UtcNow, [app], [], []);
static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(response(request));
}
sealed class Packages(WingetUpdateTarget target) : IWingetPackageService
{
    public bool Applied { get; set; }
    public int ApplyCount { get; private set; }
    public int AssessCount { get; private set; }
    public Task<WingetPackageOffer> AssessAsync(InstalledApplication app, string id, string version, CancellationToken token)
    {
        AssessCount++;
        return Task.FromResult(new WingetPackageOffer(target, null));
    }
    public Task<PreparedCatalogUpdate> PrepareAsync(UpdateCheckResult update, CancellationToken token) => Task.FromResult(
        new PreparedCatalogUpdate(target, _ => { Applied = true; ApplyCount++; return Task.FromResult(new UpdateExecutionResult(0, true, null)); }));
}
sealed class IndexedOnlyList : IReadOnlyList<string>
{
    public int Count => 2;
    public string this[int index] => index == 0 ? "first" : "second";
    public IEnumerator<string> GetEnumerator() => throw new NotSupportedException("IIterable is unavailable.");
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
sealed class ImmediateProgress(Action<UpdateCheckProgress> report) : IProgress<UpdateCheckProgress>
{
    public void Report(UpdateCheckProgress progress) => report(progress);
}
sealed class NonPumpingContext : SynchronizationContext
{
    public override void Post(SendOrPostCallback callback, object? state) =>
        throw new InvalidOperationException("The provider captured the UI synchronization context.");
}
sealed class BlockingDiscoveryProvider : IUpdateProvider, IDisposable
{
    private readonly ManualResetEventSlim _release = new(false);
    public int DiscoveryThreadId { get; private set; }
    public string Id => "blocking-discovery";
    public UpdateProviderDescriptor Descriptor { get; } = new(UpdateProviderAuthority.ProducerRelease, 100, "fixture");
    public bool CanHandle(InstalledApplication app)
    {
        if (app.DisplayName == "Hung fixture") { DiscoveryThreadId = Environment.CurrentManagedThreadId; _release.Wait(5000); }
        return true;
    }
    public Task<UpdateCheckResult> CheckAsync(InstalledApplication app, CancellationToken token) =>
        Task.FromResult(new UpdateCheckResult(app.Identity, app.DisplayName, app.NormalizedVersion, app.NormalizedVersion,
            UpdateStatus.Current, Id, Id, "neutral", "fixture", "x64", "stable", null, null, null));
    public void Release() => _release.Set();
    public void Dispose() => _release.Set();
}
sealed class AsyncHangProvider : IUpdateProvider
{
    public string Id => "async-hang";
    public UpdateProviderDescriptor Descriptor { get; } = new(UpdateProviderAuthority.ProducerRelease, 100, "fixture");
    public bool CanHandle(InstalledApplication app) => true;
    public async Task<UpdateCheckResult> CheckAsync(InstalledApplication app, CancellationToken token)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, token);
        throw new InvalidOperationException();
    }
}
sealed class HungCatalogProvider : IUpdateProvider, IUpdateProviderSourceRefresher
{
    public string Id => "hung-source";
    public UpdateProviderDescriptor Descriptor { get; } = new(UpdateProviderAuthority.FallbackCatalog, 100, "fixture");
    public bool CanHandle(InstalledApplication app) => true;
    public Task RefreshSourceAsync(CancellationToken token) => new TaskCompletionSource().Task;
    public Task<UpdateCheckResult> CheckAsync(InstalledApplication app, CancellationToken token) => throw new InvalidOperationException("Stale source was used.");
}
sealed class NoStoreUpdate : IStorePackageDeploymentService
{
    public string? LastError => null;
    public Task<StoreUpdateAvailability> CheckForUpdateAsync(string family, string? name, string? publisher, string? version,
        string? architecture, CancellationToken token) => Task.FromResult(new StoreUpdateAvailability(true, false, "9ZZZFIXTURE1", null, null));
    public Task<StoreCatalogIdentity?> ResolveAsync(string family, string? name, string? publisher, CancellationToken token) =>
        Task.FromResult<StoreCatalogIdentity?>(new("9ZZZFIXTURE1", name!, family, true));
    public Task<UpdateExecutionResult> InstallOrUpdateAsync(string id, string family, string? name, string? publisher,
        string version, CancellationToken token) => throw new InvalidOperationException("Read-only rollout check tried to install.");
}
sealed class FakeNativeStore(PublishedStorePackage package) : INativeStoreUpdateClient, INativeStoreUpdateItem
{
    public bool ReturnNoOffer { get; init; }
    public AppInstallState FinalState { get; init; } = AppInstallState.Completed;
    public int StartCount { get; private set; }
    public int PolledStates { get; private set; }
    public bool Completed { get; private set; }
    public string ProductId => package.ProductId;
    public string PackageFamilyName => package.PackageFamilyName;
    public Task<INativeStoreUpdateItem?> FindPausedUpdateAsync(StoreProductIdentity p, CancellationToken t) =>
        Task.FromResult<INativeStoreUpdateItem?>(ReturnNoOffer ? null : this);
    public Task<INativeStoreUpdateItem?> StartUpdateAsync(PublishedStorePackage p, CancellationToken t)
    {
        StartCount++;
        return Task.FromResult<INativeStoreUpdateItem?>(this);
    }
    public NativeStoreItemState Status()
    {
        if (StartCount == 0) return new(AppInstallState.ReadyToDownload);
        PolledStates++;
        Completed = PolledStates >= 3 && FinalState == AppInstallState.Completed;
        return new(PolledStates == 1 ? AppInstallState.Downloading : PolledStates == 2 ? AppInstallState.Installing : FinalState);
    }
}
