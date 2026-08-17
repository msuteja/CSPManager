using System.Text;

namespace CspWebConfigService.Services;

// Produces a compact, ordered narrative for one request. Keeping the sequence
// counter here makes the daily text log readable without adding a logging
// package or coupling business logic to a specific text layout.
public sealed class RequestWorkflowLog
{
    private const string Separator =
        "================================================================================";
    private readonly AppLogger _logger;
    private readonly string _requestId;
    private readonly string _site;
    private readonly string _target;
    private readonly string _channel;
    private int _step;

    public RequestWorkflowLog(
        AppLogger logger,
        string requestId,
        string site,
        string target,
        string channel)
    {
        _logger = logger;
        _requestId = requestId;
        _site = site;
        _target = target;
        _channel = channel;

        _logger.Information(BuildBoundary("START", null));
    }

    public void Information(string action, string details) =>
        _logger.Information(BuildMessage(action, details));

    public void Warning(string action, string details) =>
        _logger.Warning(BuildMessage(action, details));

    public void Error(Exception exception, string action, string details) =>
        _logger.Error(exception, BuildMessage(action, details));

    public void Complete(string status, string details)
    {
        string message = BuildMessage("COMPLETE", details, status);
        if (status.Equals("Success", StringComparison.OrdinalIgnoreCase))
            _logger.Information(message);
        else
            _logger.Warning(message);

        _logger.Information(BuildBoundary("END", status));
    }

    private string BuildMessage(string action, string details, string? status = null)
    {
        int step = Interlocked.Increment(ref _step);
        var message = new StringBuilder();
        message.AppendLine($"REQUEST {_requestId}");
        message.AppendLine($"  STEP    : {step:00}");
        message.AppendLine($"  ACTION  : {action.ToUpperInvariant()}");
        if (!string.IsNullOrWhiteSpace(status))
            message.AppendLine($"  STATUS  : {status}");
        message.AppendLine($"  SITE    : {_site}");
        message.AppendLine($"  TARGET  : {_target}");
        message.AppendLine($"  CHANNEL : {_channel}");
        message.AppendLine("  DETAILS :");
        AppendDetails(message, details);
        return message.ToString().TrimEnd();
    }

    private string BuildBoundary(string state, string? status)
    {
        var message = new StringBuilder();
        message.AppendLine(Separator);
        message.AppendLine($"REQUEST {_requestId} {state}");
        message.AppendLine($"  SITE    : {_site}");
        message.AppendLine($"  TARGET  : {_target}");
        message.AppendLine($"  CHANNEL : {_channel}");
        if (!string.IsNullOrWhiteSpace(status))
            message.AppendLine($"  STATUS  : {status}");
        message.Append(Separator);
        return message.ToString();
    }

    private static void AppendDetails(StringBuilder message, string details)
    {
        string normalized = details
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        string[] detailLines = normalized
            .Split(new[] { "; ", "\n" }, StringSplitOptions.RemoveEmptyEntries);

        if (detailLines.Length == 0)
        {
            message.AppendLine("    (none)");
            return;
        }

        foreach (string rawDetail in detailLines)
        {
            string detail = rawDetail.Trim();
            int equals = detail.IndexOf('=');
            if (equals > 0 && equals < detail.Length - 1)
            {
                string name = detail[..equals].Trim();
                string value = detail[(equals + 1)..].Trim();
                message.AppendLine($"    {name,-14}: {value}");
            }
            else
            {
                message.AppendLine($"    {detail}");
            }
        }
    }
}
