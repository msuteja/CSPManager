using CspWebConfigService.Models;

namespace CspWebConfigService.Services;

// Polling the small settings file keeps live reload dependency-free and avoids
// the complexity and duplicate events commonly produced by FileSystemWatcher.
public sealed class ServiceSettings
{
    private readonly string _baseDirectory;
    private string _observedContent;
    private volatile ServiceOptions _current;

    private ServiceSettings(
        string configPath,
        string baseDirectory,
        string initialContent,
        ServiceOptions initialOptions)
    {
        ConfigPath = configPath;
        _baseDirectory = baseDirectory;
        _observedContent = initialContent;
        _current = initialOptions;
    }

    public string ConfigPath { get; }
    public ServiceOptions Current => _current;

    public static ServiceSettings Load(string configPath, string baseDirectory)
    {
        if (!File.Exists(configPath))
            throw new FileNotFoundException("appsettings.json was not found.", configPath);

        string content = File.ReadAllText(configPath);
        ServiceOptions options = ServiceOptions.Parse(content, baseDirectory);
        return new ServiceSettings(configPath, baseDirectory, content, options);
    }

    public SettingsReloadResult ReloadIfChanged()
    {
        string content;
        try
        {
            content = File.ReadAllText(ConfigPath);
        }
        catch (Exception ex)
        {
            return RecordFailure($"<read-error:{ex.GetType().FullName}:{ex.Message}>", ex);
        }

        if (string.Equals(content, _observedContent, StringComparison.Ordinal))
            return SettingsReloadResult.Unchanged(_current);

        // Remember failed content too, so an unchanged typo is logged once
        // rather than on every polling cycle. A corrected file is retried.
        _observedContent = content;
        try
        {
            ServiceOptions updated = ServiceOptions.Parse(content, _baseDirectory);
            updated.CreateDirectories();
            _current = updated;
            return SettingsReloadResult.Success(updated);
        }
        catch (Exception ex)
        {
            return SettingsReloadResult.Failure(_current, ex);
        }
    }

    private SettingsReloadResult RecordFailure(string marker, Exception exception)
    {
        if (string.Equals(marker, _observedContent, StringComparison.Ordinal))
            return SettingsReloadResult.Unchanged(_current);

        _observedContent = marker;
        return SettingsReloadResult.Failure(_current, exception);
    }
}

public sealed record SettingsReloadResult(
    bool ChangeDetected,
    bool Applied,
    ServiceOptions ActiveOptions,
    Exception? Error)
{
    public static SettingsReloadResult Unchanged(ServiceOptions options) =>
        new(false, false, options, null);

    public static SettingsReloadResult Success(ServiceOptions options) =>
        new(true, true, options, null);

    public static SettingsReloadResult Failure(ServiceOptions options, Exception error) =>
        new(true, false, options, error);
}
