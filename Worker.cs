using CspWebConfigService.Models;
using CspWebConfigService.Services;

namespace CspWebConfigService;

public sealed class Worker
{
    private readonly AppLogger _logger;
    private readonly ServiceSettings _settings;
    private readonly CspRequestProcessor _processor;
    private readonly DashboardPublisher _dashboard;
    private string? _configurationReloadError;
    private string _healthStatus = "Running";
    private string _healthMessage = "Listener loop completed successfully.";

    public Worker(
        ServiceSettings settings,
        CspRequestProcessor processor,
        DashboardPublisher dashboard,
        AppLogger logger)
    {
        _settings = settings;
        _processor = processor;
        _dashboard = dashboard;
        _logger = logger;
    }

    public async Task RunAsync(CancellationToken stoppingToken)
    {
        ServiceOptions options = _settings.Current;
        options.CreateDirectories();
        LogStartup(options);
        _dashboard.Initialize(options);
        _dashboard.PublishHealth(options, "Running", "Service started successfully.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                ApplySettingsReload();
                options = _settings.Current;
                await _processor.ProcessPendingAsync(options, stoppingToken);
                _dashboard.PublishData(options);
                _healthStatus = _configurationReloadError is null ? "Running" : "Unhealthy";
                _healthMessage = _configurationReloadError ?? "Listener loop completed successfully.";
                _dashboard.PublishHealth(options, _healthStatus, _healthMessage);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _healthStatus = "Unhealthy";
                _healthMessage = ex.Message;
                _logger.Error(ex, "The CSP request scan failed. The service will retry.");
                try
                {
                    _dashboard.PublishHealth(_settings.Current, _healthStatus, _healthMessage);
                }
                catch (Exception dashboardException)
                {
                    _logger.Error(dashboardException, "Could not publish unhealthy dashboard status.");
                }
            }

            try
            {
                await Task.Delay(
                    TimeSpan.FromSeconds(_settings.Current.PollIntervalSeconds),
                    stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        try
        {
            options = _settings.Current;
            _dashboard.PublishData(options, force: true);
            _dashboard.PublishHealth(options, "Stopped", "Service stopped normally.");
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Could not publish final dashboard status.");
        }

        _logger.Information("CSP Manager stopped.");
    }

    private void ApplySettingsReload()
    {
        SettingsReloadResult reload = _settings.ReloadIfChanged();
        if (!reload.ChangeDetected)
            return;

        if (!reload.Applied)
        {
            _configurationReloadError =
                "appsettings.json reload failed; previous settings remain active: " +
                reload.Error!.Message;
            _logger.Error(
                reload.Error!,
                "appsettings.json change was rejected. The service is still running with the previous valid settings. Config={ConfigPath}",
                _settings.ConfigPath);
            return;
        }

        ServiceOptions options = reload.ActiveOptions;
        _configurationReloadError = null;
        _logger.SetDirectory(options.LogDirectory);
        _dashboard.Initialize(options);
        _healthStatus = "Running";
        _healthMessage = "appsettings.json reloaded successfully.";
        _logger.Information(
            "appsettings.json reloaded successfully.\n" +
            "  Config    : {ConfigPath}\n" +
            "  Daily log : {DailyLog}",
            _settings.ConfigPath,
            _logger.GetCurrentLogPath());
        LogConfiguration("Reloaded", options);
    }

    private void LogStartup(ServiceOptions options)
    {
        _logger.Information(
            "CSP Manager started.\n" +
            "  Process ID : {ProcessId}\n" +
            "  Runtime    : {Runtime}\n" +
            "  Config     : {ConfigPath}\n" +
            "  Daily log  : {DailyLog}",
            Environment.ProcessId,
            Environment.Version,
            _settings.ConfigPath,
            _logger.GetCurrentLogPath());
        LogConfiguration("Startup", options);
    }

    private void LogConfiguration(string source, ServiceOptions options)
    {
        _logger.Information(
            "{Source} settings.\n" +
            "  Logs          : {Logs}\n" +
            "  Header        : {Header}\n" +
            "  Sites         : {Sites}\n" +
            "  Targets       : {Targets}\n" +
            "  Poll interval : {PollInterval} second(s)\n" +
            "  Backups       : {CreateBackups}",
            source,
            options.LogDirectory,
            options.HeaderName,
            options.Sites.Count,
            options.TargetCount,
            options.PollIntervalSeconds,
            options.CreateBackups);
        _logger.Information(
            "{Source} processing limits.\n" +
            "  File-ready retries      : {RetryCount}\n" +
            "  File-ready delay (ms)   : {RetryDelay}\n" +
            "  Site health timeout (s) : {HealthTimeout}\n" +
            "  Maximum request bytes   : {MaxSize}\n" +
            "  Dashboard interval (s)  : {DashboardInterval}\n" +
            "  Health stale after (s)  : {HealthStale}",
            source,
            options.FileReadyRetryCount,
            options.FileReadyDelayMilliseconds,
            options.SiteHealthCheckTimeoutSeconds,
            options.MaxRequestFileSizeBytes,
            options.DashboardPublishIntervalSeconds,
            options.HealthStaleAfterSeconds);

        foreach ((string siteName, SiteOptions site) in
                 options.Sites.OrderBy(item => item.Key))
        {
            _logger.Information(
                "Configured site.\n" +
                "  Name      : {Site}\n" +
                "  Base URL  : {BaseUrl}\n" +
                "  Dashboard : {Dashboard}\n" +
                "  Targets   : {TargetCount}",
                siteName,
                site.BaseUrl,
                site.DashboardOutputDirectory,
                site.Targets.Count);

            foreach ((string targetName, TargetOptions target) in
                     site.Targets.OrderBy(item => item.Key))
            {
                _logger.Information(
                    "Configured target.\n" +
                    "  Site                : {Site}\n" +
                    "  Target              : {Target}\n" +
                    "  web.config          : {WebConfig}\n" +
                    "  Site directory      : {SiteDirectory}\n" +
                    "  User incoming       : {Incoming}\n" +
                    "  Admin incoming      : {AdminIncoming}\n" +
                    "  Processed           : {Processed}\n" +
                    "  Failed              : {Failed}\n" +
                    "  Backups             : {Backups}\n" +
                    "  Health URL          : {HealthCheckUrl}\n" +
                    "  Healthy status codes: {HealthyStatusCodes}",
                    siteName,
                    targetName,
                    target.WebConfigPath,
                    target.SiteDirectory,
                    target.IncomingDirectory,
                    target.AdminIncomingDirectory,
                    target.ProcessedDirectory,
                    target.FailedDirectory,
                    target.BackupDirectory,
                    target.HealthCheckUrl,
                    string.Join(",", target.HealthyStatusCodes));
            }
        }
    }
}
