using CspWebConfigService.Models;

namespace CspWebConfigService.Services;

// Validates only sources that a request is introducing. Existing/deleted
// sources are not contacted, so a dead source can still be removed or replaced.
public sealed class UrlReachabilityValidator
{
    private static readonly HttpClient SharedHttpClient = CreateHttpClient();
    private readonly HttpClient _httpClient;
    private readonly AppLogger _logger;

    public UrlReachabilityValidator(AppLogger logger, HttpClient? httpClient = null)
    {
        _logger = logger;
        _httpClient = httpClient ?? SharedHttpClient;
    }

    public async Task ValidateIntroducedSourcesAsync(
        IReadOnlyList<CspOperation> operations,
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        List<string> sources = operations
            .SelectMany(operation => operation.Action switch
            {
                "add" => operation.Urls,
                "edit" => operation.UrlReplacements.Select(item => item.NewUrl),
                _ => Enumerable.Empty<string>()
            })
            .Distinct(StringComparer.Ordinal)
            .ToList();

        foreach (string source in sources)
        {
            Uri validationUri = CreateValidationUri(source);
            _logger.Information(
                "Checking URL/source reachability. Source={Source}; ValidationUrl={ValidationUrl}; TimeoutSeconds={Timeout}",
                source,
                validationUri,
                timeoutSeconds);

            using var request = new HttpRequestMessage(HttpMethod.Get, validationUri);
            request.Headers.UserAgent.ParseAdd("CspWebConfigService/1.0");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

            try
            {
                using HttpResponseMessage response = await _httpClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    timeout.Token);
                int statusCode = (int)response.StatusCode;
                bool reachable =
                    statusCode is >= 200 and < 400 ||
                    statusCode is 401 or 403 or 405 or 429;
                if (!reachable)
                {
                    throw new InvalidOperationException(
                        $"URL/source '{source}' failed reachability validation. " +
                        $"GET {validationUri} returned HTTP {statusCode} ({response.ReasonPhrase}).");
                }

                if (statusCode >= 400)
                {
                    _logger.Warning(
                        "URL/source is reachable but returned a restricted-access response. Source={Source}; StatusCode={StatusCode}; FinalUrl={FinalUrl}",
                        source,
                        statusCode,
                        response.RequestMessage?.RequestUri ?? validationUri);
                }
                else
                {
                    _logger.Information(
                        "URL/source reachability succeeded. Source={Source}; StatusCode={StatusCode}; FinalUrl={FinalUrl}",
                        source,
                        statusCode,
                        response.RequestMessage?.RequestUri ?? validationUri);
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new InvalidOperationException(
                    $"URL/source '{source}' failed reachability validation because " +
                    $"{validationUri} did not respond within {timeoutSeconds} second(s).");
            }
            catch (HttpRequestException ex)
            {
                throw new InvalidOperationException(
                    $"URL/source '{source}' failed reachability validation for " +
                    $"{validationUri}: {ex.Message}",
                    ex);
            }
        }
    }

    private static Uri CreateValidationUri(string source)
    {
        string candidate = source.Trim();
        if (candidate.StartsWith("//", StringComparison.Ordinal))
            candidate = "https:" + candidate;
        else if (candidate.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
            candidate = "https://" + candidate[6..];
        else if (candidate.StartsWith("ws://", StringComparison.OrdinalIgnoreCase))
            candidate = "http://" + candidate[5..];
        else if (!candidate.Contains("://", StringComparison.Ordinal))
            candidate = "https://" + candidate;

        // A wildcard CSP host cannot be requested directly. Checking its base
        // host is the simplest deterministic approximation.
        candidate = candidate.Replace("://*.", "://", StringComparison.OrdinalIgnoreCase);

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.Host) ||
            !string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new InvalidDataException(
                $"URL/source '{source}' cannot be converted to a valid HTTP or HTTPS address for reachability validation.");
        }

        if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new InvalidDataException(
                $"URL/source '{source}' cannot contain a query string or fragment in a CSP request.");
        }

        return uri;
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10
        };
        return new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }
}
