using CspWebConfigService.Models;

namespace CspWebConfigService.Services;

internal static class RequestValidator
{
    public static List<CspOperation> ValidateAndExpand(
        CspRequest request,
        ServiceOptions options,
        bool isAdminRequest)
    {
        if (request is null)
            throw new InvalidDataException("The JSON request is empty.");

        request.Target = Require(request.Target, "target is required.");
        request.Author = string.IsNullOrWhiteSpace(request.Author) ? null : request.Author.Trim();
        request.Actions ??= new CspActionSet();

        var operations = new List<CspOperation>();
        ExpandGroup("add", request.Actions.Add, operations, options, isAdminRequest);
        ExpandGroup("edit", request.Actions.Edit, operations, options, isAdminRequest);
        ExpandGroup("delete", request.Actions.Delete, operations, options, isAdminRequest);

        if (operations.Count == 0)
            throw new InvalidDataException("actions must contain at least one add, edit, or delete directive.");

        return operations;
    }

    private static void ExpandGroup(
        string action,
        CspActionGroup? group,
        List<CspOperation> operations,
        ServiceOptions options,
        bool isAdminRequest)
    {
        if (group is null)
            return;

        group.Directives ??= new List<CspDirectiveChange>();
        if (group.Directives.Count == 0)
            throw new InvalidDataException($"actions.{action}.directives must contain at least one directive.");

        for (int index = 0; index < group.Directives.Count; index++)
        {
            CspDirectiveChange change = group.Directives[index]
                ?? throw new InvalidDataException($"actions.{action}.directives[{index}] cannot be null.");
            string prefix = $"actions.{action}.directives[{index}]";
            change.Directive = Require(change.Directive, $"{prefix}.directive is required.").ToLowerInvariant();
            change.Urls ??= new List<string>();
            change.Keywords ??= new List<string>();
            change.UrlReplacements ??= new List<CspUrlReplacement>();
            change.KeywordReplacements ??= new List<CspKeywordReplacement>();

            CspPolicy.ValidateRequestedDirective(change.Directive, options.AllowUnknownDirectives);

            var operation = new CspOperation
            {
                Action = action,
                Directive = change.Directive,
                Urls = change.Urls,
                Keywords = change.Keywords,
                UrlReplacements = change.UrlReplacements,
                KeywordReplacements = change.KeywordReplacements,
                CreateDirective = change.CreateDirective,
                DeleteDirective = change.DeleteDirective
            };

            switch (action)
            {
                case "add":
                    ValidateAdd(operation, prefix, isAdminRequest);
                    break;

                case "edit":
                    ValidateEdit(operation, prefix, isAdminRequest);
                    break;

                case "delete":
                    ValidateDelete(operation, prefix, isAdminRequest);
                    break;
            }

            ExpandIntoItemOperations(operation, operations);
        }
    }

    private static void ExpandIntoItemOperations(
        CspOperation operation,
        List<CspOperation> operations)
    {
        if (operation.CreateDirective || operation.DeleteDirective)
        {
            operation.Index = operations.Count + 1;
            operation.SourceKind = "directive";
            operations.Add(operation);
            return;
        }

        if (operation.Action == "edit")
        {
            foreach (CspUrlReplacement replacement in operation.UrlReplacements)
            {
                operations.Add(new CspOperation
                {
                    Index = operations.Count + 1,
                    Action = operation.Action,
                    Directive = operation.Directive,
                    SourceKind = "url",
                    UrlReplacements = new List<CspUrlReplacement> { replacement }
                });
            }

            foreach (CspKeywordReplacement replacement in operation.KeywordReplacements)
            {
                operations.Add(new CspOperation
                {
                    Index = operations.Count + 1,
                    Action = operation.Action,
                    Directive = operation.Directive,
                    SourceKind = "keyword",
                    KeywordReplacements = new List<CspKeywordReplacement> { replacement }
                });
            }
            return;
        }

        foreach (string keyword in operation.Keywords)
        {
            operations.Add(new CspOperation
            {
                Index = operations.Count + 1,
                Action = operation.Action,
                Directive = operation.Directive,
                SourceKind = "keyword",
                Keywords = new List<string> { keyword }
            });
        }

        foreach (string url in operation.Urls)
        {
            operations.Add(new CspOperation
            {
                Index = operations.Count + 1,
                Action = operation.Action,
                Directive = operation.Directive,
                SourceKind = "url",
                Urls = new List<string> { url }
            });
        }
    }

