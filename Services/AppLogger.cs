using System.Text;

namespace CspWebConfigService.Services;

// Deliberately tiny logger: console output plus a daily text file, using only
// the .NET runtime. Request-level audit records are written separately as JSONL.
public sealed class AppLogger
{
    public const int MaxPhysicalLineLength = 120;
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
    private readonly object _writeLock = new();
    private string _directory;

    public AppLogger(string directory)
    {
        _directory = directory;
    }

    public void Information(string message, params object?[] values) => Write("INFO", null, message, values);

    public void Warning(string message, params object?[] values) => Write("WARN", null, message, values);

    public void Error(Exception exception, string message, params object?[] values) =>
        Write("ERROR", exception, message, values);

    public void SetDirectory(string directory)
    {
        lock (_writeLock)
        {
            _directory = directory;
        }
    }

    public string GetCurrentLogPath()
    {
        lock (_writeLock)
        {
            return BuildPath(_directory, DateTime.Now);
        }
    }

    private void Write(string level, Exception? exception, string message, object?[] values)
    {
        DateTime now = DateTime.Now;
        string entry = BuildEntry(now, level, Format(message, values));
        Console.WriteLine(entry);
        if (exception is not null)
            Console.WriteLine(BuildExceptionDetails(exception));

        try
        {
            lock (_writeLock)
            {
                Directory.CreateDirectory(_directory);
                string path = BuildPath(_directory, now);
                File.AppendAllText(path, entry + Environment.NewLine, Utf8NoBom);
                if (exception is not null)
                {
                    File.AppendAllText(
                        path,
                        BuildExceptionDetails(exception) + Environment.NewLine,
                        Utf8NoBom);
                }
            }
        }
        catch
        {
            // A log write must never stop CSP processing.
        }
    }

    private static string BuildPath(string directory, DateTime date) =>
        Path.Combine(directory, $"service-{date:yyyy-MM-dd}.txt");

    private static string BuildEntry(DateTime now, string level, string message)
    {
        string prefix = $"[{now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] ";
        string normalized = NormalizeNewLines(message);
        string[] logicalLines = normalized.Split('\n');
        var output = new StringBuilder();
        bool firstPhysicalLine = true;

        foreach (string logicalLine in logicalLines)
        {
            int availableWidth = firstPhysicalLine
                ? Math.Max(20, MaxPhysicalLineLength - prefix.Length)
                : MaxPhysicalLineLength;

            foreach (string physicalLine in WrapLine(logicalLine, availableWidth))
            {
                if (output.Length > 0)
                    output.AppendLine();
                if (firstPhysicalLine)
                    output.Append(prefix);
                output.Append(physicalLine);
                firstPhysicalLine = false;
                availableWidth = MaxPhysicalLineLength;
            }
        }

        return output.ToString();
    }

    private static string BuildExceptionDetails(Exception exception)
    {
        string wrappedException = string.Join(
            Environment.NewLine,
            NormalizeNewLines(exception.ToString())
                .Split('\n')
                .SelectMany(line => WrapLine(line, MaxPhysicalLineLength)));

        return
            "----- EXCEPTION DETAILS -----" + Environment.NewLine +
            wrappedException + Environment.NewLine +
            "----- END EXCEPTION DETAILS -----";
    }

    private static IEnumerable<string> WrapLine(string line, int firstWidth)
    {
        if (line.Length == 0)
        {
            yield return string.Empty;
            yield break;
        }

        string remaining = line;
        int width = firstWidth;
        int leadingSpaces = line.TakeWhile(char.IsWhiteSpace).Count();
        string continuationIndent = new string(' ', Math.Min(leadingSpaces + 4, 12));

        while (remaining.Length > width)
        {
            int split = remaining.LastIndexOf(' ', width - 1, width);
            int currentLeadingSpaces = remaining.TakeWhile(char.IsWhiteSpace).Count();

            // A whitespace break is useful only if it consumes actual content.
            // If the only whitespace is indentation, hard-break at width.
            if (split <= currentLeadingSpaces)
                split = width;

            yield return remaining[..split].TrimEnd();
            string rest = remaining[split..].TrimStart();
            if (rest.Length == 0)
                yield break;

            remaining = continuationIndent + rest;
            width = MaxPhysicalLineLength;
        }

        yield return remaining;
    }

    private static string NormalizeNewLines(string value) =>
        value.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');

    private static string Format(string template, object?[] values)
    {
        if (values.Length == 0)
            return template;

        var builder = new StringBuilder();
        int valueIndex = 0;
        for (int i = 0; i < template.Length; i++)
        {
            if (template[i] == '{')
            {
                int close = template.IndexOf('}', i + 1);
                if (close >= 0 && valueIndex < values.Length)
                {
                    builder.Append(values[valueIndex++]?.ToString() ?? "null");
                    i = close;
                    continue;
                }
            }
            builder.Append(template[i]);
        }

        return builder.ToString();
    }
}
