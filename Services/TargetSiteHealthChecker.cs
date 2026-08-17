using CspWebConfigService.Models;

namespace CspWebConfigService.Services;

public sealed class TargetSiteHealthChecker
{
    private static readonly HttpClient SharedHttpClient = CreateHttpClient();
    private readonly HttpClient _httpClient;
    private readonly AppLogger _logger;

    public TargetSiteHealthChecker(AppLogger logger, HttpClient? httpClient = null)
    {
        _logger = logger;
        _httpClient = httpClient ?? SharedHttpClient;
    }

    public async Task<SiteHealthResult> CheckAsync(
        string siteName,
        string targetName,
        TargetOptions target,
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, target.HealthCheckUrl);
        request.Headers.UserAgent.ParseAdd("CSPManager/1.0");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        _logger.Information(
            "Checking target site health. Site={Site}; Target={Target}; Url={HealthCheckUrl}; " +
            "AllowedStatusCodes={AllowedStatusCodes}; TimeoutSeconds={Timeout}",
            siteName,
            targetName,
            target.HealthCheckUrl,
            string.Join(",", target.HealthyStatusCodes),
            timeoutSeconds);

        try
        {
            using HttpResponseMessage response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token);
            int statusCode = (int)response.StatusCode;
            Uri finalUrl = response.RequestMessage?.RequestUri ?? new Uri(target.HealthCheckUrl);
            if (!target.HealthyStatusCodes.Contains(statusCode))
            {
                string failure =
                    $"Site '{siteName}', target '{targetName}' health check failed. " +
                    $"GET {target.HealthCheckUrl} " +
                    $"returned HTTP {statusCode} ({response.ReasonPhrase}); final URL: {finalUrl}. " +
                    $"Expected: {string.Join(", ", target.HealthyStatusCodes)}.";
                _logger.Warning(failure);
                return SiteHealthResult.Failure(failure);
            }

            string success =
                $"Site '{siteName}', target '{targetName}' is healthy. GET {target.HealthCheckUrl} " +
                $"returned HTTP {statusCode}; final URL: {finalUrl}.";
            _logger.Information(success);
            return SiteHealthResult.Success(success);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            string failure =
                $"Site '{siteName}', target '{targetName}' health check failed because " +
                $"{target.HealthCheckUrl} did not respond within {timeoutSeconds} second(s).";
            _logger.Warning(failure);
            return SiteHealthResult.Failure(failure);
        }
        catch (HttpRequestException ex)
        {
            string failure =
                $"Site '{siteName}', target '{targetName}' health check failed for " +
                $"{target.HealthCheckUrl}: {ex.Message}";
            _logger.Warning(failure);
            return SiteHealthResult.Failure(failure);
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
            UseDefaultCredentials = true,
            // Health checks only target the configured internal/localhost IIS
            // endpoints. Accept their certificate even when its chain/name is
            // not trusted by the service account.
            ServerCertificateCustomValidationCallback =
                HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
        };
        return new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }
}

public sealed record SiteHealthResult(bool Healthy, string Message)
{
    public static SiteHealthResult Success(string message) => new(true, message);
    public static SiteHealthResult Failure(string message) => new(false, message);
}
