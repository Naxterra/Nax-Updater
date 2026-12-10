using System.Net;
using NaxUpdater.Core.Models;
using NaxUpdater.Core.Services;

internal static class NvidiaSeriesRegression
{
    public static async Task RunAsync(Action<bool, string> assert)
    {
        assert(ManufacturerDriverService.NvidiaSeriesName("NVIDIA GeForce RTX 5080") == "GeForce RTX 50 Series" &&
               ManufacturerDriverService.NvidiaSeriesName("NVIDIA GeForce RTX 3060 Ti") == "GeForce RTX 30 Series" &&
               ManufacturerDriverService.NvidiaSeriesName("NVIDIA GeForce RTX 5070 Laptop GPU") is null &&
               ManufacturerDriverService.NvidiaSeriesName("NVIDIA GeForce GTX 1080") is null,
            "A GeForce card was mapped to the wrong NVIDIA product series.");

        // NVIDIA's series list: 120 is the RTX 30 series, 131 the RTX 50 series. An RTX 5080
        // must get the driver list of its exact product in the RTX 50 series.
        // nvidia_driver_service_gives_the_newest_game_ready_driver: NVIDIA's old search page
        // stopped at 617.42 while its driver service listed 621.01; betas, Studio drivers
        // and other products must not count.
        var hash = new string('c', 64);
        var pages = new Dictionary<string, string>
        {
            ["TypeID=2"] =
                "<LookupValue><Name>GeForce RTX 50 Series</Name><Value>131</Value></LookupValue>" +
                "<LookupValue><Name>GeForce RTX 30 Series</Name><Value>120</Value></LookupValue>",
            ["TypeID=3&ParentID=131"] =
                "<LookupValue><Name>NVIDIA GeForce RTX 5090</Name><Value>1066</Value></LookupValue>" +
                "<LookupValue><Name>NVIDIA GeForce RTX 5080</Name><Value>1065</Value></LookupValue>",
            ["psid=120"] = Service(("278153", "616.56", "0", "0")),
            ["psid=131&pfid=1066"] = Service(("299999", "699.99", "0", "0")),
            ["psid=131&pfid=1065"] = Service(("282412", "621.01", "0", "0"), ("282500", "622.10", "1", "0"), ("282501", "622.20", "0", "1"), ("280103", "617.42", "0", "0")),
            ["/Windows/621.01/621.01-desktop-win10-win11-64bit-international-dch-whql.exe.sha256"] =
                $"{hash}  621.01-desktop-win10-win11-64bit-international-dch-whql.exe\n"
        };
        using var http = new HttpClient(new Respond(pages));
        var driver = new InstalledHardwareDriver("pci:nvidia", "NVIDIA GeForce RTX 5080", "Display", "NVIDIA", "NVIDIA", "32.0.16.1692", null, null, null);
        var result = await new ManufacturerDriverService(http).CheckNvidiaAsync(driver, CancellationToken.None);
        assert(result.Status == ManufacturerDriverStatus.Available && result.AvailableVersion == "621.01" &&
               result.ExecutableUpdate?.ExecutionPlan?.Sha256 == hash,
            $"An RTX 5080 was not checked against NVIDIA's newest Game Ready driver for its product: {result.Status} · {result.AvailableVersion} · {result.Message}");
        var current = await new ManufacturerDriverService(http).CheckNvidiaAsync(driver with { InstalledVersion = "32.0.16.2101" }, CancellationToken.None);
        assert(current is { Status: ManufacturerDriverStatus.Current, AvailableVersion: "621.01" },
            $"The installed 621.01 was not current against NVIDIA's 621.01: {current.Status} · {current.AvailableVersion}");

        // nvidia_transient_503_recovers_on_retry_while_404_fails_immediately: NVIDIA's edge
        // intermittently returns a single HTTP 503; GetStringAsync must retry transient 503s
        // without retrying permanent 404 errors.
        var flakyHandler = new FlakyRespond(pages, failQuery: "psid=131&pfid=1065", failStatus: HttpStatusCode.ServiceUnavailable, failCount: 2);
        using var flakyHttp = new HttpClient(flakyHandler);
        var retries = 0;
        var recovered = await new ManufacturerDriverService(flakyHttp) { RetryDelay = (_, _) => { retries++; return Task.CompletedTask; } }
            .CheckNvidiaAsync(driver with { InstalledVersion = "32.0.16.2101" }, CancellationToken.None);
        assert(recovered is { Status: ManufacturerDriverStatus.Current, AvailableVersion: "621.01" } && retries == 2,
            $"Transient NVIDIA HTTP 503 did not recover after retries: {recovered.Status} · retries={retries} · {recovered.Message}");

        var notFoundHandler = new FlakyRespond(pages, failQuery: "TypeID=2", failStatus: HttpStatusCode.NotFound, failCount: 5);
        using var notFoundHttp = new HttpClient(notFoundHandler);
        var notFoundRetries = 0;
        var failed = await new ManufacturerDriverService(notFoundHttp) { RetryDelay = (_, _) => { notFoundRetries++; return Task.CompletedTask; } }
            .CheckNvidiaAsync(driver, CancellationToken.None);
        assert(failed.Status == ManufacturerDriverStatus.Error && notFoundRetries == 0 && notFoundHandler.FailureHits == 1,
            $"Permanent HTTP 404 was retried unexpectedly: retries={notFoundRetries}, hits={notFoundHandler.FailureHits}.");

        // nvidia_transient_exhaustion_clamps_retry_after_and_does_not_retry_timeout: three
        // consecutive 503s fail after 2 retries, Retry-After deltas above 5s clamp to 5s,
        // and request timeouts fail on the first attempt without retrying.
        var exhaustedHandler = new FlakyRespond(pages, failQuery: "TypeID=2", failStatus: HttpStatusCode.ServiceUnavailable, failCount: 5,
            retryAfterDelta: TimeSpan.FromSeconds(30));
        using var exhaustedHttp = new HttpClient(exhaustedHandler);
        var delays = new List<TimeSpan>();
        var exhausted = await new ManufacturerDriverService(exhaustedHttp) { RetryDelay = (d, _) => { delays.Add(d); return Task.CompletedTask; } }
            .CheckNvidiaAsync(driver, CancellationToken.None);
        assert(exhausted.Status == ManufacturerDriverStatus.Error && exhaustedHandler.FailureHits == 3 &&
               delays.Count == 2 && delays.All(d => d == TimeSpan.FromSeconds(5)),
            $"Transient 503 exhaustion or Retry-After clamping failed: hits={exhaustedHandler.FailureHits}, delays=[{string.Join(",", delays)}].");

        var rateLimitedHandler = new FlakyRespond(pages, failQuery: "TypeID=2", failStatus: HttpStatusCode.TooManyRequests, failCount: 1,
            retryAfterDate: DateTimeOffset.UtcNow.AddSeconds(60));
        using var rateLimitedHttp = new HttpClient(rateLimitedHandler);
        var dateDelays = new List<TimeSpan>();
        var recoveredFrom429 = await new ManufacturerDriverService(rateLimitedHttp) { RetryDelay = (d, _) => { dateDelays.Add(d); return Task.CompletedTask; } }
            .CheckNvidiaAsync(driver with { InstalledVersion = "32.0.16.2101" }, CancellationToken.None);
        assert(recoveredFrom429 is { Status: ManufacturerDriverStatus.Current, AvailableVersion: "621.01" } &&
               dateDelays.Count == 1 && dateDelays[0] == TimeSpan.FromSeconds(5),
            $"HTTP 429 with HTTP-date Retry-After did not clamp and recover: {recoveredFrom429.Status}, delays=[{string.Join(",", dateDelays)}].");

        var timeoutHits = 0;
        var timeoutRetries = 0;
        using var timeoutHttp = new HttpClient(new TimeoutRespond(() => timeoutHits++));
        var timedOut = await new ManufacturerDriverService(timeoutHttp)
        {
            RequestTimeout = TimeSpan.FromMilliseconds(40),
            RetryDelay = (_, _) => { timeoutRetries++; return Task.CompletedTask; }
        }.CheckNvidiaAsync(driver, CancellationToken.None);
        assert(timedOut.Status == ManufacturerDriverStatus.Error && timeoutHits == 1 && timeoutRetries == 0,
            $"Request timeout retried unexpectedly: hits={timeoutHits}, retries={timeoutRetries}.");
    }

