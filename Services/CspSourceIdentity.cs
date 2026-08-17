namespace CspWebConfigService.Services;

// Compares CSP host sources by meaning while preserving the user's original
// text in web.config. A missing scheme is treated as HTTPS, but wildcard hosts,
// non-default ports, paths, and explicitly different schemes remain distinct.
internal static class CspSourceIdentity
{
    private const string WildcardPlaceholder = "csp-wildcard-placeholder.";

    public static bool AreEquivalent(string left, string right)
    {
        if (string.Equals(left, right, StringComparison.Ordinal))
            return true;

        return TryGetComparisonKey(left, out string? leftKey) &&
               TryGetComparisonKey(right, out string? rightKey) &&
               string.Equals(leftKey, rightKey, StringComparison.Ordinal);
    }

    private static bool TryGetComparisonKey(string source, out string? key)
    {
        key = null;
        if (string.IsNullOrWhiteSpace(source))
            return false;

        string candidate = source.Trim();
        bool protocolRelative = candidate.StartsWith("//", StringComparison.Ordinal);
        bool hasExplicitScheme = HasExplicitScheme(candidate);

        if (protocolRelative)
            candidate = "https:" + candidate;
        else if (!hasExplicitScheme)
            candidate = "https://" + candidate;

        int authorityStart = candidate.IndexOf("://", StringComparison.Ordinal);
        if (authorityStart < 0)
            return false;
        authorityStart += 3;

        bool wildcard = candidate.AsSpan(authorityStart)
            .StartsWith("*.".AsSpan(), StringComparison.Ordinal);
        if (wildcard)
        {
            candidate = candidate[..authorityStart] +
                        WildcardPlaceholder +
                        candidate[(authorityStart + 2)..];
        }

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri) ||
            string.IsNullOrWhiteSpace(uri.Host) ||
            !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        string host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        if (wildcard)
        {
            if (!host.StartsWith(WildcardPlaceholder, StringComparison.Ordinal))
                return false;
            host = "*." + host[WildcardPlaceholder.Length..];
        }

        string path = uri.AbsolutePath == "/"
            ? string.Empty
            : uri.GetComponents(UriComponents.Path, UriFormat.UriEscaped);
        string query = uri.GetComponents(UriComponents.Query, UriFormat.UriEscaped);
        string fragment = uri.GetComponents(UriComponents.Fragment, UriFormat.UriEscaped);

        key = string.Join(
            "|",
            uri.Scheme.ToLowerInvariant(),
            host,
            uri.Port,
            path,
            query,
            fragment);
        return true;
    }

    private static bool HasExplicitScheme(string value)
    {
        int delimiter = value.IndexOf("://", StringComparison.Ordinal);
        if (delimiter <= 0 || !char.IsLetter(value[0]))
            return false;

        return value[..delimiter].All(character =>
            char.IsLetterOrDigit(character) ||
            character is '+' or '-' or '.');
    }
}
