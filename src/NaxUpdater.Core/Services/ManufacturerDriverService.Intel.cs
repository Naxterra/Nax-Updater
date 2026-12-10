using System.Net;
using System.Text.RegularExpressions;
using NaxUpdater.Core.Models;

namespace NaxUpdater.Core.Services;

public sealed partial class ManufacturerDriverService
{
    // These are Intel's own alternate-language pages for the same download record.
    // Do not turn a blocked English page into a cached or third-party answer.
    private async Task<IntelRelease> ReadIntelReleaseAsync(Uri page, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(RequestTimeout);
        var id = Regex.Match(page.AbsolutePath, @"/download/(?<id>\d+)/").Groups["id"].Value;
        var regional = new Uri("https://www.intel.cn" + page.AbsolutePath.Replace("/www/us/en/", "/www/cn/zh/", StringComparison.Ordinal));
        Exception? last = null;
        foreach (var source in new[] { page, regional })
        {
            try
            {
                var html = await GetStringAsync(source, deadline.Token, allowTransientRetry: false);
                var version = IntelReleaseVersion(html, id);
                if (version is null) throw new InvalidDataException("Intel's response did not identify the requested download and its release version.");
                return new(version, html, source);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (OperationCanceledException) { throw new TimeoutException($"{page.Host} did not respond within {RequestTimeout.TotalSeconds:0} seconds."); }
            catch (Exception exception) { last = exception; }
        }
        // A locally blocked regional site must not require weakening TLS or DNS
        // policy. Read the original, allowlisted main-site page in the normal browser
        // runtime, then require the same exact download-record metadata.
        try
        {
            var html = await ReadManufacturerBrowserAsync(page, body => IntelReleaseVersion(body, id) is not null, deadline.Token);
            return new(IntelReleaseVersion(html, id)!, html, page);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception exception) { last = exception; }
        throw new InvalidDataException("Intel's current release could not be verified from its official download pages.", last);
    }

    private static readonly TimeSpan IntelRegexTimeout = TimeSpan.FromSeconds(2);

    internal static string? IntelReleaseVersion(string html, string downloadId)
    {
        if (string.IsNullOrEmpty(downloadId)) return null;
        var metaVersions = new HashSet<string>(StringComparer.Ordinal);
        var metaIdentity = false;
        foreach (Match tag in Regex.Matches(html, @"<meta(?=[\s/>])[^<>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, IntelRegexTimeout))
        {
            var attributes = ParseHtmlTagAttributes(tag.Value);
            if (!attributes.TryGetValue("content", out var content)) continue;
            if (attributes.TryGetValue("name", out var name) && name.Equals("DownloadVersion", StringComparison.OrdinalIgnoreCase) &&
                Regex.IsMatch(content, @"^\d+(?:\.\d+){1,4}$", RegexOptions.CultureInvariant, IntelRegexTimeout))
                metaVersions.Add(content);
            if (attributes.TryGetValue("property", out var property) && property.Equals("og:url", StringComparison.OrdinalIgnoreCase))
            {
                if (IsIntelDownloadUri(content, downloadId)) metaIdentity = true;
                else if (HasDifferentIntelDownloadId(content, downloadId)) return null;
            }
        }

        var canonicalIdentity = false;
        foreach (Match tag in Regex.Matches(html, @"<link(?=[\s/>])[^<>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, IntelRegexTimeout))
        {
            var attributes = ParseHtmlTagAttributes(tag.Value);
            if (!attributes.TryGetValue("rel", out var rel) || !attributes.TryGetValue("href", out var href)) continue;
            if (!rel.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Contains("canonical", StringComparer.OrdinalIgnoreCase)) continue;
            if (IsIntelDownloadUri(href, downloadId)) canonicalIdentity = true;
            else if (HasDifferentIntelDownloadId(href, downloadId)) return null;
        }
        if (metaIdentity && metaVersions.Count == 1) return metaVersions.First();

        // Intel migrated some Download Center pages (such as 727998) to a newer AEM
        // template whose og:url points to dc-page-placeholder.html and omits the
        // DownloadVersion meta tag. Require both a verified canonical link for the
        // exact download ID and a single teaser info section confirming the same ID.
        if (!canonicalIdentity) return null;

        var sections = ExtractBalancedElementsByClass(html, "div", "cmp-teaser__info-section");
        if (sections.Count != 1) return null;

        var sectionIds = new List<string>();
        var sectionVersions = new List<string>();
        foreach (var rawInfo in ExtractBalancedElementsByClass(sections[0], "span", "cmp-teaser__required-info"))
        {
            var stripped = Regex.Replace(rawInfo, @"<[^<>]+>", " ", RegexOptions.CultureInvariant, IntelRegexTimeout);
            var text = Regex.Replace(WebUtility.HtmlDecode(stripped), @"\s+", " ", RegexOptions.CultureInvariant, IntelRegexTimeout).Trim();
            var matchedId = Regex.Match(text, @"^ID\s*#\s*(?<id>\d+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, IntelRegexTimeout);
            if (matchedId.Success) sectionIds.Add(matchedId.Groups["id"].Value);
            var matchedVersion = Regex.Match(text, @"^(?:Version|版本)\s+(?<version>\d+(?:\.\d+){1,4})$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, IntelRegexTimeout);
            if (matchedVersion.Success) sectionVersions.Add(matchedVersion.Groups["version"].Value);
        }
        return sectionIds.Count == 1 && sectionIds[0].Equals(downloadId, StringComparison.Ordinal) && sectionVersions.Count == 1
            ? sectionVersions[0]
            : null;
    }

    private static List<string> ExtractBalancedElementsByClass(string html, string tagName, string requiredClass)
    {
        var results = new List<string>();
        var pattern = $@"<(?<close>/)?{tagName}(?=[\s/>])[^<>]*>";
        var captureStart = -1;
        var captureDepth = 0;
        foreach (Match match in Regex.Matches(html, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, IntelRegexTimeout))
        {
            if (match.Groups["close"].Success)
            {
                if (captureStart >= 0 && --captureDepth == 0)
                {
                    results.Add(html[captureStart..match.Index]);
                    captureStart = -1;
                }
                continue;
            }
            if (match.Value.EndsWith("/>", StringComparison.Ordinal)) continue;
            if (captureStart >= 0)
            {
                captureDepth++;
                continue;
            }
            var attributes = ParseHtmlTagAttributes(match.Value);
            if (attributes.TryGetValue("class", out var classes) &&
                classes.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Contains(requiredClass, StringComparer.OrdinalIgnoreCase))
            {
                captureStart = match.Index + match.Length;
                captureDepth = 1;
            }
        }
        return results;
    }

    private static Dictionary<string, string> ParseHtmlTagAttributes(string tag)
    {
        var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in Regex.Matches(tag, @"(?<=\s)(?<key>[a-zA-Z][a-zA-Z0-9:-]*)\s*=\s*(?:""(?<dq>[^""]*)""|'(?<sq>[^']*)')", RegexOptions.CultureInvariant, IntelRegexTimeout))
            attributes[match.Groups["key"].Value] = WebUtility.HtmlDecode(match.Groups["dq"].Success ? match.Groups["dq"].Value : match.Groups["sq"].Value);
        return attributes;
    }

    private static bool IsIntelDownloadUri(string value, string downloadId) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
        uri.Host is "www.intel.com" or "www.intel.cn" &&
        Regex.IsMatch(uri.AbsolutePath, @"/download/" + Regex.Escape(downloadId) + @"/", RegexOptions.CultureInvariant, IntelRegexTimeout);

    private static bool HasDifferentIntelDownloadId(string value, string downloadId)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            uri.Host is not ("www.intel.com" or "www.intel.cn")) return false;
        var match = Regex.Match(uri.AbsolutePath, @"/download/(?<id>\d+)/", RegexOptions.CultureInvariant, IntelRegexTimeout);
        return match.Success && !match.Groups["id"].Value.Equals(downloadId, StringComparison.Ordinal);
    }

    internal async Task<ManufacturerDriverResult> CheckIntelManagementEngineAsync(InstalledHardwareDriver driver, CancellationToken token)
    {
        try
        {
            var release = await ReadIntelReleaseAsync(IntelManagementEngine, token);
            return OfficialSourceOnly(driver, "Intel Management Engine components", release.Source, release.Version,
                $"Intel's live Management Engine catalog lists package {release.Version}. Individual component INF versions cannot be compared with this package version; motherboard-specific applicability remains with the OEM.")
                with { CheckEvidence = ManufacturerCheckEvidence.LiveCatalog };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception exception) { return Error(driver, "Intel Management Engine components", IntelManagementEngine, exception.Message); }
    }

    internal async Task<ManufacturerDriverResult> CheckIntelRstAsync(InstalledHardwareDriver driver, CancellationToken token)
    {
        try
        {
            var release = await ReadIntelReleaseAsync(IntelRapidStorageTenEleven, token);
            var reference = CheckIntelRst(driver);
            if (release.Version != "18.7.6.1010.3")
                return OfficialSourceOnly(driver, "Intel Rapid Storage Technology", release.Source, release.Version,
                    $"Intel's live RST catalog lists package {release.Version}. Its exact storage-controller INF applicability has not been verified, so no installation or current-version claim is made.")
                    with { CheckEvidence = ManufacturerCheckEvidence.LiveCatalog };
            if (reference.ExecutableUpdate?.ExecutionPlan is { Sha256: { } hash } && !release.Html.Contains(hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Intel's current RST package hash did not match the verified installer.");
            var comparable = NumericVersionRegex().IsMatch(driver.InstalledVersion) && driver.HardwareId is not null &&
                Regex.IsMatch(driver.HardwareId, @"VEN_8086&DEV_06D[0-9A-F]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return reference with
            {
                CheckEvidence = ManufacturerCheckEvidence.LiveCatalog,
                SourceUri = release.Source,
                Status = comparable && reference.Status == ManufacturerDriverStatus.OfficialSourceOnly ? ManufacturerDriverStatus.Current : reference.Status,
                Message = comparable
                    ? $"Intel's live RST catalog lists package {release.Version} with driver 18.7.6.1010 for this controller; installed is {driver.InstalledVersion}."
                    : reference.Message
            };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception exception) { return Error(driver, "Intel Rapid Storage Technology", IntelRapidStorageTenEleven, exception.Message); }
    }

    private sealed record IntelRelease(string Version, string Html, Uri Source);
}
