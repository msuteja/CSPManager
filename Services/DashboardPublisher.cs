using System.Text;
using System.Text.Json;
using System.Xml;
using CspWebConfigService.Models;

namespace CspWebConfigService.Services;

public sealed class DashboardPublisher
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly AppLogger _logger;
    private DateTime _lastDataPublish = DateTime.MinValue;

    public DashboardPublisher(AppLogger logger)
    {
        _logger = logger;
    }

    public void Initialize(ServiceOptions options)
    {
        foreach ((string siteName, SiteOptions site) in options.Sites)
        {
            try
            {
                Directory.CreateDirectory(site.DashboardOutputDirectory);
                WriteText(site, "index.html", DashboardHtml.IndexPage);
                WriteText(site, "health.html", DashboardHtml.HealthPage);
                WriteText(site, "logs.html", DashboardHtml.LogsPage);
                WriteText(site, "policies.html", DashboardHtml.PoliciesPage);
                WriteText(site, "dashboard.css", DashboardHtml.Styles);
                WriteText(site, "health.js", DashboardHtml.HealthScript);
                WriteText(site, "logs.js", DashboardHtml.LogsScript);
                WriteText(site, "policies.js", DashboardHtml.PoliciesScript);
            }
            catch (Exception ex)
            {
                _logger.Error(
                    ex,
                    "Could not initialize dashboard files. Site={Site}; Directory={Dashboard}",
                    siteName,
                    site.DashboardOutputDirectory);
            }
        }

        _lastDataPublish = DateTime.MinValue;
        PublishData(options, force: true);
    }

    public void PublishData(ServiceOptions options, bool force = false)
    {
        if (!force && DateTime.Now - _lastDataPublish <
            TimeSpan.FromSeconds(options.DashboardPublishIntervalSeconds))
        {
            return;
        }

        List<RequestResult> auditResults = ReadAuditResults(options);
        foreach ((string siteName, SiteOptions site) in options.Sites)
        {
            try
            {
                List<RequestResult> siteResults = auditResults
                    .Where(result => BelongsToSite(result, siteName, options))
                    .ToList();
                PublishLogs(site, siteName, siteResults);
                PublishPolicies(
                    options,
                    siteName,
                    site,
                    BuildLatestSourceUpdates(siteResults));
            }
            catch (Exception ex)
            {
                _logger.Error(
                    ex,
                    "Could not publish dashboard data. Site={Site}; Directory={Dashboard}",
                    siteName,
                    site.DashboardOutputDirectory);
            }
        }

        _lastDataPublish = DateTime.Now;
    }

    public void PublishHealth(ServiceOptions options, string status, string message)
    {
        foreach ((string siteName, SiteOptions site) in options.Sites)
        {
            try
            {
                var health = new
                {
                    status,
                    message,
                    site = siteName,
                    baseUrl = site.BaseUrl,
                    lastHeartbeat = DateTime.Now,
                    staleAfterSeconds = options.HealthStaleAfterSeconds,
                    targetCount = site.Targets.Count,
                    serviceName = "CSP Manager"
                };

                WriteJson(site, "health.json", health);
            }
            catch (Exception ex)
            {
                _logger.Error(
                    ex,
                    "Could not publish dashboard health. Site={Site}; Directory={Dashboard}",
                    siteName,
                    site.DashboardOutputDirectory);
            }
        }
    }

    private List<RequestResult> ReadAuditResults(ServiceOptions options)
    {
        var results = new List<RequestResult>();
        if (!Directory.Exists(options.LogDirectory))
            return results;

        foreach (string file in Directory.EnumerateFiles(
                     options.LogDirectory,
                     "csp-audit-*.jsonl",
                     SearchOption.TopDirectoryOnly))
        {
            int lineNumber = 0;
            foreach (string line in File.ReadLines(file))
            {
                lineNumber++;
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                try
                {
                    RequestResult? result = JsonSerializer.Deserialize<RequestResult>(line, JsonOptions);
                    if (result is not null)
                        results.Add(result);
                }
                catch (JsonException ex)
                {
                    _logger.Warning(
                        "Skipped malformed audit entry. File={AuditFile}; Line={Line}; Error={Error}",
                        file,
                        lineNumber,
                        ex.Message);
                }
            }
        }

        return results;
    }

    private static bool BelongsToSite(
        RequestResult result,
        string siteName,
        ServiceOptions options)
    {
        if (!string.IsNullOrWhiteSpace(result.Site))
            return result.Site.Equals(siteName, StringComparison.OrdinalIgnoreCase);

        // Older audit rows did not contain Site. Preserve them only when their
        // target name belongs to exactly one newly configured site.
        if (string.IsNullOrWhiteSpace(result.Target))
            return false;
        List<string> owners = options.Sites
            .Where(item => item.Value.Targets.ContainsKey(result.Target))
            .Select(item => item.Key)
            .ToList();
        return owners.Count == 1 &&
               owners[0].Equals(siteName, StringComparison.OrdinalIgnoreCase);
    }

    private void PublishLogs(
        SiteOptions site,
        string siteName,
        IEnumerable<RequestResult> results)
    {
        var output = new
        {
            generatedAt = DateTime.Now,
            site = siteName,
            rows = results
                .Select(DashboardLogRow.From)
                .OrderByDescending(row => row.ProcessedAt)
                .ToList()
        };

        WriteJson(site, "logs.json", output);
    }

    private void PublishPolicies(
        ServiceOptions options,
        string siteName,
        SiteOptions site,
        IReadOnlyDictionary<string, SourceUpdateInfo> latestSourceUpdates)
    {
        var rows = new List<DashboardPolicyRow>();
        foreach ((string targetName, TargetOptions target) in
                 site.Targets.OrderBy(item => item.Key))
        {
            try
            {
                if (!File.Exists(target.WebConfigPath))
                {
                    rows.Add(DashboardPolicyRow.Error(targetName, "web.config is unavailable."));
                    continue;
                }

                string? value = ReadHeaderValue(target.WebConfigPath, options.HeaderName);
                if (value is null)
                {
                    rows.Add(DashboardPolicyRow.Missing(targetName));
                    continue;
                }

                CspPolicy policy = CspPolicy.Parse(value);
                if (policy.Directives.Count == 0)
                {
                    rows.Add(DashboardPolicyRow.Missing(targetName));
                    continue;
                }

                foreach (CspDirective directive in policy.Directives)
                {
                    if (directive.Sources.Count == 0)
                    {
                        rows.Add(new DashboardPolicyRow(
                            targetName,
                            directive.Name,
                            "—",
                            string.Empty,
                            null,
                            "Configured",
                            "Directive has no source values."));
                        continue;
                    }

                    foreach (string source in directive.Sources)
                    {
                        latestSourceUpdates.TryGetValue(
                            GetPolicyKey(targetName, directive.Name, source),
                            out SourceUpdateInfo? update);
                        rows.Add(new DashboardPolicyRow(
                            targetName,
                            directive.Name,
                            source,
                            update?.RequestId ?? string.Empty,
                            update?.UpdatedAt,
                            "Configured",
                            update is null
                                ? "No tracked update is available for this pre-existing source."
                                : string.Empty));
                    }
                }
            }
            catch (Exception ex)
            {
                rows.Add(DashboardPolicyRow.Error(targetName, ex.Message));
                _logger.Error(
                    ex,
                    "Could not read CSP dashboard data. Site={Site}; Target={Target}",
                    siteName,
                    targetName);
            }
        }

        var output = new
        {
            generatedAt = DateTime.Now,
            site = siteName,
            headerName = options.HeaderName,
            rows
        };

        WriteJson(site, "policies.json", output);
    }

    private static Dictionary<string, SourceUpdateInfo> BuildLatestSourceUpdates(
        IEnumerable<RequestResult> results)
    {
        var updates = new Dictionary<string, SourceUpdateInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (RequestResult result in results
                     .Where(item => item.Successful && item.Changed)
                     .OrderBy(item => item.ProcessedAt))
        {
            if (string.IsNullOrWhiteSpace(result.Target) ||
                string.IsNullOrWhiteSpace(result.RequestId))
            {
                continue;
            }

            foreach (CspOperationResult operation in result.Operations
                         .Where(item => item.Successful))
            {
                foreach (string source in operation.InventorySources)
                {
                    updates[GetPolicyKey(result.Target, operation.Directive, source)] =
                        new SourceUpdateInfo(result.RequestId, result.ProcessedAt);
                }
            }
        }

        return updates;
    }

    private static string GetPolicyKey(string target, string directive, string source) =>
        target + "\u001f" + directive + "\u001f" + source;

    private static string? ReadHeaderValue(string webConfigPath, string headerName)
    {
        var document = new XmlDocument { PreserveWhitespace = true };
        document.Load(webConfigPath);
        XmlElement? configuration = document.DocumentElement;
        XmlElement? customHeaders = FindDirectChild(
            FindDirectChild(
                FindDirectChild(configuration, "system.webServer"),
                "httpProtocol"),
            "customHeaders");

        if (customHeaders?.HasAttribute("configSource") == true ||
            customHeaders?.HasAttribute("file") == true)
        {
            throw new InvalidOperationException(
                "The <customHeaders> element uses configSource or file; " +
                "the external header file is not managed by this service.");
        }

        return customHeaders?.ChildNodes
            .OfType<XmlElement>()
            .FirstOrDefault(element =>
                element.LocalName.Equals("add", StringComparison.OrdinalIgnoreCase) &&
                element.GetAttribute("name").Equals(
                    headerName,
                    StringComparison.OrdinalIgnoreCase))
            ?.GetAttribute("value");
    }

    private static XmlElement? FindDirectChild(XmlElement? parent, string localName) =>
        parent?.ChildNodes.OfType<XmlElement>().FirstOrDefault(element =>
            element.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase));

    private void WriteJson(SiteOptions site, string fileName, object value) =>
        WriteText(site, fileName, JsonSerializer.Serialize(value, JsonOptions));

    private static void WriteText(SiteOptions site, string fileName, string content)
    {
        Directory.CreateDirectory(site.DashboardOutputDirectory);
        string targetPath = Path.Combine(site.DashboardOutputDirectory, fileName);
        string tempPath = targetPath + ".tmp-" + Guid.NewGuid().ToString("N");

        try
        {
            File.WriteAllText(tempPath, content, new UTF8Encoding(false));
            File.Move(tempPath, targetPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    private sealed class DashboardLogRow
    {
        public DateTime ProcessedAt { get; init; }
        public string SourceFileName { get; init; } = string.Empty;
        public string RequestId { get; init; } = string.Empty;
        public string RequestChannel { get; init; } = string.Empty;
        public string Author { get; init; } = string.Empty;
        public string Site { get; init; } = string.Empty;
        public string Target { get; init; } = string.Empty;
        public List<string> Actions { get; init; } = new();
        public List<string> Directives { get; init; } = new();
        public int ChangedUrlCount { get; init; }
        public string Status { get; init; } = string.Empty;
        public string Message { get; init; } = string.Empty;
        public string FailureCause { get; init; } = string.Empty;
        public List<DashboardOperationDetail> OperationDetails { get; init; } = new();

        public static DashboardLogRow From(RequestResult result) => new()
        {
            ProcessedAt = result.ProcessedAt,
            SourceFileName = result.SourceFileName,
            RequestId = result.RequestId ?? string.Empty,
            RequestChannel = result.RequestChannel,
            Author = result.Author ?? string.Empty,
            Site = result.Site ?? string.Empty,
            Target = result.Target ?? string.Empty,
            Actions = result.Actions,
            Directives = result.Directives,
            ChangedUrlCount = result.ChangedUrlCount,
            Status = result.Status,
            Message = result.Message,
            FailureCause = result.FailureCause ?? string.Empty,
            OperationDetails = result.Operations
                .OrderBy(operation => operation.Index)
                .Where(operation => !string.IsNullOrWhiteSpace(operation.Message))
                .Select(operation => new DashboardOperationDetail(
                    operation.Status,
                    operation.Message))
                .ToList()
        };
    }

    private sealed record DashboardOperationDetail(string Status, string Message);

    private sealed record DashboardPolicyRow(
        string Target,
        string Directive,
        string Source,
        string RequestId,
        DateTime? LastUpdated,
        string Status,
        string Note)
    {
        public static DashboardPolicyRow Missing(string target) =>
            new(target, "—", "—", string.Empty, null, "Missing", "No local CSP header is configured.");

        public static DashboardPolicyRow Error(string target, string message) =>
            new(target, "—", "—", string.Empty, null, "Error", message);
    }

    private sealed record SourceUpdateInfo(string RequestId, DateTime UpdatedAt);
}
