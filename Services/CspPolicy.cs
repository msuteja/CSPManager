using CspWebConfigService.Models;

namespace CspWebConfigService.Services;

// A small parser for the semicolon-separated CSP header value. It deliberately
// edits directives and source tokens rather than treating the header as a string.
internal sealed class CspPolicy
{
    private readonly List<CspDirective> _directives;

    private CspPolicy(IEnumerable<CspDirective> directives) => _directives = directives.ToList();

    public IReadOnlyList<CspDirective> Directives => _directives;

    private static readonly HashSet<string> StandardDirectives = new(StringComparer.OrdinalIgnoreCase)
    {
        "base-uri", "child-src", "connect-src", "default-src", "fenced-frame-src",
        "font-src", "form-action", "frame-ancestors", "frame-src", "img-src",
        "manifest-src", "media-src", "navigate-to", "object-src", "prefetch-src",
        "report-to", "report-uri", "require-trusted-types-for", "sandbox", "script-src",
        "script-src-attr", "script-src-elem", "style-src", "style-src-attr",
        "style-src-elem", "trusted-types", "upgrade-insecure-requests", "worker-src"
    };

    public static CspPolicy Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return new CspPolicy(Array.Empty<CspDirective>());

        if (value.Contains('\r') || value.Contains('\n'))
            throw new InvalidDataException("A CSP policy cannot contain a line break.");

        var directives = new List<CspDirective>();
        foreach (var segment in value.Split(';'))
        {
            var tokens = segment.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0)
                continue;

            ValidateDirectiveSyntax(tokens[0]);
            var directive = directives.FirstOrDefault(item =>
                item.Name.Equals(tokens[0], StringComparison.OrdinalIgnoreCase));

            if (directive is null)
            {
                directive = new CspDirective(tokens[0].ToLowerInvariant());
                directives.Add(directive);
            }

            foreach (var source in tokens.Skip(1))
                directive.AddSource(source);
        }

        return new CspPolicy(directives);
    }

    public static void ValidateRequestedDirective(string directive, bool allowUnknownDirectives)
    {
        ValidateDirectiveSyntax(directive);
        if (!allowUnknownDirectives && !StandardDirectives.Contains(directive))
        {
            throw new InvalidDataException(
                $"'{directive}' is not a recognised CSP directive. Check for a typo, or set AllowUnknownDirectives to true in appsettings.json if it is intentional.");
        }
    }

    public int AddUrls(string directiveName, IEnumerable<string> urls)
    {
        var directive = RequireDirective(directiveName);
        return directive.AddSources(urls);
    }

    public int CreateDirective(string directiveName, IEnumerable<string> sources)
    {
        if (ContainsDirective(directiveName))
        {
            throw new InvalidDataException(
                $"Directive '{directiveName}' already exists in the current CSP.");
        }

        var directive = new CspDirective(directiveName);
        directive.AddSources(sources);
        _directives.Add(directive);
        return directive.SourceCount;
    }

    public int UpdateUrls(
        string directiveName,
        IReadOnlyList<CspUrlReplacement> urlReplacements)
    {
        var directive = RequireDirective(directiveName);
        return directive.UpdateSources(urlReplacements);
    }

    public int DeleteUrls(string directiveName, IEnumerable<string> urls)
    {
        var directive = RequireDirective(directiveName);
        return directive.DeleteSources(urls);
    }

    public int DeleteDirective(string directiveName)
    {
        var directive = RequireDirective(directiveName);
        _directives.Remove(directive);
        return directive.SourceCount;
    }

    public string Serialize() => string.Join("; ", _directives.Select(item => item.Serialize()));

    public bool ContainsDirective(string name) => FindDirective(name) is not null;

    private CspDirective? FindDirective(string name) => _directives.FirstOrDefault(item =>
        item.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private CspDirective RequireDirective(string name) => FindDirective(name)
        ?? throw new KeyNotFoundException($"Directive '{name}' was not found in the current CSP.");

    private static void ValidateDirectiveSyntax(string value)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            value.Any(ch => !(char.IsLetterOrDigit(ch) || ch == '-')) ||
            !char.IsLetter(value[0]))
        {
            throw new InvalidDataException(
                $"Invalid CSP directive '{value}'. Use names such as script-src or img-src.");
        }
    }

    internal static string ValidateUrl(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidDataException("url cannot be empty.");
        if (value.Contains('\r') || value.Contains('\n') || value.Contains(';'))
            throw new InvalidDataException($"Invalid CSP URL/source '{value}'.");

        var tokens = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length != 1)
        {
            throw new InvalidDataException(
                $"'{value}' contains multiple CSP values. A request can change only one URL/source at a time.");
        }

        return tokens[0];
    }
}

internal sealed class CspDirective
{
    private readonly List<string> _sources = new();

    public CspDirective(string name) => Name = name;

    public string Name { get; }
    public IReadOnlyList<string> Sources => _sources;
    public int SourceCount => _sources.Count;