    private static void ValidateAdd(
        CspOperation operation,
        string prefix,
        bool isAdminRequest)
    {
        if (operation.UrlReplacements.Count > 0 ||
            operation.KeywordReplacements.Count > 0 ||
            operation.DeleteDirective)
        {
            throw new InvalidDataException(
                $"{prefix} add operations use urls and/or keywords only.");
        }

        if (operation.CreateDirective && !isAdminRequest)
        {
            throw new UnauthorizedAccessException(
                $"{prefix}.createDirective is restricted to IT administrators. " +
                "Submit the request through the protected admin incoming directory.");
        }

        EnsureKeywordAccess(
            operation.Keywords.Count > 0,
            $"{prefix}.keywords",
            isAdminRequest);

        if (!operation.CreateDirective &&
            operation.Urls.Count == 0 &&
            operation.Keywords.Count == 0)
        {
            throw new InvalidDataException(
                $"{prefix} must contain at least one value in urls or keywords.");
        }

        operation.Urls = ValidateUrls(operation.Urls, $"{prefix}.urls");
        operation.Keywords = ValidateKeywords(operation.Keywords, $"{prefix}.keywords");
        ValidateNoneCombination(operation.Keywords, operation.Urls, prefix);
    }

    private static void ValidateEdit(
        CspOperation operation,
        string prefix,
        bool isAdminRequest)
    {
        if (operation.Urls.Count > 0 ||
            operation.Keywords.Count > 0 ||
            operation.CreateDirective ||
            operation.DeleteDirective)
        {
            throw new InvalidDataException(
                $"{prefix} edit operations use urlReplacements and/or keywordReplacements only.");
        }

        EnsureKeywordAccess(
            operation.KeywordReplacements.Count > 0,
            $"{prefix}.keywordReplacements",
            isAdminRequest);

        if (operation.UrlReplacements.Count == 0 &&
            operation.KeywordReplacements.Count == 0)
        {
            throw new InvalidDataException(
                $"{prefix} must contain at least one URL or keyword replacement.");
        }

        for (int index = 0; index < operation.UrlReplacements.Count; index++)
        {
            CspUrlReplacement replacement = operation.UrlReplacements[index]
                ?? throw new InvalidDataException(
                    $"{prefix}.urlReplacements[{index}] cannot be null.");

            replacement.OldUrl = ValidateRequestUrl(Require(
                replacement.OldUrl,
                $"{prefix}.urlReplacements[{index}].oldUrl is required."),
                $"{prefix}.urlReplacements[{index}].oldUrl");
            replacement.NewUrl = ValidateRequestUrl(Require(
                replacement.NewUrl,
                $"{prefix}.urlReplacements[{index}].newUrl is required."),
                $"{prefix}.urlReplacements[{index}].newUrl");
        }

        for (int index = 0; index < operation.KeywordReplacements.Count; index++)
        {
            CspKeywordReplacement replacement = operation.KeywordReplacements[index]
                ?? throw new InvalidDataException(
                    $"{prefix}.keywordReplacements[{index}] cannot be null.");

            replacement.OldKeyword = ValidateKeyword(
                replacement.OldKeyword,
                $"{prefix}.keywordReplacements[{index}].oldKeyword");
            replacement.NewKeyword = ValidateKeyword(
                replacement.NewKeyword,
                $"{prefix}.keywordReplacements[{index}].newKeyword");
        }
    }

    private static void ValidateDelete(
        CspOperation operation,
        string prefix,
        bool isAdminRequest)
    {
        if (operation.UrlReplacements.Count > 0 ||
            operation.KeywordReplacements.Count > 0 ||
            operation.CreateDirective)
        {
            throw new InvalidDataException(
                $"{prefix} delete operations use urls, keywords, or deleteDirective only.");
        }

        if (operation.DeleteDirective)
        {
            if (!isAdminRequest)
            {
                throw new UnauthorizedAccessException(
                    $"{prefix}.deleteDirective is restricted to IT administrators. " +
                    "Submit the request through the protected admin incoming directory.");
            }
            if (operation.Urls.Count > 0 || operation.Keywords.Count > 0)
            {
                throw new InvalidDataException(
                    $"{prefix} cannot contain urls or keywords when deleteDirective is true.");
            }
            return;
        }

        EnsureKeywordAccess(
            operation.Keywords.Count > 0,
            $"{prefix}.keywords",
            isAdminRequest);

        if (operation.Urls.Count == 0 && operation.Keywords.Count == 0)
        {
            throw new InvalidDataException(
                $"{prefix} must contain at least one value in urls or keywords.");
        }

        operation.Urls = ValidateUrls(operation.Urls, $"{prefix}.urls");
        operation.Keywords = ValidateKeywords(operation.Keywords, $"{prefix}.keywords");
    }

