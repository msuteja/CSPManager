namespace CspWebConfigService.Models;

public sealed class CspRequest
{
    public string? Author { get; set; }
    // Optional legacy cross-check. The containing target request folder is authoritative.
    public string Target { get; set; } = string.Empty;
    public CspActionSet Actions { get; set; } = new();
}

public sealed class CspActionSet
{
    public CspActionGroup? Add { get; set; }
    public CspActionGroup? Edit { get; set; }
    public CspActionGroup? Delete { get; set; }
}

public sealed class CspActionGroup
{
    public List<CspDirectiveChange> Directives { get; set; } = new();
}

public sealed class CspDirectiveChange
{
    public string Directive { get; set; } = string.Empty;

    // Host sources. Used by add and by delete when removing selected sources.
    public List<string> Urls { get; set; } = new();

    // IT-admin only: CSP keyword/source expressions such as self,
    // unsafe-inline, and nonces.
    public List<string> Keywords { get; set; } = new();

    // URL replacements used by edit.
    public List<CspUrlReplacement> UrlReplacements { get; set; } = new();

    // IT-admin only: keyword replacements used by edit.
    public List<CspKeywordReplacement> KeywordReplacements { get; set; } = new();

    // Privileged operations accepted only from the target's admin-incoming folder.
    public bool CreateDirective { get; set; }
    public bool DeleteDirective { get; set; }
}

// Internal normalized operation produced from the grouped request.
public sealed class CspOperation
{
    public int Index { get; set; }

    // add, edit, or delete
    public string Action { get; set; } = string.Empty;
    public string Directive { get; set; } = string.Empty;

    // Host sources used by add/delete/create.
    public List<string> Urls { get; set; } = new();

    // Keywords used by add/delete/create.
    public List<string> Keywords { get; set; } = new();

    // Used by URL edit operations.
    public List<CspUrlReplacement> UrlReplacements { get; set; } = new();

    // Used by keyword edit operations.
    public List<CspKeywordReplacement> KeywordReplacements { get; set; } = new();

    // url, keyword, or directive; used for detailed outcomes.
    public string SourceKind { get; set; } = string.Empty;

    public bool CreateDirective { get; set; }
    public bool DeleteDirective { get; set; }
}

public sealed class CspUrlReplacement
{
    public string OldUrl { get; set; } = string.Empty;
    public string NewUrl { get; set; } = string.Empty;
}

public sealed class CspKeywordReplacement
{
    public string OldKeyword { get; set; } = string.Empty;
    public string NewKeyword { get; set; } = string.Empty;
}

public sealed class CspOperationResult
{
    public int Index { get; set; }
    public string Action { get; set; } = string.Empty;
    public string Directive { get; set; } = string.Empty;
    public bool Successful { get; set; } = true;
    public string Status => Successful ? "Success" : "Failure";
    public string? FailureCause { get; set; }
    public int ChangedUrlCount { get; set; }
    public bool DirectiveCreated { get; set; }
    public bool DirectiveDeleted { get; set; }
    // Sources that exist after this successful operation. The dashboard uses
    // these values to record the latest real update date for each source.
    public List<string> InventorySources { get; set; } = new();
    public string Message { get; set; } = string.Empty;
}

public sealed record CspChangeResult(
    bool Changed,
    string Message,
    string? BackupPath,
    int ChangedUrlCount,
    IReadOnlyList<CspOperationResult> Operations);

public sealed class RequestResult
{
    public DateTime ProcessedAt { get; init; } = DateTime.Now;
    public string SourceFileName { get; init; } = string.Empty;
    public string? RequestId { get; set; }
    public bool IsAdminRequest { get; set; }
    public string RequestChannel => IsAdminRequest ? "IT Admin" : "User";
    public string? Author { get; set; }
    public string? Site { get; set; }
    public string? Target { get; set; }
    public string? WebConfigPath { get; set; }
    public bool Successful { get; set; }
    public bool PartiallySuccessful { get; set; }
    public bool Changed { get; set; }
    public string Status => PartiallySuccessful
        ? "Partial Success"
        : Successful ? "Success" : "Failure";
    public string Message { get; set; } = string.Empty;
    public string? FailureCause { get; set; }
    public string? BackupPath { get; set; }
    public int ChangedUrlCount { get; set; }
    public List<string> Actions { get; set; } = new();
    public List<string> Directives { get; set; } = new();
    public List<CspOperationResult> Operations { get; set; } = new();
}
