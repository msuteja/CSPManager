using CspWebConfigService;
using CspWebConfigService.Services;

AppLogger? startupLogger = null;

try
{
    string configPath = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
    ServiceSettings settings = ServiceSettings.Load(configPath, AppContext.BaseDirectory);
    var logger = new AppLogger(settings.Current.LogDirectory);
    startupLogger = logger;
    var processor = new CspRequestProcessor(
        new CspWebConfigEditor(logger),
        logger);
    var dashboard = new DashboardPublisher(logger);
    var worker = new Worker(settings, processor, dashboard, logger);

    if (Environment.UserInteractive || args.Contains("--console", StringComparer.OrdinalIgnoreCase))
    {
        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };
        await worker.RunAsync(cancellation.Token);
    }
    else
        WindowsServiceHost.Run("CSPManager", worker.RunAsync);
}
catch (Exception ex)
{
    startupLogger?.Error(ex, "CSP Manager failed to start.");
    Console.Error.WriteLine($"CSP Manager failed to start: {ex.Message}");
    Environment.ExitCode = 1;
}
