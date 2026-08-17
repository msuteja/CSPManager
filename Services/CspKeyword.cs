namespace CspWebConfigService.Services;

// CSP calls these keyword sources/source expressions rather than attributes.
// JSON accepts values with or without surrounding single quotes and stores one
// canonical quoted form.
internal static class CspKeyword
{
    private static readonly HashSet<string> KnownKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "self",
        "none",
        "unsafe-inline",
        "unsafe-eval",
        "wasm-unsafe-eval",
        "strict-dynamic",
        "unsafe-hashes",
        "report-sample",
        "unsafe-allow-redirects",
        "inline-speculation-rules",
        "trusted-types-eval"
    };

    public static string Normalize(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidDataException("A CSP keyword cannot be empty.");

        string inner = value.Trim();
        bool startsQuoted = inner.StartsWith('\'');
        bool endsQuoted = inner.EndsWith('\'');
        if (startsQuoted != endsQuoted)
        {
            throw new InvalidDataException(
                $"Invalid CSP keyword '{value}'. Quotes must either surround the complete value or be omitted.");
        }
        if (startsQuoted)
            inner = inner[1..^1];

        if (KnownKeywords.Contains(inner))
            return $"'{inner.ToLowerInvariant()}'";

        int separator = inner.IndexOf('-');
        string prefix = separator > 0 ? inner[..separator].ToLowerInvariant() : string.Empty;
        string payload = separator > 0 ? inner[(separator + 1)..] : string.Empty;
        bool isNonceOrHash =
            prefix is "nonce" or "sha256" or "sha384" or "sha512";
        if (isNonceOrHash &&
            payload.Length > 0 &&
            !payload.Any(character =>
                char.IsWhiteSpace(character) ||
                character is '\'' or ';'))
        {
            return $"'{prefix}-{payload}'";
        }

        throw new InvalidDataException(
            $"Unsupported CSP keyword/source expression '{value}'. Examples: self, unsafe-inline, " +
            "unsafe-eval, strict-dynamic, nonce-<value>, or sha256-<value>.");
    }

    public static bool IsNone(string value) =>
        value.Equals("'none'", StringComparison.OrdinalIgnoreCase);

    public static int GetSortRank(string value)
    {
        if (value.Equals("'self'", StringComparison.OrdinalIgnoreCase))
            return 0;

        // Preserve and group all quoted source expressions, including legacy
        // values that pre-date this service's request validation.
        if (value.Length >= 2 && value.StartsWith('\'') && value.EndsWith('\''))
            return 1;

        return 2;
    }
}
