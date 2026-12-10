using Microsoft.Win32;
using NaxUpdater.Core.Models;
using System.Globalization;
using System.Management;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NaxUpdater.Core.Services;

// A scan passes its shared Kyocera catalog, so the update list and the driver view ask Kyocera
// once; without one, each check uses a catalog of its own.
public sealed partial class ManufacturerDriverService(HttpClient httpClient, KyoceraSupportCatalog? sharedKyocera = null,
    string? kyoceraCacheDirectory = null, string? manufacturerBrowserExecutable = null)
{
    private const string DriverClassPath = @"SYSTEM\CurrentControlSet\Control\Class";
    private static readonly Uri NvidiaDriverHomeEn = new("https://www.nvidia.com/en-us/drivers/");
    private static readonly Uri NvidiaDriverHomeDe = new("https://www.nvidia.com/de-de/drivers/");
    private static readonly Uri IntelDsaHome = new("https://www.intel.com/content/www/us/en/support/detect.html");
    private static readonly Uri IntelChipsetSoftware = new("https://www.intel.com/content/www/us/en/download/19347/chipset-inf-utility.html");
    private static readonly Uri IntelManagementEngine = new("https://www.intel.com/content/www/us/en/download/682431/intel-management-engine-drivers-for-windows-10-and-windows-11.html");
    private static readonly Uri IntelRapidStorageTenEleven = new("https://www.intel.com/content/www/us/en/download/19512/intel-rapid-storage-technology-driver-installation-software-with-intel-optane-memory-10th-and-11th-gen-platforms.html");
    private static readonly Uri IntelEthernetWindows11Page = new("https://www.intel.com/content/www/us/en/download/727998/intel-network-adapter-driver-for-microsoft-windows-11.html");
    private static readonly Uri IntelEthernetReadme = new("https://downloadmirror.intel.com/923981/readme.txt");
    private static readonly Uri IntelEthernetReleaseNotes = new("https://edc.intel.com/content/www/us/en/design/products/ethernet/adapters-and-devices-release-notes/");
    private static readonly Uri MsiBoardSupport = new("https://www.msi.com/Motherboard/MAG-Z490-TOMAHAWK/support");
    private static readonly Uri RazerFirmwareCatalog = new("https://mysupport.razer.com/app/answers/detail/a_id/4166");
    private static readonly Uri RealtekPcieCatalog = new("https://www.realtek.com/Download/List?cate_id=584");
    private static readonly Uri RealtekPcieApi = new("https://www.realtek.com/Download/ListAllDownloadItem?cate_id=584");
    private static readonly Uri TpLinkTbe400Uh = new("https://www.tp-link.com/de/support/download/archer-tbe400uh/v1/");
    private static readonly Uri DellAw3423DwDriver = new("https://www.dell.com/support/home/en-us/drivers/driversdetails?driverid=m46j9");
    private static readonly Uri DellAw3423DwSupport = new("https://www.dell.com/support/product-details/en-us/product/aw3423dw-monitor/drivers");
    private static readonly Uri WdExternalDriverSupport = new("https://support-en.wd.com/app/answers/detailweb/a_id/13977");
    private static readonly (string Product, string CatalogName, string Version)[] RazerFirmwareReleases =
    [
        ("Razer Huntsman V3 Pro 8KHz", "Huntsman V3 Pro 8 kHz", "v1.02.00_r1"),
        ("Razer Nommo Pro", "Nommo Pro Firmware Updater", "v1.03.00.049_r1"),
        ("Razer Kiyo Pro", "Kiyo Pro Firmware Updater", "v1.5.0.1_r1")
    ];

    public async Task<ManufacturerDriverSnapshot> CheckAsync(CancellationToken cancellationToken = default)
    {
        _browserPages.Clear();
        _nvidiaChecks.Clear();
        _nvidiaNotes.Clear();
        _vmwareCatalog = null;
        // Kyocera's model list is read once per check, never from an earlier failed attempt
        // (a shared catalog drops a failed download itself, so the next row retries).
        _kyocera = sharedKyocera ?? new KyoceraSupportCatalog(httpClient, kyoceraCacheDirectory);
        var issues = new List<string>();
        var installed = await Task.Run(() => ReadInstalledDrivers(issues), cancellationToken).WaitAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var razerSynapseVersion = ReadInstalledProgramVersion("Razer Synapse");
        foreach (var display in installed.Where(IsNvidiaDisplayDriver))
            _nvidiaChecks[display.Identity] = CheckNvidiaAsync(display, cancellationToken);
        var results = await Task.WhenAll(installed.Select(driver =>
            CheckDriverAsync(driver, razerSynapseVersion, cancellationToken))).WaitAsync(cancellationToken);
        return new ManufacturerDriverSnapshot(
            DateTimeOffset.Now,
            results
                .OrderBy(static result => result.Status == ManufacturerDriverStatus.Available ? 0 : 1)
                .ThenBy(static result => result.Driver.DeviceName, StringComparer.CurrentCultureIgnoreCase)
                .ToArray(),
            issues.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
    }

    public Task<InstalledDriverSnapshot> ReadInstalledAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            var issues = new List<string>();
            var drivers = ReadInstalledDrivers(issues);
            return new InstalledDriverSnapshot(drivers, issues.ToArray());
        }, cancellationToken);

    private async Task<ManufacturerDriverResult> CheckDriverAsync(
        InstalledHardwareDriver driver,
        string? razerSynapseVersion,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (driver.Identity.EndsWith(":intel:chipset", StringComparison.OrdinalIgnoreCase))
            return await CheckIntelChipsetPackageAsync(driver, cancellationToken);
        if (driver.Identity.EndsWith(":intel:management-engine", StringComparison.OrdinalIgnoreCase))
            return await CheckIntelManagementEngineAsync(driver, cancellationToken);
        if (driver.Identity.EndsWith(":intel:rst", StringComparison.OrdinalIgnoreCase))
            return await CheckIntelRstAsync(driver, cancellationToken);
        if (driver.Identity.EndsWith(":razer:suite", StringComparison.OrdinalIgnoreCase))
            return await CheckRazerSuiteAsync(driver, razerSynapseVersion, cancellationToken);
        if (IsNvidiaDisplayDriver(driver)) return await _nvidiaChecks[driver.Identity];
        if (driver.Provider.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) && driver.DeviceClass.Equals("MEDIA", StringComparison.OrdinalIgnoreCase))
            return await CheckNvidiaAudioAsync(driver, cancellationToken);
        if (driver.DeviceName.Contains("VMware", StringComparison.OrdinalIgnoreCase) ||
            driver.HardwareId?.Contains("VMWVMCIHOSTDEV", StringComparison.OrdinalIgnoreCase) == true)
            return await CheckVmwareDriverAsync(driver, cancellationToken);
        if (driver.HardwareId?.Equals("XvddRootDevice", StringComparison.OrdinalIgnoreCase) == true)
            return await CheckXvddAsync(driver, cancellationToken);
        if (driver.HardwareId?.Equals("SYNTHETICGamepad", StringComparison.OrdinalIgnoreCase) == true)
            return CheckXboxSyntheticDriver(driver);
        if (IsRealtek8125(driver)) return await CheckRealtekEthernetAsync(driver, cancellationToken);
        if (IsIntelI219(driver)) return await CheckIntelI219Async(driver, cancellationToken);
        if (IsTpLinkTbe400Uh(driver)) return await CheckTpLinkAsync(driver, cancellationToken);
        if (driver.Identity.StartsWith(KyoceraPrinterPrefix, StringComparison.Ordinal)) return await CheckKyoceraPrinterAsync(driver, cancellationToken);
        if (IsDellAw3423DwDriver(driver)) return await CheckDellAw3423DwAsync(driver, cancellationToken);
        if (driver.HardwareId?.Contains("VEN_10EC&DEV_0B00&SUBSYS_1462EC80", StringComparison.OrdinalIgnoreCase) == true ||
            driver.HardwareId?.Contains("ACPI\\VEN_MBID&DEV_0003", StringComparison.OrdinalIgnoreCase) == true)
            return await CheckMsiBoardDriverAsync(driver, cancellationToken);
        if (IsWesternDigitalExternal(driver)) return await CheckWdSupportAsync(driver, cancellationToken);
        return OfficialSourceOrVendorSoftware(driver, razerSynapseVersion);
    }

    internal async Task<ManufacturerDriverResult> CheckIntelChipsetPackageAsync(
        InstalledHardwareDriver driver,
        CancellationToken cancellationToken,
        string? installedChipsetVersion = null)
    {
        const string fallbackVersion = "10.1.20658.8883";
        var version = fallbackVersion;
        var readFromIntel = false;
        try
        {
            var release = await ReadIntelReleaseAsync(IntelChipsetSoftware, cancellationToken);
            version = release.Version;
            readFromIntel = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Intel's Akamai edge sometimes rejects non-browser HTML requests. The exact
            // official page remains the source. Keep the reference visible, but report
            // the failed live check rather than claiming that the driver is current.
        }

        // The utility registers itself as "SetupChipset" with its package version, which is
        // compared with Intel's package; the identification INFs inside carry other versions.
        // A retained release cannot establish whether the installed utility is current.
        var installedPackage = installedChipsetVersion ?? ReadInstalledProgramVersion("SetupChipset");
        if (!readFromIntel)
            return OfficialSourceOnly(driver with { InstalledVersion = installedPackage ?? driver.InstalledVersion },
                "Intel Chipset Device Software", IntelChipsetSoftware, fallbackVersion,
                "Intel's current chipset release could not be verified. This is the last release Nax-Updater verified there; it does not establish that the installed version is current.")
                with { LiveCheckFailed = true };
        if (installedPackage is null)
            return OfficialSourceOnly(
                driver,
                "Intel Chipset Device Software",
                IntelChipsetSoftware,
                version,
                $"Intel's official Chipset INF Utility {version} was checked for the grouped Intel chipset devices. This utility installs identification INFs; its package version is not a comparable driver version for each device, so no false per-component update is claimed.")
                with { CheckEvidence = ManufacturerCheckEvidence.LiveCatalog };
        return VersionOrder.Compare(version, installedPackage) > 0
            ? new ManufacturerDriverResult(driver with { InstalledVersion = installedPackage }, ManufacturerDriverStatus.Available, version,
                "Intel Chipset Device Software", IntelChipsetSoftware,
                $"Intel's Chipset INF Utility {version} is newer than the installed {installedPackage}.", null, ManufacturerCheckEvidence.LiveCatalog)
            : Current(driver with { InstalledVersion = installedPackage }, version, "Intel Chipset Device Software", IntelChipsetSoftware,
                $"Intel's Chipset INF Utility {version} is installed ({installedPackage}).");
    }

    // Intel's RST 18.7.6.1010.3 (the last release for 10th and 11th generation platforms,
    // April 2023) lists the 10th generation SATA AHCI/RAID controller in its readme. Its
    // driver version is the package version without the build suffix. Windows ships the
    // older iaStorAV 15.44 inbox driver for the same controller. Replacing the boot storage
    // driver is left to Intel's own installer, so a newer package is offered as its page.
    internal static ManufacturerDriverResult CheckIntelRst(InstalledHardwareDriver driver)
    {
        const string package = "18.7.6.1010.3";
        const string driverVersion = "18.7.6.1010";
        // Only the 400-series chipset's SATA controllers (PCI device IDs 06D0 to 06DF, the
        // 10th generation platform of this PC) are known to be served by this package; any
        // other controller, or an unreadable driver version, gets the page without a claim.
        if (!NumericVersionRegex().IsMatch(driver.InstalledVersion) ||
            driver.HardwareId is null || !Regex.IsMatch(driver.HardwareId, @"VEN_8086&DEV_06D[0-9A-F]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return OfficialSourceOnly(driver, "Intel Rapid Storage Technology", IntelRapidStorageTenEleven, package,
                "Intel's official 10th/11th-generation RST package was checked. Its umbrella package version is shown, but no update is claimed because storage/RAID applicability and OEM customization must be preserved.");
        return VersionOrder.Compare(driverVersion, driver.InstalledVersion) > 0
            ? new ManufacturerDriverResult(driver, ManufacturerDriverStatus.Available, package, "Intel Rapid Storage Technology", IntelRapidStorageTenEleven,
                $"Intel's RST package {package} for 10th and 11th generation platforms supports this SATA controller and contains driver {driverVersion}; the installed driver is {driver.InstalledVersion}.",
                IntelRstOffer(driver, driverVersion), ManufacturerCheckEvidence.ReferenceRelease)
            : Current(driver, package, "Intel Rapid Storage Technology", IntelRapidStorageTenEleven,
                $"The retained Intel RST package {package} contains driver {driverVersion}. The installed driver is {driver.InstalledVersion}; the latest manufacturer release was not checked.",
                ManufacturerCheckEvidence.ReferenceRelease);
    }

    // Intel's SetupRST.exe with the SHA-256 Intel publishes on the download page and Intel's
    // signature. A silent install requires accepting Intel's EULA (-accepteula); the owner
    // accepted it for RST on 2026-10-30. -onlydriver installs the driver without Intel's
    // storage management application, and -silent must come last.
    internal static UpdateCheckResult IntelRstOffer(InstalledHardwareDriver driver, string driverVersion)
    {
        var plan = new UpdateExecutionPlan(
            UpdateExecutionKind.DownloadedExe,
            new Uri("https://downloadmirror.intel.com/773229/SetupRST.exe"),
            "SetupRST.exe",
            "A2B2E20D6D8100E9EE344746F80849524C64490B90686A13C09268CADB976B37",
            "Intel Corporation",
            null,
            ["-onlydriver", "-accepteula", "-silent"],
            true,
            ["downloadmirror.intel.com"],
            [],
            RequireAuthenticode: true);
        return new UpdateCheckResult(
            driver.Identity,
            driver.DeviceName,
            driver.InstalledVersion,
            driverVersion,
            UpdateStatus.Available,
            "manufacturer-driver:intel-rst",
            "Intel Rapid Storage Technology",
            "neutral",
            "Intel RST driver installer",
            "x64",
            "stable",
            IntelRapidStorageTenEleven.AbsoluteUri,
            "Intel's RST installer is protected by Intel's published SHA-256 and Authenticode publisher; Windows needs a restart to load the new storage driver.",
            plan);
    }

    internal async Task<ManufacturerDriverResult> CheckRazerSuiteAsync(
        InstalledHardwareDriver driver,
        string? razerSynapseVersion,
        CancellationToken cancellationToken)
    {
        var matchingReleases = RazerFirmwareReleases
            .Where(release => driver.GroupMembers?.Contains(release.Product, StringComparer.OrdinalIgnoreCase) == true)
            .ToArray();
        var publishedFirmware = matchingReleases
            .Select(static release => $"{release.Product} {release.Version}")
            .ToList();
        var liveCatalogConfirmed = false;
        try
        {
            if (matchingReleases.Length > 0)
            {
                var products = matchingReleases.Select(r => r.Product).ToArray();
                var catalog = await ReadManufacturerSourceAsync(ManufacturerSourceQuery.RazerFirmware,
                    body => RazerFirmwareVersions(body, products).Count == products.Length, cancellationToken);
                var current = RazerFirmwareVersions(catalog, products);
                liveCatalogConfirmed = current.Count == products.Length;
                if (liveCatalogConfirmed)
                {
                    publishedFirmware.Clear();
                    publishedFirmware.AddRange(current.Select(r => $"{r.Product} {r.Version}"));
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Keep Synapse ownership visible even when Razer's support page is temporarily unavailable.
        }

        var installed = string.IsNullOrWhiteSpace(razerSynapseVersion) ? "—" : razerSynapseVersion;
        var available = publishedFirmware.Count.ToString(CultureInfo.InvariantCulture);
        var firmwareMessage = publishedFirmware.Count == 0
            ? "No verified firmware reference is mapped to these devices; the latest firmware status is unknown."
            : $"Razer publishes device-specific firmware checks for: {string.Join(", ", publishedFirmware)}. " +
              (liveCatalogConfirmed
                  ? "The live Razer catalog confirmed all matched releases. "
                  : "The last verified Razer catalog mapping is shown because the live support page did not return complete machine-readable content. ") +
              "Each official updater performs the final connected-device firmware applicability check.";
        liveCatalogConfirmed &= matchingReleases.Length > 0;
        var status = string.IsNullOrWhiteSpace(razerSynapseVersion)
            ? ManufacturerDriverStatus.OfficialSourceOnly
            : ManufacturerDriverStatus.VendorSoftwareManaged;
        return new ManufacturerDriverResult(
            driver with { InstalledVersion = installed },
            status,
            available,
            "Razer Synapse + firmware catalog",
            RazerFirmwareCatalog,
            $"Razer driver packages are grouped under Synapse instead of being repeated for every HID interface. Installed Synapse: {installed}. {firmwareMessage}",
            null, liveCatalogConfirmed ? ManufacturerCheckEvidence.LiveCatalog : ManufacturerCheckEvidence.ReferenceRelease,
            LiveCheckFailed: matchingReleases.Length > 0 && !liveCatalogConfirmed);
    }

    internal async Task<ManufacturerDriverResult> CheckNvidiaAsync(
        InstalledHardwareDriver driver,
        CancellationToken cancellationToken)
    {
        var regionalHome = NvidiaDriverHomeForCulture(CultureInfo.CurrentUICulture.Name);
        var seriesName = NvidiaSeriesName(driver.DeviceName);
        if (seriesName is null)
        {
            return NoVerifiedCatalog(driver, "NVIDIA", regionalHome,
                "The NVIDIA device is present, but its product series is not mapped to NVIDIA's official driver search.");
        }

        try
        {
            // NVIDIA's search is keyed by its product-series ID, read by name from
            // NVIDIA's own series list. A hardcoded "120" was the RTX 30 series and
            // compared an RTX 5080 with the RTX 30 driver list.
            var series = await GetStringAsync(NvidiaSeriesList, cancellationToken);
            var seriesMatch = Regex.Match(series, $@"<Name>{Regex.Escape(seriesName)}</Name>\s*<Value>(?<id>[0-9]+)</Value>", RegexOptions.CultureInvariant);
            if (!seriesMatch.Success)
            {
                throw new InvalidDataException($"NVIDIA's series list no longer contains {seriesName}.");
            }
            var seriesId = seriesMatch.Groups["id"].Value;
            // NVIDIA's old search page (processFind.aspx) stopped at 617.42 while its driver
            // service already listed 621.01, so the driver service is asked, for the exact
            // product of the series.
            var products = await GetStringAsync(new Uri($"https://www.nvidia.com/Download/API/lookupValueSearch.aspx?TypeID=3&ParentID={seriesId}"), cancellationToken);
            var productMatch = Regex.Match(products, $@"<Name>{Regex.Escape(driver.DeviceName.Trim())}</Name>\s*<Value>(?<id>[0-9]+)</Value>", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
            if (!productMatch.Success)
            {
                throw new InvalidDataException($"NVIDIA's product list no longer contains {driver.DeviceName}.");
            }
            var lookup = new Uri("https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php" +
                $"?func=DriverManualLookup&psid={seriesId}&pfid={productMatch.Groups["id"].Value}&osID=57&languageCode=1033&isWHQL=1&dch=1&upCRD=0&qnf=0&sort1=0&numberOfResults=10");
            var catalogJson = await GetStringAsync(lookup, cancellationToken);
            var newest = NewestGameReadyDriver(catalogJson);
            if (newest is null)
            {
                throw new InvalidDataException("NVIDIA's official search returned no WHQL Game Ready driver.");
            }

            var (availableVersion, resultId) = newest.Value;
            if (NvidiaAudioNotesUri(catalogJson, resultId, availableVersion) is { } notes)
                _nvidiaNotes[resultId] = notes;
            var installedVersion = NormalizeNvidiaVersion(driver.InstalledVersion);
            var detailsUri = NvidiaDetailsUri(resultId, CultureInfo.CurrentUICulture.Name);
            if (VersionOrder.Compare(availableVersion, installedVersion) <= 0)
            {
                return Current(driver with { InstalledVersion = installedVersion }, availableVersion, "NVIDIA", detailsUri,
                    "NVIDIA's official WHQL Game Ready catalog reports the installed driver as current.");
            }

            var fileName = $"{availableVersion}-desktop-win10-win11-64bit-international-dch-whql.exe";
            var downloadUri = new Uri($"https://us.download.nvidia.com/Windows/{availableVersion}/{fileName}");
            var hashText = await GetStringAsync(new Uri(downloadUri.AbsoluteUri + ".sha256"), cancellationToken);
            var hashMatch = Sha256Regex().Match(hashText);
            if (!hashMatch.Success || !hashText.Contains(fileName, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("NVIDIA's official SHA-256 sidecar did not identify the selected installer.");
            }

            var plan = new UpdateExecutionPlan(
                UpdateExecutionKind.DownloadedExe,
                downloadUri,
                fileName,
                hashMatch.Groups["hash"].Value,
                "NVIDIA Corporation",
                null,
                [],
                true,
                ["us.download.nvidia.com"],
                []);
            var update = new UpdateCheckResult(
                driver.Identity,
                driver.DeviceName,
                installedVersion,
                availableVersion,
                UpdateStatus.Available,
                "manufacturer-driver:nvidia",
                "NVIDIA official WHQL driver catalog",
                "neutral",
                "NVIDIA international multi-language installer",
                "x64",
                "game-ready",
                detailsUri.AbsoluteUri,
                "The official NVIDIA installer is protected by NVIDIA's published SHA-256 and Authenticode publisher.",
                plan);
            return new ManufacturerDriverResult(
                driver with { InstalledVersion = installedVersion },
                ManufacturerDriverStatus.Available,
                availableVersion,
                "NVIDIA",
                detailsUri,
                "A newer official NVIDIA WHQL Game Ready driver is available.",
                update, ManufacturerCheckEvidence.LiveCatalog);
        }
        catch (Exception exception)
        {
            return Error(driver, "NVIDIA", regionalHome, exception.Message);
        }
    }

    internal async Task<ManufacturerDriverResult> CheckRealtekEthernetAsync(
        InstalledHardwareDriver driver,
        CancellationToken cancellationToken)
    {
        try
        {
            using var document = JsonDocument.Parse(await GetStringAsync(RealtekPcieApi, cancellationToken));
            var windows = document.RootElement.GetProperty("Data").GetProperty("DownloadItems").GetProperty("Windows");
            JsonElement? selected = null;
            foreach (var item in windows.EnumerateArray())
            {
                var description = item.GetProperty("Description").GetString() ?? string.Empty;
                if (description.Equals("Win10/Win11 Auto Installation Program (NDIS)", StringComparison.OrdinalIgnoreCase))
                {
                    selected = item;
                    break;
                }
            }
            if (!selected.HasValue)
            {
                throw new InvalidDataException("Realtek's official PCIe catalog returned no standard Windows NDIS package.");
            }

            var itemValue = selected.Value;
            var catalogVersion = itemValue.GetProperty("Version").GetString() ?? string.Empty;
            var catalogDate = NormalizeDate(itemValue.GetProperty("UpdateTime").GetString());
            var downloadId = itemValue.GetProperty("DownloadId").GetString();
            var exactUri = string.IsNullOrWhiteSpace(downloadId)
                ? RealtekPcieCatalog
                : new Uri($"https://www.realtek.com/Download/ToDownload?type=direct&downloadid={downloadId}");
            var isNewer = RealtekCatalogIsNewer(driver.InstalledVersion, driver.DriverDate, catalogVersion, catalogDate);
            var available = string.IsNullOrWhiteSpace(catalogDate)
                ? catalogVersion
                : $"{catalogVersion} · {catalogDate}";
            return isNewer
                ? new ManufacturerDriverResult(
                    driver,
                    ManufacturerDriverStatus.Available,
                    available,
                    "Realtek RTL8125",
                    exactUri,
                    "Realtek's official RTL8125-compatible PCIe catalog has a newer standard Windows NDIS package. Realtek requires its download page and license flow.",
                    null, ManufacturerCheckEvidence.LiveCatalog)
                : Current(driver, available, "Realtek RTL8125", exactUri,
                    "Realtek's official RTL8125-compatible PCIe catalog reports no newer standard Windows NDIS package.");
        }
        catch (Exception exception)
        {
            return Error(driver, "Realtek RTL8125", RealtekPcieCatalog, exception.Message);
        }
    }

    private const string KyoceraPrinterPrefix = "printer-driver:kyocera:";
    private KyoceraSupportCatalog? _kyocera;

    private static IReadOnlyList<InstalledHardwareDriver> ReadKyoceraPrinterDrivers(ICollection<string> issues) =>
        KyoceraSupportCatalog.InstalledKxDrivers(issues)
            .GroupBy(static driver => driver.Model, StringComparer.OrdinalIgnoreCase)
            .Select(static group => group.OrderByDescending(static driver => driver.Version, Comparer<string>.Create(VersionOrder.Compare)).First())
            .Select(static driver => new InstalledHardwareDriver(
                KyoceraPrinterPrefix + driver.Model.ToLowerInvariant(),
                "Kyocera " + driver.Model,
                "Printer",
                "Kyocera",
                "KYOCERA Document Solutions",
                driver.Version,
                null,
                null,
                null))
            .ToArray();

    // The KX driver of an installed Kyocera printer against the KX driver on Kyocera's support
    // page for that model. Kyocera publishes no hash for the package, so a newer driver is
    // offered as the exact download page, not installed directly.
    internal async Task<ManufacturerDriverResult> CheckKyoceraPrinterAsync(
        InstalledHardwareDriver driver,
        CancellationToken cancellationToken)
    {
        var model = driver.DeviceName.StartsWith("Kyocera ", StringComparison.Ordinal) ? driver.DeviceName[8..] : driver.DeviceName;
        var source = $"Kyocera support page · {model}";
        var fallback = new Uri("https://www.kyoceradocumentsolutions.com/support_product/index.html");
        try
        {
            var catalog = _kyocera ??= sharedKyocera ?? new KyoceraSupportCatalog(httpClient, kyoceraCacheDirectory);
            var listed = await catalog.FindModelAsync(model, cancellationToken);
            if (listed is null)
                return NoVerifiedCatalog(driver, source, fallback, "Kyocera's support site does not list the installed printer model.");
            var kx = listed.Downloads
                .Where(static item => item.Product == "KX Driver")
                .OrderByDescending(static item => item.Version, Comparer<string>.Create(VersionOrder.Compare))
                .FirstOrDefault();
            if (kx is null)
                return NoVerifiedCatalog(driver, source, listed.SupportPage, $"Kyocera's support page for the {model} lists no KX driver for Windows.");
            return VersionOrder.Compare(kx.Version, driver.InstalledVersion) > 0
                ? new ManufacturerDriverResult(driver, ManufacturerDriverStatus.Available, kx.Version, source, listed.SupportPage,
                    $"Kyocera's support page for the {model} lists KX driver {kx.Version}. Kyocera publishes no hash for the package, so it is not installed directly.", null, ManufacturerCheckEvidence.LiveCatalog)
                : Current(driver, kx.Version, source, listed.SupportPage,
                    $"Kyocera's support page for the {model} lists KX driver {kx.Version}; the installed KX driver is current.");
        }
        // A canceled check stays canceled; a slow or broken Kyocera site only fails this row.
        catch (Exception exception) when (exception is HttpRequestException or TimeoutException or InvalidDataException or
            System.Text.Json.JsonException or InvalidOperationException or KeyNotFoundException ||
            exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return Error(driver, source, fallback, exception.Message);
        }
    }

    // TP-Link publishes no hash for its driver packages. The owner allowed packages from the
    // manufacturer's own HTTPS server whose installer carries the manufacturer's exact
    // signature: the ZIP holds one Inno Setup installer signed by "TP-Link Systems Inc.",
    // and its file name names the driver version. Beta packages are never offered.
    internal UpdateCheckResult? TpLinkOffer(InstalledHardwareDriver driver, string html, string available, string displayed)
    {
        // The newest upload wins by the date folder TP-Link files it under (.../YYYYMMDD/);
        // without that folder, or with two different files on the newest date, nothing is offered.
        var uploads = TpLinkPackageRegex().Matches(html)
            .Where(match => match.Groups["version"].Value == available && !match.Value.Contains("beta", StringComparison.OrdinalIgnoreCase))
            .Select(static match => (Url: match.Value, Date: TpLinkUploadDateRegex().Match(match.Value) is { Success: true } date ? date.Groups["date"].Value : null))
            .Distinct()
            .ToArray();
        if (uploads.Length == 0 || uploads.Any(static upload => upload.Date is null)) return null;
        var newestDate = uploads.Max(static upload => upload.Date)!;
        var newest = uploads.Where(upload => upload.Date == newestDate).ToArray();
        if (newest.Length != 1 || !Uri.TryCreate(newest[0].Url, UriKind.Absolute, out var uri)) return null;
        var plan = new UpdateExecutionPlan(
            UpdateExecutionKind.DownloadedZipExe,
            uri,
            Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath)),
            null,
            "TP-Link Systems Inc.",
            null,
            ["/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART"],
            true,
            ["static.tp-link.com"],
            [],
            RequireAuthenticode: true,
            SignatureOnly: true,
            NestedInstallerRelativePath: "SetupInstall.exe");
        return new UpdateCheckResult(
            driver.Identity,
            driver.DeviceName,
            driver.InstalledVersion,
            displayed,
            UpdateStatus.Available,
            "manufacturer-driver:tp-link",
            "TP-Link Archer TBE400UH",
            "neutral",
            "TP-Link driver installer",
            "x64",
            "stable",
            TpLinkTbe400Uh.AbsoluteUri,
            "TP-Link publishes no hash for this package; its installer must carry TP-Link's exact Authenticode signature, and the package comes from TP-Link's own server.",
            plan);
    }

    internal async Task<ManufacturerDriverResult> CheckTpLinkAsync(
        InstalledHardwareDriver driver,
        CancellationToken cancellationToken)
    {
        try
        {
            var html = WebUtility.HtmlDecode(await GetStringAsync(TpLinkTbe400Uh, cancellationToken));
            var versions = TpLinkVersionRegex().Matches(html)
                .Select(static match => match.Value)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(static version => NormalizeTpLinkVersion(version), Comparer<string>.Create(VersionOrder.Compare))
                .ToArray();
            if (versions.Length == 0)
            {
                throw new InvalidDataException("TP-Link's exact Archer TBE400UH page returned no Windows driver version.");
            }
            var available = versions[0];
            var current = NormalizeTpLinkVersion(driver.InstalledVersion);
            var newer = VersionOrder.Compare(NormalizeTpLinkVersion(available), current) > 0;
            var comparableAvailable = ProjectTpLinkVersion(available, driver.InstalledVersion);
            return newer
                ? new ManufacturerDriverResult(
                    driver,
                    ManufacturerDriverStatus.Available,
                    comparableAvailable,
                    "TP-Link Archer TBE400UH",
                    TpLinkTbe400Uh,
                    "The exact TP-Link hardware-ID catalog page reports a newer stable Windows driver.",
                    TpLinkOffer(driver, html, available, comparableAvailable), ManufacturerCheckEvidence.LiveCatalog)
                : Current(driver, comparableAvailable, "TP-Link Archer TBE400UH", TpLinkTbe400Uh,
                    $"The exact TP-Link hardware-ID catalog page publishes package branch {available}; its Windows 11 branch corresponds to installed {driver.InstalledVersion}.");
        }
        catch (Exception exception)
        {
            return Error(driver, "TP-Link Archer TBE400UH", TpLinkTbe400Uh, exception.Message);
        }
    }

    internal async Task<ManufacturerDriverResult> CheckIntelI219Async(
        InstalledHardwareDriver driver,
        CancellationToken cancellationToken)
    {
        try
        {
            var liveRelease = await ReadIntelReleaseAsync(IntelEthernetWindows11Page, cancellationToken);
            var releaseVersion = liveRelease.Version;
            var payload = await ReadIntelEthernetArchiveAsync(liveRelease, driver.HardwareId, cancellationToken);

            var displayedAvailable = $"Intel {releaseVersion} · e1d.inf {payload.DriverVersion}";
            if (VersionOrder.Compare(payload.DriverVersion, driver.InstalledVersion) <= 0)
            {
                return Current(driver, displayedAvailable, "Intel Ethernet I219", IntelEthernetWindows11Page,
                    $"Intel's live Ethernet catalog lists package {releaseVersion} containing e1d.inf {payload.DriverVersion}; installed is {driver.InstalledVersion}.");
            }

            var plan = new UpdateExecutionPlan(
                UpdateExecutionKind.DownloadedZipDriver,
                payload.DownloadUri,
                payload.FileName,
                payload.Sha256,
                null,
                null,
                [],
                true,
                ["downloadmirror.intel.com"],
                [],
                RequireAuthenticode: false,
                ExpectedSigners: ["Microsoft Windows Hardware Compatibility Publisher"],
                NestedInstallerRelativePath: payload.InfPath,
                ExpectedHardwareId: "PCI\\VEN_8086&DEV_15BC");
            var update = new UpdateCheckResult(
                driver.Identity,
                driver.DeviceName,
                driver.InstalledVersion,
                payload.DriverVersion,
                UpdateStatus.Available,
                "manufacturer-driver:intel-i219",
                "Intel Windows 11 Ethernet driver package",
                "neutral",
                "Intel multi-language INF package",
                "x64",
                "stable",
                IntelEthernetWindows11Page.AbsoluteUri,
                $"Intel package {releaseVersion} was verified against Intel's published archive hash; the exact I219 INF and Microsoft WHCP catalog are revalidated before pnputil installation.",
                plan);
            return new ManufacturerDriverResult(
                driver,
                ManufacturerDriverStatus.Available,
                displayedAvailable,
                "Intel Ethernet I219",
                IntelEthernetWindows11Page,
                $"A newer applicable Intel Windows 11 e1d INF ({payload.DriverVersion}) is available in package {releaseVersion}.",
                update, ManufacturerCheckEvidence.LiveCatalog);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            return Error(driver, "Intel Ethernet I219", IntelEthernetWindows11Page, exception.Message);
        }
    }

    internal static ManufacturerDriverResult CheckDellAw3423Dw(InstalledHardwareDriver driver)
    {
        if (driver.DeviceClass.Equals("Monitor", StringComparison.OrdinalIgnoreCase))
        {
            return Current(driver, "1.1.0.0", "Dell AW3423DW (M46J9)", DellAw3423DwDriver,
                "Dell M46J9 is a retained monitor-driver reference. The latest Dell catalog was not checked, so the installed version is not marked current. Monitor firmware is a separate workflow.",
                ManufacturerCheckEvidence.ReferenceRelease);
        }
        return new ManufacturerDriverResult(
            driver,
            ManufacturerDriverStatus.OfficialSourceOnly,
            null,
            "Dell AW3423DW",
            DellAw3423DwSupport,
            "This Alienware monitor interface belongs to the exact AW3423DW support channel; it is not the monitor INF driver itself.",
            null);
    }

    private static ManufacturerDriverResult NoWdDriverRequired(InstalledHardwareDriver driver) => new(
        driver,
        ManufacturerDriverStatus.NoUpdateRequired,
        "SES",
        "WD Elements support",
        WdExternalDriverSupport,
        "WD Elements uses Microsoft's supported USB-storage/disk driver on Windows 11. WD documents an SES component that installs automatically when required and explicitly labels the downloadable SES package as legacy for Windows 10 and later. The official page also links WD utilities; no unnecessary legacy storage driver is offered as an update.",
        null, ManufacturerCheckEvidence.SupportGuidance);

    // Every driver check shares one scan, so one slow manufacturer site must fail
    // only its own driver instead of holding all of them past the scan's
    // per-source limit (the app's HttpClient waits up to 30 seconds).
    internal TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(10);
    internal Func<TimeSpan, CancellationToken, Task> RetryDelay { get; init; } = Task.Delay;

    private static bool IsTransientStatus(HttpStatusCode status) => status is
        HttpStatusCode.TooManyRequests or
        HttpStatusCode.BadGateway or
        HttpStatusCode.ServiceUnavailable or
        HttpStatusCode.GatewayTimeout;

    private async Task<string> GetStringAsync(Uri uri, CancellationToken cancellationToken, bool allowTransientRetry = true)
    {
        var maxAttempts = allowTransientRetry ? 3 : 1;
        for (var attempt = 0; ; attempt++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(RequestTimeout);
            TimeSpan retryAfter;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.UserAgent.ParseAdd(AppVersion.UserAgent);
                using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (attempt + 1 < maxAttempts && IsTransientStatus(response.StatusCode))
                {
                    retryAfter = ComputeRetryDelay(response, attempt);
                }
                else
                {
                    response.EnsureSuccessStatusCode();
                    return await HttpBodyLimit.ReadStringAsync(response.Content, timeout.Token);
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"{uri.Host} did not respond within {RequestTimeout.TotalSeconds:0} seconds.");
            }
            await RetryDelay(retryAfter, cancellationToken);
        }
    }

    private static TimeSpan ComputeRetryDelay(HttpResponseMessage response, int attempt)
    {
        var requested = response.Headers.RetryAfter?.Delta
            ?? (response.Headers.RetryAfter?.Date is { } date ? date - DateTimeOffset.UtcNow : null);
        if (requested is { } delay && delay > TimeSpan.Zero)
            return delay > TimeSpan.FromSeconds(5) ? TimeSpan.FromSeconds(5) : delay;
        return TimeSpan.FromMilliseconds(500 * (attempt + 1));
    }

    private static IReadOnlyList<InstalledHardwareDriver> ReadInstalledDrivers(ICollection<string> issues)
    {
        var candidates = new List<InstalledHardwareDriver>();
        var presentDriverKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, PNPClass, Manufacturer, PNPDeviceID, HardwareID, Present, ConfigManagerErrorCode FROM Win32_PnPEntity");
            using var results = searcher.Get();
            foreach (ManagementObject entity in results)
            {
                using var row = entity;
                var present = entity["Present"] is bool reportedPresent
                    ? reportedPresent
                    : Convert.ToUInt32(entity["ConfigManagerErrorCode"] ?? 1, CultureInfo.InvariantCulture) == 0;
                if (!present)
                {
                    continue;
                }
                var deviceId = Text(entity["PNPDeviceID"]);
                var name = Text(entity["Name"]);
                if (string.IsNullOrWhiteSpace(deviceId) || string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }
                // The driver comes from the device's own driver key. Win32_PnPSignedDriver kept
                // reporting the replaced Intel and TP-Link drivers in the running app for more than
                // a minute after Windows had installed the new ones, and it took 1.7 s per read
                // against 0.35 s for the device list, so it is no longer queried.
                var driverKey = ReadDeviceDriverKey(deviceId, issues);
                if (driverKey is not null) presentDriverKeys.Add(driverKey.Path);
                var provider = driverKey?.Provider ?? "Microsoft";
                var manufacturer = Text(entity["Manufacturer"]) ?? provider;
                var hardwareId = Strings(entity["HardwareID"]).FirstOrDefault() ?? deviceId;
                var deviceClass = Text(entity["PNPClass"]) ?? "Unknown";
                if (!ShouldInventory(name, deviceClass, manufacturer, provider, hardwareId))
                {
                    continue;
                }
                candidates.Add(new InstalledHardwareDriver(
                    $"pnp:{deviceId}",
                    name,
                    deviceClass,
                    manufacturer.Trim(),
                    provider.Trim(),
                    driverKey?.Version ?? "—",
                    driverKey?.Date,
                    hardwareId,
                    driverKey?.InfName,
                    true));
            }
        }
        catch (Exception exception) when (exception is ManagementException or UnauthorizedAccessException)
        {
            issues.Add($"Present PnP devices: {exception.Message}");
        }

        // A present device's own driver key is already its row; reading it again as a
        // registration showed the same adapter a second time as "not connected".
        candidates.AddRange(ReadInstalledDriverRegistrations(issues, presentDriverKeys));
        // Network printers have no present PnP device, so their KX driver is read from the
        // print spooler's driver list.
        // A USB-connected Kyocera printer also has a PnP row; the KX row replaces it.
        var printers = ReadKyoceraPrinterDrivers(issues);
        var packages = AggregateDriverPackages(candidates);
        return printers.Count == 0
            ? packages
            : [.. packages.Where(static driver => !(driver.DeviceClass.Equals("Printer", StringComparison.OrdinalIgnoreCase) &&
                    (driver.Manufacturer.Contains("Kyocera", StringComparison.OrdinalIgnoreCase) || driver.Provider.Contains("Kyocera", StringComparison.OrdinalIgnoreCase)))),
               .. printers];
    }

    // A device without a "Driver" value has no driver installed, which is normal. A driver key
    // that is named but cannot be read is reported, because the device would otherwise be taken
    // for a Microsoft device and drop out of the driver view without a word.
    private static DeviceDriverKey? ReadDeviceDriverKey(string deviceId, ICollection<string> issues)
    {
        try
        {
            using var device = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{deviceId}");
            if (device?.GetValue("Driver") is not string path || string.IsNullOrWhiteSpace(path))
            {
                return null;
            }
            using var key = Registry.LocalMachine.OpenSubKey($@"{DriverClassPath}\{path}");
            if (key is null)
            {
                issues.Add($"Driver key of {deviceId}: {path} does not exist.");
                return null;
            }
            return new DeviceDriverKey(path, Read(key, "ProviderName"), Read(key, "DriverVersion"),
                NormalizeDate(Read(key, "DriverDate")), Read(key, "InfPath"));
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            issues.Add($"Driver key of {deviceId}: {exception.Message}");
            return null;
        }
    }

    private static IReadOnlyList<InstalledHardwareDriver> ReadInstalledDriverRegistrations(
        ICollection<string> issues, IReadOnlySet<string> presentDriverKeys)
    {
        var results = new List<InstalledHardwareDriver>();
        try
        {
            using var classes = Registry.LocalMachine.OpenSubKey(DriverClassPath);
            if (classes is null)
            {
                return [];
            }
            foreach (var className in classes.GetSubKeyNames())
            {
                using var classKey = classes.OpenSubKey(className);
                if (classKey is null)
                {
                    continue;
                }
                var classLabel = Read(classKey, "Class") ?? className;
                foreach (var instanceName in classKey.GetSubKeyNames().Where(static name => NumericKeyRegex().IsMatch(name)))
                {
                    if (presentDriverKeys.Contains($@"{className}\{instanceName}"))
                    {
                        continue;
                    }
                    try
                    {
                        using var instance = classKey.OpenSubKey(instanceName);
                        if (instance is null)
                        {
                            continue;
                        }
                        var name = Read(instance, "DriverDesc");
                        var provider = Read(instance, "ProviderName");
                        var version = Read(instance, "DriverVersion");
                        var hardwareId = Read(instance, "MatchingDeviceId");
                        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(provider) ||
                            string.IsNullOrWhiteSpace(version) || !ShouldInventory(name, classLabel, provider, provider, hardwareId))
                        {
                            continue;
                        }
                        results.Add(new InstalledHardwareDriver(
                            $"driver-registration:{className}:{instanceName}",
                            name,
                            classLabel,
                            provider,
                            provider,
                            version,
                            NormalizeDate(Read(instance, "DriverDate")),
                            hardwareId,
                            Read(instance, "InfPath"),
                            false));
                    }
                    catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
                    {
                        issues.Add($"{className}\\{instanceName}: {exception.Message}");
                    }
                }
            }
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            issues.Add($"Installed driver registrations: {exception.Message}");
        }
        return results;
    }

    internal static IReadOnlyList<InstalledHardwareDriver> AggregateDriverPackages(IEnumerable<InstalledHardwareDriver> candidates)
    {
        var results = new List<InstalledHardwareDriver>();
        foreach (var group in candidates.GroupBy(DriverPackageKey, StringComparer.OrdinalIgnoreCase))
        {
            var items = group.ToArray();
            var present = items.Where(static item => item.IsPresent).ToArray();
            var representative = (present.Length > 0 ? present : items)
                .OrderByDescending(static item => Specificity(item.DeviceName))
                .First();
            var distinctNames = items.Select(static item => item.DeviceName)
                .Distinct(StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
            var memberNames = group.Key.Equals("razer:suite", StringComparison.OrdinalIgnoreCase)
                ? items.Select(RazerProductName)
                    .Where(static value => value is not null)
                    .Select(static value => value!)
                    .Distinct(StringComparer.CurrentCultureIgnoreCase)
                    .Order(StringComparer.CurrentCultureIgnoreCase)
                    .ToArray()
                : distinctNames;
            var name = FriendlyPackageName(group.Key, representative, memberNames);
            if (group.Key.Equals("intel:rst", StringComparison.OrdinalIgnoreCase))
            {
                // The row is the live storage controller: its version, hardware ID and INF come
                // from that one device. A retained registration of a disconnected controller on a
                // newer driver must not make the live one look updated, so with a live controller
                // only live devices count, and with several the oldest driver decides. Only
                // readable versions count; a device without a driver record reads "—".
                representative = (present.Length > 0 ? present : items)
                    .Where(static item => NumericVersionRegex().IsMatch(item.InstalledVersion))
                    .OrderByDescending(static item => item.HardwareId?.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase) == true)
                    .ThenBy(static item => item.InstalledVersion, Comparer<string>.Create(VersionOrder.Compare))
                    .FirstOrDefault() ?? representative;
            }
            // The hardware ID belongs to the device whose version the row shows.
            var hardwareId = !string.IsNullOrWhiteSpace(representative.HardwareId)
                ? representative.HardwareId
                : items.Select(static item => item.HardwareId).FirstOrDefault(static value => !string.IsNullOrWhiteSpace(value));
            results.Add(representative with
            {
                Identity = DriverUpdateIdentity.ForGroup(group.Key, items),
                DeviceName = name,
                HardwareId = hardwareId,
                IsPresent = present.Length > 0,
                DeviceCount = memberNames.Length,
                GroupMembers = memberNames
            });
        }
        return results;
    }

    private static string FriendlyPackageName(
        string key,
        InstalledHardwareDriver representative,
        IReadOnlyList<string> distinctNames)
    {
        if (key.Equals("western-digital:elements", StringComparison.OrdinalIgnoreCase)) return "WD Elements 25A3";
        if (key.Equals("razer:suite", StringComparison.OrdinalIgnoreCase)) return "Razer peripherals";
        if (key.Equals("intel:chipset", StringComparison.OrdinalIgnoreCase)) return "Intel Z490 Chipset Device Software";
        if (key.Equals("intel:management-engine", StringComparison.OrdinalIgnoreCase)) return "Intel Management Engine components";
        if (key.Equals("intel:rst", StringComparison.OrdinalIgnoreCase)) return "Intel Rapid Storage Technology";
        if (key.StartsWith("razer:", StringComparison.OrdinalIgnoreCase))
        {
            return key[6..].ToUpperInvariant() switch
            {
                "0067" => "Razer Naga Trinity",
                "026C" => "Razer Huntsman V2",
                "02CF" => "Razer Huntsman V3 Pro 8KHz",
                "0518" => "Razer Nommo Pro",
                "0C04" => "Razer Firefly V2",
                "0E05" => "Razer Kiyo Pro",
                var product => $"Razer device {product}"
            };
        }
        if (representative.InfName?.Equals("iastorav.inf", StringComparison.OrdinalIgnoreCase) == true)
        {
            return "Intel Rapid Storage Technology";
        }
        if (representative.Provider.Contains("Intel", StringComparison.OrdinalIgnoreCase) &&
            representative.DeviceClass.Equals("System", StringComparison.OrdinalIgnoreCase) &&
            distinctNames.Count > 1)
        {
            return "Intel Z490 Chipset Device Software";
        }
        if (distinctNames.All(static name => name.Contains("VMware", StringComparison.OrdinalIgnoreCase)))
        {
            return "VMware virtual network driver";
        }
        return distinctNames.Count > 1
            ? $"{representative.Provider} driver package ({distinctNames.Count} devices)"
            : representative.DeviceName;
    }

    private static string DriverPackageKey(InstalledHardwareDriver driver)
    {
        if (IsWesternDigitalExternal(driver)) return "western-digital:elements";
        if (IsTpLinkTbe400Uh(driver)) return "tp-link:archer-tbe400uh";
        if (driver.Provider.Contains("Razer", StringComparison.OrdinalIgnoreCase))
        {
            return "razer:suite";
        }
        if (driver.Provider.Contains("Intel", StringComparison.OrdinalIgnoreCase))
        {
            // After Intel's RST driver is installed the controller is named "... RST Premium
            // Controller" and uses an oemNN.inf, so it must stay in the same row.
            if (driver.InfName?.Equals("iastorav.inf", StringComparison.OrdinalIgnoreCase) == true ||
                driver.DeviceName.Contains("Rapid Storage", StringComparison.OrdinalIgnoreCase) ||
                Regex.IsMatch(driver.DeviceName, @"\bRST\b", RegexOptions.CultureInvariant))
                return "intel:rst";
            if (IsIntelManagementComponent(driver)) return "intel:management-engine";
            if (driver.DeviceClass.Equals("System", StringComparison.OrdinalIgnoreCase)) return "intel:chipset";
        }
        var inf = driver.InfName ?? driver.HardwareId ?? driver.DeviceName;
        return $"{driver.Provider}|{inf}|{driver.InstalledVersion}";
    }

    private static bool IsIntelManagementComponent(InstalledHardwareDriver driver) =>
        driver.DeviceName.Contains("Management Engine", StringComparison.OrdinalIgnoreCase) ||
        driver.DeviceName.Contains("iCLS", StringComparison.OrdinalIgnoreCase) ||
        driver.DeviceName.Contains("Dynamic Application Loader", StringComparison.OrdinalIgnoreCase) ||
        driver.DeviceName.Contains("WMI Provider", StringComparison.OrdinalIgnoreCase);

    private static string? RazerProductName(InstalledHardwareDriver driver)
    {
        var product = RazerProductRegex().Match(driver.HardwareId ?? string.Empty);
        if (!product.Success) return null;
        return product.Groups["product"].Value.ToUpperInvariant() switch
        {
            "0067" => "Razer Naga Trinity",
            "026C" => "Razer Huntsman V2",
            "02CF" => "Razer Huntsman V3 Pro 8KHz",
            "0518" => "Razer Nommo Pro",
            "0C04" => "Razer Firefly V2",
            "0E05" => "Razer Kiyo Pro",
            var value => $"Razer device {value}"
        };
    }

    private static bool ShouldInventory(string name, string deviceClass, string manufacturer, string provider, string? hardwareId)
    {
        if (!IsMicrosoftProvider(provider))
        {
            return true;
        }
        var identity = $"{name}|{manufacturer}|{hardwareId}";
        return identity.Contains("VID_1058", StringComparison.OrdinalIgnoreCase) ||
               identity.Contains("USBSTOR\\DISK&VEN_WD", StringComparison.OrdinalIgnoreCase) ||
               identity.Contains("WD Elements", StringComparison.OrdinalIgnoreCase) ||
               (identity.Contains("VEN_10EC", StringComparison.OrdinalIgnoreCase) &&
                deviceClass.Equals("MEDIA", StringComparison.OrdinalIgnoreCase));
    }

    private static ManufacturerDriverResult OfficialSourceOrVendorSoftware(
        InstalledHardwareDriver driver,
        string? razerSynapseVersion)
    {
        if (driver.Provider.Contains("Intel", StringComparison.OrdinalIgnoreCase))
        {
            if (driver.InfName?.Equals("iastorav.inf", StringComparison.OrdinalIgnoreCase) == true ||
                driver.DeviceName.Contains("Rapid Storage", StringComparison.OrdinalIgnoreCase))
            {
                return OfficialSourceOnly(driver, "Intel Rapid Storage Technology", IntelRapidStorageTenEleven,
                    "Intel publishes a 10th/11th-generation RST package, but recommends OEM validation for customized storage/RAID drivers. Package and INF version schemes are not compared; no update is claimed.");
            }
            if (driver.DeviceName.Contains("Management Engine", StringComparison.OrdinalIgnoreCase) ||
                driver.DeviceName.Contains("iCLS", StringComparison.OrdinalIgnoreCase) ||
                driver.DeviceName.Contains("Dynamic Application Loader", StringComparison.OrdinalIgnoreCase) ||
                driver.DeviceName.Contains("WMI Provider", StringComparison.OrdinalIgnoreCase))
            {
                return OfficialSourceOnly(driver, "Intel Management Engine components", IntelManagementEngine,
                    "Intel publishes generic Management Engine components, but its own guidance gives motherboard/OEM packages priority. The component INF version is not the umbrella package version; no update is claimed.");
            }
            if (driver.DeviceClass.Equals("System", StringComparison.OrdinalIgnoreCase))
            {
                return OfficialSourceOnly(driver, "Intel Chipset Device Software", IntelChipsetSoftware,
                    "Intel's chipset package primarily installs device-identification INF files. Its package version is not comparable with this device INF version; no update is claimed.");
            }
            return OfficialSourceOnly(driver, "Intel Driver & Support Assistant", IntelDsaHome,
                "Intel provides a hardware-aware official scan for this component, but Intel DSA is not installed or integrated with NaxUpdater. No update is claimed.");
        }
        if (driver.Provider.Contains("Razer", StringComparison.OrdinalIgnoreCase))
        {
            return !string.IsNullOrWhiteSpace(razerSynapseVersion)
                ? new ManufacturerDriverResult(
                    driver,
                    ManufacturerDriverStatus.VendorSoftwareManaged,
                    null,
                    "Razer Synapse",
                    RazerFirmwareCatalog,
                    $"Installed Razer Synapse {razerSynapseVersion} owns driver servicing for this device. No separate driver update is claimed; repeated interfaces are collapsed into one INF package.",
                    null)
                : OfficialSourceOnly(driver, "Razer Synapse", RazerFirmwareCatalog,
                    "Razer publishes driver applicability through Synapse and its support channel, but Synapse was not detected. No update is claimed.");
        }
        if (driver.Provider.Contains("Micro-Star", StringComparison.OrdinalIgnoreCase))
        {
            return OfficialSourceOnly(driver, "MSI MAG Z490 TOMAHAWK", MsiBoardSupport,
                "This MSI-specific component requires comparison through the exact motherboard support channel. No update is claimed.");
        }
        if (driver.HardwareId?.Contains("VEN_10EC", StringComparison.OrdinalIgnoreCase) == true)
        {
            return OfficialSourceOnly(driver, "MSI MAG Z490 TOMAHAWK audio", MsiBoardSupport,
                "Realtek's guidance requires the motherboard-OEM audio package because a generic audio driver can omit customizations. No update is claimed.");
        }
        return NoVerifiedCatalog(driver, driver.Provider, null,
            "The driver package is inventoried, but no exact manufacturer catalog identity is available. No action is offered.");
    }

    private static ManufacturerDriverResult OfficialSourceOnly(
        InstalledHardwareDriver driver,
        string source,
        Uri uri,
        string message) =>
        new(driver, ManufacturerDriverStatus.OfficialSourceOnly, null, source, uri, message, null, ManufacturerCheckEvidence.SupportGuidance);

    private static ManufacturerDriverResult OfficialSourceOnly(
        InstalledHardwareDriver driver,
        string source,
        Uri uri,
        string availableVersion,
        string message) =>
        new(driver, ManufacturerDriverStatus.OfficialSourceOnly, availableVersion, source, uri, message, null, ManufacturerCheckEvidence.ReferenceRelease);

    private static string? ReadInstalledProgramVersion(string displayName)
    {
        foreach (var (hive, view) in new[]
                 {
                     (RegistryHive.LocalMachine, RegistryView.Registry64),
                     (RegistryHive.LocalMachine, RegistryView.Registry32),
                     (RegistryHive.CurrentUser, RegistryView.Registry64),
                     (RegistryHive.CurrentUser, RegistryView.Registry32)
                 })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var uninstall = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (uninstall is null) continue;
                foreach (var keyName in uninstall.GetSubKeyNames())
                {
                    using var key = uninstall.OpenSubKey(keyName);
                    if (key?.GetValue("DisplayName")?.ToString()?.Equals(displayName, StringComparison.OrdinalIgnoreCase) == true)
                    {
                        return key.GetValue("DisplayVersion")?.ToString()?.Trim() is { Length: > 0 } version
                            ? version
                            : "installed";
                    }
                }
            }
            catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
            {
                // Continue through the remaining registry scopes.
            }
        }
        return null;
    }

    private static ManufacturerDriverResult Current(InstalledHardwareDriver driver, string? available, string source, Uri uri, string message,
        ManufacturerCheckEvidence evidence = ManufacturerCheckEvidence.LiveCatalog) =>
        new(driver, evidence == ManufacturerCheckEvidence.LiveCatalog ? ManufacturerDriverStatus.Current : ManufacturerDriverStatus.OfficialSourceOnly,
            available, source, uri, message, null, evidence);

    private static ManufacturerDriverResult NoVerifiedCatalog(InstalledHardwareDriver driver, string source, Uri? uri, string message) =>
        new(driver, ManufacturerDriverStatus.NoVerifiedCatalog, null, source, uri, message, null);

    private static ManufacturerDriverResult Error(InstalledHardwareDriver driver, string source, Uri uri, string message) =>
        new(driver, ManufacturerDriverStatus.Error, null, source, uri, message, null);

    internal static string NormalizeNvidiaVersion(string version)
    {
        var parts = version.Split('.');
        if (parts.Length == 4 && int.TryParse(parts[2], out var build) && int.TryParse(parts[3], out var revision))
        {
            var compact = $"{Math.Abs(build) % 10}{Math.Abs(revision):0000}";
            return $"{compact[..3]}.{compact[3..]}";
        }
        return version;
    }

    internal static Uri NvidiaDriverHomeForCulture(string? cultureName) =>
        cultureName?.StartsWith("de", StringComparison.OrdinalIgnoreCase) == true
            ? NvidiaDriverHomeDe
            : NvidiaDriverHomeEn;

    // The newest final WHQL Game Ready driver in NVIDIA's driver service answer; betas,
    // Studio (CRD) and feature-preview drivers are skipped.
    internal static (string Version, string Id)? NewestGameReadyDriver(string json)
    {
        using var document = System.Text.Json.JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("IDS", out var ids) || ids.ValueKind != System.Text.Json.JsonValueKind.Array) return null;
        (string Version, string Id)? newest = null;
        foreach (var entry in ids.EnumerateArray())
        {
            if (!entry.TryGetProperty("downloadInfo", out var info)) continue;
            string Field(string name) => info.TryGetProperty(name, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() ?? "" : "";
            var version = Field("Version");
            if (Field("IsWHQL") != "1" || Field("IsBeta") != "0" || Field("IsCRD") != "0" || Field("IsFeaturePreview") is not ("0" or "") ||
                !Uri.UnescapeDataString(Field("Name")).Contains("Game Ready", StringComparison.OrdinalIgnoreCase) ||
                !Regex.IsMatch(version, @"^[0-9]{3}\.[0-9]{2}$") || !Regex.IsMatch(Field("ID"), "^[0-9]+$")) continue;
            if (newest is null || VersionOrder.Compare(version, newest.Value.Version) > 0) newest = (version, Field("ID"));
        }
        return newest;
    }

    internal static Uri NvidiaDetailsUri(string resultId, string? cultureName)
    {
        var region = cultureName?.StartsWith("de", StringComparison.OrdinalIgnoreCase) == true
            ? "de-de"
            : "en-us";
        return new Uri($"https://www.nvidia.com/{region}/drivers/details/{Uri.EscapeDataString(resultId)}/");
    }

    internal static string NormalizeTpLinkVersion(string version)
    {
        var parts = version.Split('.', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 4 ? string.Join('.', parts.Skip(1)) : version;
    }

    internal static string ProjectTpLinkVersion(string catalogVersion, string installedVersion)
    {
        var catalogParts = catalogVersion.Split('.', StringSplitOptions.RemoveEmptyEntries);
        var installedParts = installedVersion.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (catalogParts.Length >= 4 && installedParts.Length >= 4 &&
            catalogParts[0].StartsWith("50", StringComparison.Ordinal) &&
            installedParts[0].StartsWith("51", StringComparison.Ordinal))
        {
            catalogParts[0] = installedParts[0];
            return string.Join('.', catalogParts);
        }
        return catalogVersion;
    }

    internal static bool RealtekCatalogIsNewer(string installedVersion, string? installedDate, string catalogVersion, string? catalogDate)
    {
        var installedCore = string.Join('.', installedVersion.Split('.').Take(3));
        return VersionOrder.Compare(catalogVersion, installedCore) > 0;
    }

    private static readonly Uri NvidiaSeriesList = new("https://www.nvidia.com/Download/API/lookupValueSearch.aspx?TypeID=2");

    // Desktop GeForce RTX cards map to NVIDIA's "GeForce RTX <generation> Series".
    // Notebook GPUs use other driver packages and stay without a verified catalog.
    internal static string? NvidiaSeriesName(string deviceName) =>
        NvidiaRtxRegex().Match(deviceName) is { Success: true } match && !deviceName.Contains("Laptop", StringComparison.OrdinalIgnoreCase)
            ? $"GeForce RTX {match.Groups["generation"].Value} Series"
            : null;

    private static bool IsNvidiaDisplayDriver(InstalledHardwareDriver driver) =>
        driver.Provider.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) &&
        driver.DeviceName.Contains("GeForce", StringComparison.OrdinalIgnoreCase);

    private static bool IsRealtek8125(InstalledHardwareDriver driver) =>
        driver.HardwareId?.Contains("VEN_10EC&DEV_8125", StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsIntelI219(InstalledHardwareDriver driver) =>
        driver.HardwareId?.Contains("VEN_8086&DEV_15BC", StringComparison.OrdinalIgnoreCase) == true ||
        driver.DeviceName.Contains("I219-V", StringComparison.OrdinalIgnoreCase);

    private static bool IsTpLinkTbe400Uh(InstalledHardwareDriver driver) =>
        driver.HardwareId?.Contains("VID_3625&PID_010A", StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsDellAw3423DwDriver(InstalledHardwareDriver driver) =>
        driver.DeviceName.Contains("AW3423DW", StringComparison.OrdinalIgnoreCase) ||
        driver.HardwareId?.Contains("DELA1E4", StringComparison.OrdinalIgnoreCase) == true ||
        driver.HardwareId?.Contains("VID_187C&PID_100B", StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsWesternDigitalExternal(InstalledHardwareDriver driver) =>
        driver.DeviceName.Contains("WD Elements", StringComparison.OrdinalIgnoreCase) ||
        driver.HardwareId?.Contains("VID_1058&PID_25A3", StringComparison.OrdinalIgnoreCase) == true ||
        driver.HardwareId?.Contains("USBSTOR\\DISKWD", StringComparison.OrdinalIgnoreCase) == true ||
        driver.HardwareId?.Contains("USBSTOR\\DISK&VEN_WD&PROD_ELEMENTS_25A3", StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsMicrosoftProvider(string provider) =>
        provider.Equals("Microsoft", StringComparison.OrdinalIgnoreCase) ||
        provider.Equals("Microsoft Corporation", StringComparison.OrdinalIgnoreCase) ||
        provider.Equals("Windows", StringComparison.OrdinalIgnoreCase);

    private static int Specificity(string value) =>
        value.Count(char.IsLetterOrDigit) +
        (value.Contains("WD Elements", StringComparison.OrdinalIgnoreCase) ? 100 : 0) +
        (value.Contains("Razer ", StringComparison.OrdinalIgnoreCase) ? 40 : 0) -
        (value.Contains("compliant", StringComparison.OrdinalIgnoreCase) ? 20 : 0) -
        (value.Contains("USB Input Device", StringComparison.OrdinalIgnoreCase) ? 20 : 0);

    private static string? NormalizeDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try
        {
            if (value.Length >= 14 && value.Take(14).All(char.IsDigit))
            {
                return ManagementDateTimeConverter.ToDateTime(value).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
        }
        catch
        {
            // Continue with ordinary date parsing.
        }
        return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var parsed) ||
               DateTime.TryParse(value, CultureInfo.CurrentCulture, DateTimeStyles.AllowWhiteSpaces, out parsed)
            ? parsed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : value.Trim();
    }

    private static string? Text(object? value) => value?.ToString()?.Trim() is { Length: > 0 } text ? text : null;

    private static IReadOnlyList<string> Strings(object? value) => value switch
    {
        string[] values => values.Where(static item => !string.IsNullOrWhiteSpace(item)).ToArray(),
        string text when !string.IsNullOrWhiteSpace(text) => [text],
        _ => []
    };

    private static string? Read(RegistryKey key, string name) =>
        key.GetValue(name)?.ToString()?.Trim() is { Length: > 0 } value ? value : null;

    [GeneratedRegex(@"^\d{4}$", RegexOptions.CultureInvariant)]
    private static partial Regex NumericKeyRegex();

    [GeneratedRegex(@"GeForce\s+RTX\s+(?<generation>[2-5]0)\d{2}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NvidiaRtxRegex();

    [GeneratedRegex(@"(?im)^\s*(?<hash>[0-9a-f]{64})\s+")]
    private static partial Regex Sha256Regex();

    [GeneratedRegex(@"^\d+(?:\.\d+)+$")]
    private static partial Regex NumericVersionRegex();

    [GeneratedRegex(@"utility\s+version\s+(?<version>\d+(?:\.\d+){3})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IntelChipsetVersionRegex();

    [GeneratedRegex(@"(?:50|51)02\.\d+\.\d+\.\d+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TpLinkVersionRegex();

    [GeneratedRegex(@"https://static\.tp-link\.com/upload/driver/[^""<>]*?(?<version>5\d{3}\.\d+\.\d+\.\d+)\.zip", RegexOptions.CultureInvariant)]
    private static partial Regex TpLinkPackageRegex();

    [GeneratedRegex(@"/upload/driver/\d{4}/\d{6}/(?<date>\d{8})/")]
    private static partial Regex TpLinkUploadDateRegex();

    [GeneratedRegex(@"Release\s+(?<version>\d+(?:\.\d+)+).*?(?<date>20\d{2}-\d{2}-\d{2}|July\s+20\d{2})", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex IntelEthernetReleaseRegex();

    [GeneratedRegex(@"VID_1532&PID_(?<product>[0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RazerProductRegex();

    private sealed record DeviceDriverKey(string Path, string? Provider, string? Version, string? Date, string? InfName);

    private sealed record IntelDriverPayload(
        string DriverVersion,
        Uri DownloadUri,
        string FileName,
        string Sha256,
        string InfPath);
}