    public int AddSources(IEnumerable<string> sources)
    {
        List<string> requested = sources
            .Select(CspPolicy.ValidateUrl)
            .ToList();
        var simulatedSources = _sources.ToList();
        foreach (string requestedSource in requested)
        {
            string? equivalent = simulatedSources.FirstOrDefault(existingSource =>
                CspSourceIdentity.AreEquivalent(existingSource, requestedSource));
            if (equivalent is not null)
            {
                string relationship = string.Equals(
                    equivalent,
                    requestedSource,
                    StringComparison.Ordinal)
                    ? $"URL/source '{requestedSource}' already exists"
                    : $"URL/source '{requestedSource}' is equivalent to existing URL/source '{equivalent}'";
                throw new InvalidDataException(
                    $"{relationship} in directive '{Name}'.");
            }

            simulatedSources.Add(requestedSource);
        }

        ValidateNoneCombination(simulatedSources);
        ReplaceWithOrdered(simulatedSources);

        return requested.Count;
    }

    public int UpdateSources(IReadOnlyList<CspUrlReplacement> urlReplacements)
    {
        var updatedSources = _sources.ToList();
        int changed = 0;
        foreach (CspUrlReplacement replacement in urlReplacements)
        {
            if (string.Equals(replacement.OldUrl, replacement.NewUrl, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Cannot edit URL/source '{replacement.OldUrl}' in directive '{Name}' " +
                    "because oldUrl and newUrl are exactly the same.");
            }
            if (CspSourceIdentity.AreEquivalent(replacement.OldUrl, replacement.NewUrl))
            {
                throw new InvalidDataException(
                    $"Cannot edit URL/source in directive '{Name}' because oldUrl " +
                    $"'{replacement.OldUrl}' and newUrl '{replacement.NewUrl}' are equivalent. " +
                    "An edit must make a meaningful change.");
            }

            List<int> oldMatches = FindEquivalentIndexes(updatedSources, replacement.OldUrl);
            if (oldMatches.Count == 0)
            {
                throw new KeyNotFoundException(
                    $"URL/source '{replacement.OldUrl}' was not found in directive '{Name}'.");
            }
            if (oldMatches.Count > 1)
            {
                throw new InvalidDataException(
                    $"oldUrl '{replacement.OldUrl}' matches multiple equivalent URL/source " +
                    $"values in directive '{Name}'. Delete the duplicate policy entries before editing.");
            }

            int oldIndex = oldMatches[0];
            string? conflict = updatedSources
                .Where((_, index) => index != oldIndex)
                .FirstOrDefault(existingSource =>
                    CspSourceIdentity.AreEquivalent(existingSource, replacement.NewUrl));
            if (conflict is not null)
            {
                throw new InvalidDataException(
                    $"The update would create duplicate URLs/sources in directive '{Name}'. " +
                    $"newUrl '{replacement.NewUrl}' is equivalent to existing URL/source '{conflict}'.");
            }

            updatedSources[oldIndex] = replacement.NewUrl;
            ValidateNoneCombination(updatedSources);
            changed++;
        }

        if (changed > 0)
        {
            ReplaceWithOrdered(updatedSources);
        }

        return changed;
    }

    public int DeleteSources(IEnumerable<string> sources)
    {
        var updatedSources = _sources.ToList();
        int deleted = 0;
        foreach (string requestedSource in sources)
        {
            List<int> matches = FindEquivalentIndexes(updatedSources, requestedSource);
            if (matches.Count == 0)
            {
                throw new KeyNotFoundException(
                    $"URL/source '{requestedSource}' was not found in directive '{Name}'.");
            }

            var matchingIndexes = matches.ToHashSet();
            updatedSources = updatedSources
                .Where((_, index) => !matchingIndexes.Contains(index))
                .ToList();
            deleted += matches.Count;
        }

        ReplaceWithOrdered(updatedSources);
        return deleted;
    }

    // Used while parsing the existing policy without rewriting its source text.
    internal bool AddSource(string source)
    {
        source = CspPolicy.ValidateUrl(source);
        if (_sources.Contains(source, StringComparer.Ordinal))
            return false;

        _sources.Add(source);
        return true;
    }

    public string Serialize() => _sources.Count == 0
        ? Name
        : $"{Name} {string.Join(' ', OrderSources(_sources))}";

    private static List<int> FindEquivalentIndexes(
        IReadOnlyList<string> sources,
        string requestedSource)
    {
        var matches = new List<int>();
        for (int index = 0; index < sources.Count; index++)
        {
            if (CspSourceIdentity.AreEquivalent(sources[index], requestedSource))
                matches.Add(index);
        }

        return matches;
    }

    private void ReplaceWithOrdered(IEnumerable<string> sources)
    {
        _sources.Clear();
        _sources.AddRange(OrderSources(sources));
    }

    private static IEnumerable<string> OrderSources(IEnumerable<string> sources) =>
        sources
            .Select((source, index) => new
            {
                Source = source,
                Index = index,
                Rank = CspKeyword.GetSortRank(source)
            })
            .OrderBy(item => item.Rank)
            .ThenBy(item => item.Index)
            .Select(item => item.Source);

    private void ValidateNoneCombination(IReadOnlyCollection<string> sources)
    {
        if (sources.Any(CspKeyword.IsNone) && sources.Count > 1)
        {
            throw new InvalidDataException(
                $"Keyword 'none' must be the only source in directive '{Name}'.");
        }
    }
}