    private sealed class TimeoutRespond(Action onHit) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            onHit();
            await Task.Delay(TimeSpan.FromSeconds(5), token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private sealed class FlakyRespond(Dictionary<string, string> pages, string failQuery, HttpStatusCode failStatus, int failCount,
        TimeSpan? retryAfterDelta = null, DateTimeOffset? retryAfterDate = null) : HttpMessageHandler
    {
        public int FailureHits { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            if (uri.Query.Contains(failQuery, StringComparison.Ordinal) && FailureHits < failCount)
            {
                FailureHits++;
                var response = new HttpResponseMessage(failStatus) { RequestMessage = request };
                if (retryAfterDelta is { } delta) response.Headers.RetryAfter = new(delta);
                else if (retryAfterDate is { } date) response.Headers.RetryAfter = new(date);
                return Task.FromResult(response);
            }
            var body = pages.FirstOrDefault(p => uri.AbsolutePath == p.Key || uri.Query.Contains(p.Key, StringComparison.Ordinal)).Value;
            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request }
                : new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new StringContent(body) });
        }
    }

    private static string Service(params (string Id, string Version, string Beta, string Studio)[] drivers) =>
        "{\"Success\":\"1\",\"IDS\":[" + string.Join(",", drivers.Select(static d =>
            $"{{\"downloadInfo\":{{\"ID\":\"{d.Id}\",\"Version\":\"{d.Version}\",\"IsWHQL\":\"1\",\"IsBeta\":\"{d.Beta}\",\"IsCRD\":\"{d.Studio}\",\"IsFeaturePreview\":\"0\",\"Name\":\"GeForce%20Game%20Ready%20Driver\"}}}}")) + "]}";

    private sealed class Respond(Dictionary<string, string> pages) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            var body = pages.FirstOrDefault(p => uri.AbsolutePath == p.Key || uri.Query.Contains(p.Key, StringComparison.Ordinal)).Value;
            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new StringContent(body) });
        }
    }
}
