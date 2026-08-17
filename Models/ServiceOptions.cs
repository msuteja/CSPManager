using System.Text.Json;
using System.Text.Json.Serialization;

namespace CspWebConfigService.Models;

public sealed class SettingsFile
{
    public ServiceOptions CspService { get; set; } = new();
}

public sealed class SiteOptions
{
    public string BaseUrl { get; set; } = string.Empty;
    public string DashboardOutputDirectory { get; set; } = string.Empty;
    public Dictionary<string, TargetOptions> Targets { get; set; } = new();
}

public sealed class TargetOptions
{
    public string WebConfigPath { get; set; } = string.Empty;
    public string SiteDirectory { get; set; } = string.Empty;
    public string IncomingDirectory { get; set; } = string.Empty;
    public string AdminIncomingDirectory { get; set; } = string.Empty;
    public string ProcessedDirectory { get; set; } = string.Empty;
    public string FailedDirectory { get; set; } = string.Empty;
    public string HealthCheckPath { get; set; } = string.Empty;
    public List<int> HealthyStatusCodes { get; set; } = new() { 200 };

    [JsonIgnore]
    public string HealthCheckUrl { get; set; } = string.Empty;

    [JsonIgnore]
    public string BackupDirectory { get; set; } = string.Empty;

}

public sealed class ServiceOptions
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public string LogDirectory { get; set; } = @"C:\CSPManager\logs";
    public string HeaderName { get; set; } = "Content-Security-Policy";

    public int PollIntervalSeconds { get; set; } = 2;
    public int FileReadyRetryCount { get; set; } = 10;
    public int FileReadyDelayMilliseconds { get; set; } = 250;
    public int SiteHealthCheckTimeoutSeconds { get; set; } = 10;
    public long MaxRequestFileSizeBytes { get; set; } = 1_048_576;
    public bool CreateBackups { get; set; } = true;
    public bool AllowUnknownDirectives { get; set; }
    public int DashboardPublishIntervalSeconds { get; set; } = 10;
    public int HealthStaleAfterSeconds { get; set; } = 45;

    public Dictionary<string, SiteOptions> Sites { get; set; } = new();

    [JsonIgnore]
    public int TargetCount => Sites.Values.Sum(site => site.Targets.Count);

    public static ServiceOptions Load(string configPath, string baseDirectory)
    {
        if (!File.Exists(configPath))
            throw new FileNotFoundException("appsettings.json was not found.", configPath);

        return Parse(File.ReadAllText(configPath), baseDirectory);
    }

    internal static ServiceOptions Parse(string json, string baseDirectory)
    {
        var settings = JsonSerializer.Deserialize<SettingsFile>(json, JsonOptions)
            ?? throw new InvalidDataException("appsettings.json is empty.");

        settings.CspService.NormalizeAndValidate(baseDirectory);
        return settings.CspService;
    }

    public SiteOptions GetSite(string site)
    {
        if (Sites.TryGetValue(site, out SiteOptions? configuredSite))
            return configuredSite;

        throw new KeyNotFoundException(
            $"Unknown site '{site}'. Valid sites: {string.Join(", ", Sites.Keys.OrderBy(x => x))}.");
    }

    public TargetOptions GetTarget(string site, string target)
    {
        SiteOptions configuredSite = GetSite(site);
        if (!configuredSite.Targets.TryGetValue(target, out TargetOptions? configuredTarget))
        {
            throw new KeyNotFoundException(
                $"Unknown target '{target}' for site '{site}'. Valid targets: " +
                $"{string.Join(", ", configuredSite.Targets.Keys.OrderBy(x => x))}.");
        }

        if (!File.Exists(configuredTarget.WebConfigPath))
        {
            throw new FileNotFoundException(
                $"The web.config for site '{site}', target '{target}' does not exist or " +
                $"the service cannot access it: '{configuredTarget.WebConfigPath}'.",
                configuredTarget.WebConfigPath);
        }

        return configuredTarget;
    }

    public string GetTargetPath(string site, string target) =>
        GetTarget(site, target).WebConfigPath;

    public void CreateDirectories()
    {
        Directory.CreateDirectory(LogDirectory);
        foreach (SiteOptions site in Sites.Values)
        {
            Directory.CreateDirectory(site.DashboardOutputDirectory);
            foreach (TargetOptions target in site.Targets.Values)
            {
                Directory.CreateDirectory(target.IncomingDirectory);
                Directory.CreateDirectory(target.AdminIncomingDirectory);
                Directory.CreateDirectory(target.ProcessedDirectory);
                Directory.CreateDirectory(target.FailedDirectory);
                Directory.CreateDirectory(target.BackupDirectory);
            }
        }
    }

    private void NormalizeAndValidate(string baseDirectory)
    {
        LogDirectory = ResolvePath(LogDirectory, baseDirectory);
        ValidateServiceSettings();

        if (Sites is null || Sites.Count == 0)
            throw new InvalidOperationException("At least one site is required in Sites.");

        var normalizedSites = new Dictionary<string, SiteOptions>(StringComparer.OrdinalIgnoreCase);
        var dashboardDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var siteDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var processingDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var webConfigPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach ((string rawSiteName, SiteOptions? configuredSite) in Sites)
        {
            string siteName = ValidateName(rawSiteName, "Site");
            if (configuredSite is null)
                throw new InvalidOperationException($"Site '{siteName}' cannot be null.");

            if (!Uri.TryCreate(configuredSite.BaseUrl, UriKind.Absolute, out Uri? baseUri) ||
                (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps) ||
                !string.IsNullOrEmpty(baseUri.Query) ||
                !string.IsNullOrEmpty(baseUri.Fragment))
            {
                throw new InvalidOperationException(
                    $"Site '{siteName}' BaseUrl must be an absolute HTTP or HTTPS URL " +
                    "without a query string or fragment, for example http://localhost:8080/.");
            }
            configuredSite.BaseUrl = new UriBuilder(baseUri)
            {
                Path = "/",
                Query = string.Empty,
                Fragment = string.Empty
            }.Uri.AbsoluteUri;

            configuredSite.DashboardOutputDirectory = ResolvePath(
                configuredSite.DashboardOutputDirectory,
                baseDirectory);
            if (!dashboardDirectories.Add(configuredSite.DashboardOutputDirectory))
            {
                throw new InvalidOperationException(
                    $"Site '{siteName}' shares DashboardOutputDirectory " +
                    $"'{configuredSite.DashboardOutputDirectory}' with another site. " +
                    "Every site must have its own dashboard directory.");
            }

            if (configuredSite.Targets is null || configuredSite.Targets.Count == 0)
                throw new InvalidOperationException($"Site '{siteName}' requires at least one target.");

            var normalizedTargets =
                new Dictionary<string, TargetOptions>(StringComparer.OrdinalIgnoreCase);
            foreach ((string rawTargetName, TargetOptions? configuredTarget) in
                     configuredSite.Targets)
            {
                string targetName = ValidateName(rawTargetName, "Target");
                if (configuredTarget is null)
                {
                    throw new InvalidOperationException(
                        $"Target '{targetName}' in site '{siteName}' cannot be null.");
                }
                NormalizeTarget(
                    siteName,
                    targetName,
                    configuredSite,
                    configuredTarget,
                    baseDirectory,
                    webConfigPaths,
                    siteDirectories,
                    processingDirectories);
                if (!normalizedTargets.TryAdd(targetName, configuredTarget))
                {
                    throw new InvalidOperationException(
                        $"Target '{targetName}' is configured more than once in site '{siteName}'.");
                }
            }

            configuredSite.Targets = normalizedTargets;
            if (!normalizedSites.TryAdd(siteName, configuredSite))
                throw new InvalidOperationException($"Site '{siteName}' is configured more than once.");
        }

        Sites = normalizedSites;
    }

    private void ValidateServiceSettings()
    {
        if (PollIntervalSeconds < 1 || PollIntervalSeconds > 3600)
            throw new InvalidOperationException("PollIntervalSeconds must be between 1 and 3600.");
        if (FileReadyRetryCount < 1 || FileReadyRetryCount > 100)
            throw new InvalidOperationException("FileReadyRetryCount must be between 1 and 100.");
        if (FileReadyDelayMilliseconds < 50 || FileReadyDelayMilliseconds > 60_000)
            throw new InvalidOperationException("FileReadyDelayMilliseconds must be between 50 and 60000.");
        if (SiteHealthCheckTimeoutSeconds < 1 || SiteHealthCheckTimeoutSeconds > 120)
            throw new InvalidOperationException("SiteHealthCheckTimeoutSeconds must be between 1 and 120.");
        if (MaxRequestFileSizeBytes < 1024 || MaxRequestFileSizeBytes > 50 * 1024 * 1024)
            throw new InvalidOperationException("MaxRequestFileSizeBytes must be between 1024 and 52428800.");
        if (DashboardPublishIntervalSeconds < 2 || DashboardPublishIntervalSeconds > 3600)
            throw new InvalidOperationException("DashboardPublishIntervalSeconds must be between 2 and 3600.");
        if (HealthStaleAfterSeconds <= DashboardPublishIntervalSeconds)
            throw new InvalidOperationException("HealthStaleAfterSeconds must be greater than DashboardPublishIntervalSeconds.");
        if (!HeaderName.Equals("Content-Security-Policy", StringComparison.OrdinalIgnoreCase) &&
            !HeaderName.Equals("Content-Security-Policy-Report-Only", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "HeaderName must be Content-Security-Policy or Content-Security-Policy-Report-Only.");
        }
    }

    private static void NormalizeTarget(
        string siteName,
        string targetName,
        SiteOptions site,
        TargetOptions target,
        string baseDirectory,
        HashSet<string> webConfigPaths,
        HashSet<string> siteDirectories,
        HashSet<string> processingDirectories)
    {
        if (string.IsNullOrWhiteSpace(target.WebConfigPath))
        {
            throw new InvalidOperationException(
                $"Target '{targetName}' in site '{siteName}' has no WebConfigPath.");
        }

        target.WebConfigPath = ResolvePath(target.WebConfigPath, baseDirectory);
        if (!Path.GetFileName(target.WebConfigPath)
                .Equals("web.config", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Target '{targetName}' in site '{siteName}' must point to a file named web.config.");
        }
        if (!webConfigPaths.Add(target.WebConfigPath))
        {
            throw new InvalidOperationException(
                $"WebConfigPath '{target.WebConfigPath}' is configured more than once. " +
                "Every target must manage a different web.config.");
        }

        string targetDirectory = Path.GetDirectoryName(target.WebConfigPath)!;
        target.SiteDirectory = string.IsNullOrWhiteSpace(target.SiteDirectory)
            ? targetDirectory
            : ResolvePath(target.SiteDirectory, baseDirectory);
        if (!IsSameOrChildPath(target.WebConfigPath, target.SiteDirectory))
        {
            throw new InvalidOperationException(
                $"Target '{targetName}' in site '{siteName}' WebConfigPath must be inside " +
                $"its SiteDirectory. WebConfigPath: '{target.WebConfigPath}'. " +
                $"SiteDirectory: '{target.SiteDirectory}'.");
        }
        if (!siteDirectories.Add(target.SiteDirectory))
        {
            throw new InvalidOperationException(
                $"SiteDirectory '{target.SiteDirectory}' is configured more than once. " +
                "Every target must have its own site directory.");
        }

        // SiteDirectory is the target's safety boundary. User requests default
        // to its user_csp_request child; every processing directory can still
        // be overridden, but it must stay inside this target directory.
        target.IncomingDirectory = ResolveOptionalDirectory(
            target.IncomingDirectory,
            Path.Combine(target.SiteDirectory, "user_csp_request"),
            baseDirectory);
        target.AdminIncomingDirectory = ResolveOptionalDirectory(
            target.AdminIncomingDirectory,
            Path.Combine(target.IncomingDirectory, "admin-incoming"),
            baseDirectory);
        target.ProcessedDirectory = ResolveOptionalDirectory(
            target.ProcessedDirectory,
            Path.Combine(target.IncomingDirectory, "processed"),
            baseDirectory);
        target.FailedDirectory = ResolveOptionalDirectory(
            target.FailedDirectory,
            Path.Combine(target.IncomingDirectory, "failed"),
            baseDirectory);

        var targetDirectories = new (string Name, string Path)[]
        {
            (nameof(target.IncomingDirectory), target.IncomingDirectory),
            (nameof(target.AdminIncomingDirectory), target.AdminIncomingDirectory),
            (nameof(target.ProcessedDirectory), target.ProcessedDirectory),
            (nameof(target.FailedDirectory), target.FailedDirectory)
        };
        if (targetDirectories
                .Select(item => item.Path)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count() != targetDirectories.Length)
        {
            throw new InvalidOperationException(
                $"Target '{targetName}' in site '{siteName}' must use four different " +
                "incoming, admin-incoming, processed, and failed directories.");
        }

        foreach ((string directoryName, string directoryPath) in targetDirectories)
        {
            if (!IsSameOrChildPath(directoryPath, target.SiteDirectory))
            {
                throw new InvalidOperationException(
                    $"Target '{targetName}' in site '{siteName}' {directoryName} must be " +
                    $"the SiteDirectory itself or one of its subdirectories. Path: " +
                    $"'{directoryPath}'. SiteDirectory: '{target.SiteDirectory}'.");
            }
            if (!processingDirectories.Add(directoryPath))
            {
                throw new InvalidOperationException(
                    $"Processing directory '{directoryPath}' is configured more than once. " +
                    "Every target and channel must use a different directory.");
            }
        }

        // Backups deliberately live under the target subfolder and are not configurable.
        target.BackupDirectory = Path.Combine(target.SiteDirectory, "webconfig-backups");

        if (string.IsNullOrWhiteSpace(target.HealthCheckPath) ||
            Uri.TryCreate(target.HealthCheckPath, UriKind.Absolute, out _))
        {
            throw new InvalidOperationException(
                $"Target '{targetName}' in site '{siteName}' HealthCheckPath must be a relative " +
                "site path, for example /personal-banking/.");
        }
        string healthPath = target.HealthCheckPath.Trim();
        if (!healthPath.StartsWith('/'))
            healthPath = "/" + healthPath;
        Uri healthUri = new(new Uri(site.BaseUrl), healthPath);
        if (!string.IsNullOrEmpty(healthUri.Fragment))
        {
            throw new InvalidOperationException(
                $"Target '{targetName}' in site '{siteName}' HealthCheckPath cannot contain a fragment.");
        }
        target.HealthCheckPath = healthPath;
        target.HealthCheckUrl = healthUri.AbsoluteUri;

        target.HealthyStatusCodes ??= new List<int>();
        target.HealthyStatusCodes = target.HealthyStatusCodes
            .Distinct()
            .OrderBy(code => code)
            .ToList();
        if (target.HealthyStatusCodes.Count == 0 ||
            target.HealthyStatusCodes.Any(code => code is < 200 or > 499))
        {
            throw new InvalidOperationException(
                $"Target '{targetName}' in site '{siteName}' HealthyStatusCodes must contain " +
                "one or more HTTP status codes from 200 to 499. Server-error status codes " +
                "from 500 to 599 cannot be treated as healthy.");
        }
    }

    private static string ResolveOptionalDirectory(
        string configuredPath,
        string defaultPath,
        string baseDirectory) =>
        string.IsNullOrWhiteSpace(configuredPath)
            ? Path.GetFullPath(defaultPath)
            : ResolvePath(configuredPath, baseDirectory);

    private static bool IsSameOrChildPath(string candidate, string parent)
    {
        string relative = Path.GetRelativePath(parent, candidate);
        return relative == "." ||
               (!relative.Equals("..", StringComparison.Ordinal) &&
                !relative.StartsWith(
                    ".." + Path.DirectorySeparatorChar,
                    StringComparison.Ordinal) &&
                !Path.IsPathRooted(relative));
    }

    private static string ValidateName(string rawName, string kind)
    {
        string name = rawName.Trim();
        if (name.Length == 0)
            throw new InvalidOperationException($"{kind} names cannot be blank.");
        if (name.Any(character =>
                !(char.IsLetterOrDigit(character) || character is '-' or '_' or '.')))
        {
            throw new InvalidOperationException(
                $"{kind} '{name}' may contain letters, numbers, dots, hyphens, and underscores only.");
        }
        return name;
    }

    private static string ResolvePath(string path, string baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("A configured path cannot be blank.");

        return Path.GetFullPath(
            Path.IsPathFullyQualified(path)
                ? path
                : Path.Combine(baseDirectory, path));
    }
}