    private static void EnsureKeywordAccess(
        bool containsKeywordChange,
        string propertyName,
        bool isAdminRequest)
    {
        if (containsKeywordChange && !isAdminRequest)
        {
            throw new UnauthorizedAccessException(
                $"{propertyName} is restricted to IT administrators. " +
                "Normal users may change URL sources only. Submit keyword changes " +
                "through the protected admin incoming directory.");
        }
    }

    public static void ValidateIntroducedSources(CspOperation operation)
    {
        IEnumerable<string> introducedSources = operation.Action switch
        {
            "add" => operation.Urls,
            "edit" => operation.UrlReplacements.Select(item => item.NewUrl),
            _ => Enumerable.Empty<string>()
        };

        foreach (string source in introducedSources)
        {
            ValidateIntroducedSourceShape(
                source,
                $"operation #{operation.Index} URL/source");
        }
    }

    private static List<string> ValidateUrls(
        IEnumerable<string> urls,
        string propertyName)
    {
        var output = new List<string>();
        foreach (string url in urls)
        {
            string normalized = ValidateRequestUrl(
                Require(url, $"{propertyName} cannot contain an empty value."),
                propertyName);
            output.Add(normalized);
        }

        return output;
    }

    private static List<string> ValidateKeywords(
        IEnumerable<string> keywords,
        string propertyName)
    {
        var output = new List<string>();
        int index = 0;
        foreach (string keyword in keywords)
        {
            output.Add(ValidateKeyword(keyword, $"{propertyName}[{index}]"));
            index++;
        }
        return output;
    }

    private static string ValidateRequestUrl(string value, string propertyName)
    {
        string normalized = CspPolicy.ValidateUrl(value);
        if (!normalized.Contains('.'))
        {
            throw new InvalidDataException(
                $"{propertyName} value '{normalized}' must contain a dot (.). " +
                "Use the keywords field for values such as self or unsafe-inline.");
        }

        return normalized;
    }

    private static void ValidateIntroducedSourceShape(
        string source,
        string propertyName)
    {
        string candidate = source.Trim();
        if (candidate.StartsWith("//", StringComparison.Ordinal))
            candidate = "https:" + candidate;
        else if (candidate.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
            candidate = "https://" + candidate[6..];
        else if (candidate.StartsWith("ws://", StringComparison.OrdinalIgnoreCase))
            candidate = "http://" + candidate[5..];
        else if (!candidate.Contains("://", StringComparison.Ordinal))
            candidate = "https://" + candidate;

        // Uri cannot parse a wildcard host directly, so use a harmless
        // placeholder only for syntax validation. Nothing is contacted.
        candidate = candidate.Replace(
            "://*.",
            "://wildcard.",
            StringComparison.OrdinalIgnoreCase);

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.Host) ||
            !string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new InvalidDataException(
                $"{propertyName} value '{source}' is not a valid CSP HTTP, HTTPS, WS, or WSS host source.");
        }

        if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new InvalidDataException(
                $"{propertyName} value '{source}' cannot contain a query string or fragment.");
        }
    }

    private static string ValidateKeyword(string? value, string propertyName)
    {
        try
        {
            return CspKeyword.Normalize(Require(value, $"{propertyName} is required."));
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException($"{propertyName}: {ex.Message}", ex);
        }
    }

    private static void ValidateNoneCombination(
        IReadOnlyCollection<string> keywords,
        IReadOnlyCollection<string> urls,
        string prefix)
    {
        if (keywords.Any(CspKeyword.IsNone) &&
            (keywords.Count > 1 || urls.Count > 0))
        {
            throw new InvalidDataException(
                $"{prefix}: keyword 'none' must be the only source in a directive.");
        }
    }

    private static string Require(string? value, string message)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidDataException(message);
        return value.Trim();
    }
}
