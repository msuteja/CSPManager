using System.Collections.Concurrent;
using System.Text;
using System.Xml;
using CspWebConfigService.Models;

namespace CspWebConfigService.Services;

public sealed class CspWebConfigEditor
{
    private static readonly ConcurrentDictionary<string, object> FileLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly WebConfigHealthValidator _webConfigHealthValidator;
    private readonly TargetSiteHealthChecker _siteHealthChecker;

    public CspWebConfigEditor(
        AppLogger logger,
        WebConfigHealthValidator? webConfigHealthValidator = null,
        TargetSiteHealthChecker? siteHealthChecker = null)
    {
        _webConfigHealthValidator = webConfigHealthValidator ?? new WebConfigHealthValidator();
        _siteHealthChecker = siteHealthChecker ?? new TargetSiteHealthChecker(logger);
    }

    public CspChangeResult Apply(
        string site,
        string target,
        TargetOptions targetOptions,
        IReadOnlyList<CspOperation> operations,
        string webConfigPath,
        ServiceOptions options,
        IReadOnlyList<CspOperationResult>? preliminaryResults,
        RequestWorkflowLog workflow,
        CancellationToken cancellationToken)
    {
        object fileLock = FileLocks.GetOrAdd(webConfigPath, _ => new object());
        lock (fileLock)
        {
            return ApplyLocked(
                site,
                target,
                targetOptions,
                operations,
                webConfigPath,
                options,
                preliminaryResults ?? Array.Empty<CspOperationResult>(),
                workflow,
                cancellationToken);
        }
    }

    public HashSet<string> ReadExistingDirectives(
        string webConfigPath,
        string headerName)
    {
        var document = new XmlDocument { PreserveWhitespace = true };
        document.Load(webConfigPath);
        XmlElement? configuration = document.DocumentElement;
        if (configuration is null ||
            !configuration.LocalName.Equals("configuration", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"'{webConfigPath}' is not a valid web.config because its root element is not <configuration>.");
        }
        XmlElement? header = FindHeaderNodes(configuration, headerName)
            .FirstOrDefault(node => node.LocalName.Equals("add", StringComparison.OrdinalIgnoreCase));
        CspPolicy policy = CspPolicy.Parse(header?.GetAttribute("value"));
        return policy.Directives
            .Select(directive => directive.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private CspChangeResult ApplyLocked(
        string site,
        string target,
        TargetOptions targetOptions,
        IReadOnlyList<CspOperation> operations,
        string webConfigPath,
        ServiceOptions options,
        IReadOnlyList<CspOperationResult> preliminaryResults,
        RequestWorkflowLog workflow,
        CancellationToken cancellationToken)
    {
        var document = new XmlDocument { PreserveWhitespace = true };
        document.Load(webConfigPath);
        workflow.Information(
            "WEB.CONFIG LOADED",
            $"Loaded '{webConfigPath}' and started an in-memory CSP update.");

        var configuration = document.DocumentElement;
        if (configuration is null ||
            !configuration.LocalName.Equals("configuration", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"'{webConfigPath}' is not a valid web.config because its root element is not <configuration>.");
        }

        var headerNodes = FindHeaderNodes(configuration, options.HeaderName);
        var header = headerNodes.FirstOrDefault(node =>
            node.LocalName.Equals("add", StringComparison.OrdinalIgnoreCase));

        var policy = CspPolicy.Parse(header?.GetAttribute("value"));
        string originalPolicy = policy.Serialize();
        var operationResults = preliminaryResults.ToList();
        foreach (CspOperation operation in operations)
        {
            try
            {
                CspOperationResult operationResult = ExecuteOperation(policy, operation);
                operationResults.Add(operationResult);
                workflow.Information(
                    "OPERATION APPLIED IN MEMORY",
                    $"Operation #{operation.Index}; Action={operation.Action}; " +
                    $"Directive={operation.Directive}; Details={operationResult.Message}");
            }
            catch (Exception ex)
            {
                operationResults.Add(new CspOperationResult
                {
                    Index = operation.Index,
                    Action = operation.Action,
                    Directive = operation.Directive,
                    Successful = false,
                    FailureCause = ex.Message,
                    Message = ex.Message
                });
                workflow.Warning(
                    "OPERATION REJECTED",
                    $"Operation #{operation.Index}; Action={operation.Action}; " +
                    $"Directive={operation.Directive}; Cause={ex.Message}");
            }
        }
        operationResults = operationResults
            .OrderBy(result => result.Index)
            .ToList();

        List<CspOperationResult> successfulResults = operationResults
            .Where(result => result.Successful)
            .ToList();
        int changedUrlCount = successfulResults.Sum(result => result.ChangedUrlCount);
        int createdDirectiveCount = successfulResults.Count(result => result.DirectiveCreated);
        int deletedDirectiveCount = successfulResults.Count(result => result.DirectiveDeleted);
        if (successfulResults.Count == 0)
        {
            workflow.Warning(
                "NO ELIGIBLE CHANGES",
                "Every requested operation failed validation; web.config was not written.");
            return new CspChangeResult(
                false,
                "No operations succeeded. " + BuildOperationSummary(operationResults),
                null,
                0,
                operationResults);
        }

        string finalPolicy = policy.Serialize();
        bool finalHasPolicy = policy.Directives.Count > 0;
        int addHeaderCount = headerNodes.Count(node =>
            node.LocalName.Equals("add", StringComparison.OrdinalIgnoreCase));
        bool hasRemoveHeader = headerNodes.Any(node =>
            node.LocalName.Equals("remove", StringComparison.OrdinalIgnoreCase));
        bool headerStructureCorrect = finalHasPolicy
            ? addHeaderCount == 1 && header is not null
            : addHeaderCount == 0 && hasRemoveHeader;

        // A matching <remove> is intentional in IIS when this web.config must
        // clear an inherited header before adding its local CSP. It is therefore
        // not considered a duplicate and must never be removed by this editor.
        // We only require one local <add> while a policy exists.
        bool effectivePolicyChanged = !string.Equals(originalPolicy, finalPolicy, StringComparison.Ordinal);
        if (!effectivePolicyChanged && headerStructureCorrect)
        {
            workflow.Information(
                "NO WRITE REQUIRED",
                "The final CSP is identical to the current CSP; no backup, write, or health check was needed.");
            return new CspChangeResult(
                false,
                "No web.config change was needed. " + BuildOperationSummary(operationResults),
                null,
                0,
                operationResults);
        }

        // A rollback snapshot is always created before writing. CreateBackups
        // only controls whether it is retained after a successful update.
        string rollbackBackupPath = CreateBackup(
            webConfigPath,
            targetOptions.BackupDirectory);
        workflow.Information(
            "ROLLBACK SNAPSHOT CREATED",
            $"Created '{rollbackBackupPath}' before changing web.config.");
        string? retainedBackupPath = options.CreateBackups ? rollbackBackupPath : null;
        bool updateSucceeded = false;
        if (!finalHasPolicy)
            RemoveHeader(configuration, options.HeaderName);
        else
            SetHeader(configuration, options.HeaderName, finalPolicy);

        try
        {
            SaveAtomically(document, webConfigPath);
            workflow.Information(
                "WEB.CONFIG WRITTEN",
                $"Atomically saved the updated CSP to '{webConfigPath}'.");
            _webConfigHealthValidator.Validate(
                webConfigPath,
                options.HeaderName,
                finalHasPolicy ? finalPolicy : null);
            workflow.Information(
                "FILE VALIDATION PASSED",
                "The saved XML and CSP header match the expected policy.");
            workflow.Information(
                "POST-CHANGE HEALTH CHECK STARTED",
                $"Sending GET {targetOptions.HealthCheckUrl}. No pre-change health request is sent.");
            SiteHealthResult afterHealth = _siteHealthChecker.CheckAsync(
                    site,
                    target,
                    targetOptions,
                    options.SiteHealthCheckTimeoutSeconds,
                    CancellationToken.None)
                .GetAwaiter()
                .GetResult();
            if (!afterHealth.Healthy)
            {
                workflow.Warning(
                    "POST-CHANGE HEALTH CHECK FAILED",
                    afterHealth.Message);
                throw new InvalidOperationException(
                    "The target site became unhealthy after the CSP update. " +
                    afterHealth.Message);
            }
            workflow.Information(
                "POST-CHANGE HEALTH CHECK PASSED",
                afterHealth.Message);
            updateSucceeded = true;
        }
        catch (Exception updateException)
        {
            workflow.Error(
                updateException,
                "CHANGE VALIDATION FAILED",
                $"The updated web.config did not pass validation. Cause={updateException.Message}");
            SiteHealthResult? restoredHealth = null;
            try
            {
                RestoreBackupAtomically(rollbackBackupPath, webConfigPath);
                workflow.Information(
                    "BACKUP RESTORED",
                    $"Restored '{rollbackBackupPath}' to '{webConfigPath}'.");
                _webConfigHealthValidator.ValidateReadable(webConfigPath);
                workflow.Information(
                    "RESTORED FILE VALIDATED",
                    "The restored web.config is readable XML.");
                restoredHealth = _siteHealthChecker.CheckAsync(
                        site,
                        target,
                        targetOptions,
                        options.SiteHealthCheckTimeoutSeconds,
                        CancellationToken.None)
                    .GetAwaiter()
                    .GetResult();
                if (restoredHealth.Healthy)
                {
                    workflow.Information(
                        "ROLLBACK HEALTH CHECK PASSED",
                        restoredHealth.Message);
                }
                else
                {
                    workflow.Warning(
                        "ROLLBACK HEALTH CHECK FAILED",
                        restoredHealth.Message);
                }
            }
            catch (Exception rollbackException)
            {
                workflow.Error(
                    rollbackException,
                    "ROLLBACK FAILED",
                    $"Could not restore '{rollbackBackupPath}'. OriginalError={updateException.Message}");
                throw new InvalidOperationException(
                    $"The web.config update failed, and automatic rollback from " +
                    $"'{rollbackBackupPath}' also failed: {rollbackException.Message}",
                    new AggregateException(updateException, rollbackException));
            }

            string rollbackOutcome = restoredHealth!.Healthy
                ? "The most recent healthy web.config backup was restored and the target site is healthy again."
                : "The web.config backup was restored, but the target site health check still failed: " +
                  restoredHealth.Message;
            string failure =
                $"The updated web.config failed health validation and was automatically rolled back " +
                $"to '{rollbackBackupPath}'. Cause: {updateException.Message} {rollbackOutcome}";
            MarkSuccessfulOperationsAsFailed(operationResults, failure);
            workflow.Warning(
                "CHANGE REJECTED",
                failure);
            return new CspChangeResult(
                false,
                failure + " " + BuildOperationSummary(operationResults),
                rollbackBackupPath,
                0,
                operationResults);
        }
        finally
        {
            if (!options.CreateBackups &&
                updateSucceeded &&
                File.Exists(rollbackBackupPath))
            {
                try
                {
                    File.Delete(rollbackBackupPath);
                    workflow.Information(
                        "TEMPORARY SNAPSHOT REMOVED",
                        $"Deleted '{rollbackBackupPath}' because CreateBackups is false and the update succeeded.");
                }
                catch (Exception cleanupException)
                {
                    workflow.Warning(
                        "SNAPSHOT CLEANUP FAILED",
                        $"Could not delete '{rollbackBackupPath}'. Cause={cleanupException.Message}");
                }
            }
        }

        string message =
            $"Processed {operationResults.Count} operation(s): {changedUrlCount} URL/source value(s) changed" +
            (createdDirectiveCount > 0 ? $", {createdDirectiveCount} directive(s) created" : string.Empty) +
            (deletedDirectiveCount > 0 ? $", {deletedDirectiveCount} directive(s) deleted. " : ". ") +
            BuildOperationSummary(operationResults);

        workflow.Information(
            "CHANGE RETAINED",
            $"The updated web.config remains active. ChangedSources={changedUrlCount}; " +
            $"Backup={(retainedBackupPath ?? "not retained")}.");

        return new CspChangeResult(true, message, retainedBackupPath, changedUrlCount, operationResults);
    }

    private static void MarkSuccessfulOperationsAsFailed(
        IEnumerable<CspOperationResult> operationResults,
        string failure)
    {
        foreach (CspOperationResult result in operationResults.Where(item => item.Successful))
        {
            result.Successful = false;
            result.FailureCause = failure;
            result.Message += " Not applied: " + failure;
            result.ChangedUrlCount = 0;
            result.DirectiveCreated = false;
            result.DirectiveDeleted = false;
            result.InventorySources.Clear();
        }
    }

    private static CspOperationResult ExecuteOperation(CspPolicy policy, CspOperation operation)
    {
        List<string> sourcesBefore = operation.CreateDirective
            ? new List<string>()
            : policy.Directives
                .First(directive =>
                    directive.Name.Equals(operation.Directive, StringComparison.OrdinalIgnoreCase))
                .Sources
                .ToList();
        int changedUrlCount = 0;
        bool directiveCreated = false;
        bool directiveDeleted = false;
        var inventorySources = new List<string>();
        string message;

        switch (operation.Action)
        {
            case "add" when operation.CreateDirective:
                changedUrlCount = policy.CreateDirective(
                    operation.Directive,
                    operation.Keywords.Concat(operation.Urls));
                directiveCreated = true;
                List<string> createdSources = policy.Directives
                    .First(directive =>
                        directive.Name.Equals(operation.Directive, StringComparison.OrdinalIgnoreCase))
                    .Sources
                    .ToList();
                inventorySources.AddRange(createdSources);
                message = createdSources.Count == 0
                    ? $"Created empty directive '{operation.Directive}'."
                    : $"Created directive '{operation.Directive}' with sources: {FormatValues(createdSources)}.";
                break;

            case "add":
                IReadOnlyList<string> addedValues = operation.SourceKind == "keyword"
                    ? operation.Keywords
                    : operation.Urls;
                changedUrlCount = policy.AddUrls(operation.Directive, addedValues);
                inventorySources.AddRange(addedValues);
                message = operation.SourceKind == "keyword"
                    ? $"Added keyword to '{operation.Directive}': {FormatValues(addedValues)}."
                    : $"Added to '{operation.Directive}': {FormatValues(addedValues)}.";
                break;

            case "edit" when operation.SourceKind == "keyword":
                CspKeywordReplacement keywordReplacement =
                    operation.KeywordReplacements.Single();
                if (keywordReplacement.OldKeyword.Equals(
                    keywordReplacement.NewKeyword,
                    StringComparison.Ordinal))
                {
                    throw new InvalidDataException(
                        $"Cannot edit keyword '{keywordReplacement.OldKeyword}' in directive " +
                        $"'{operation.Directive}' because oldKeyword and newKeyword are the same.");
                }
                List<CspUrlReplacement> keywordReplacements = operation.KeywordReplacements
                    .Select(item => new CspUrlReplacement
                    {
                        OldUrl = item.OldKeyword,
                        NewUrl = item.NewKeyword
                    })
                    .ToList();
                changedUrlCount = policy.UpdateUrls(operation.Directive, keywordReplacements);
                inventorySources.AddRange(
                    operation.KeywordReplacements.Select(item => item.NewKeyword));
                message =
                    $"Edited keyword in '{operation.Directive}': " +
                    $"{FormatKeywordReplacements(operation.KeywordReplacements)}.";
                break;

            case "edit":
                changedUrlCount = policy.UpdateUrls(
                    operation.Directive,
                    operation.UrlReplacements);
                inventorySources.AddRange(
                    operation.UrlReplacements.Select(item => item.NewUrl));
                message =
                    $"Edited URL/source in '{operation.Directive}': " +
                    $"{FormatUrlReplacements(operation.UrlReplacements)}.";
                break;

            case "delete" when operation.DeleteDirective:
                changedUrlCount = policy.DeleteDirective(operation.Directive);
                directiveDeleted = true;
                message = sourcesBefore.Count > 0
                    ? $"Deleted directive '{operation.Directive}' and its sources: {FormatValues(sourcesBefore)}."
                    : $"Deleted empty directive '{operation.Directive}'.";
                break;

            case "delete":
                IReadOnlyList<string> deletedValues = operation.SourceKind == "keyword"
                    ? operation.Keywords
                    : operation.Urls;
                changedUrlCount = policy.DeleteUrls(operation.Directive, deletedValues);
                message = operation.SourceKind == "keyword"
                    ? $"Deleted keyword from '{operation.Directive}': {FormatValues(deletedValues)}."
                    : $"Deleted from '{operation.Directive}': {FormatValues(deletedValues)}.";
                break;

            default:
                throw new InvalidDataException($"Unsupported action '{operation.Action}'.");
        }

        return new CspOperationResult
        {
            Index = operation.Index,
            Action = operation.Action,
            Directive = operation.Directive,
            ChangedUrlCount = changedUrlCount,
            DirectiveCreated = directiveCreated,
            DirectiveDeleted = directiveDeleted,
            InventorySources = inventorySources,
            Message = message
        };
    }

    private static string BuildOperationSummary(IEnumerable<CspOperationResult> operations) =>
        string.Join(
            " ",
            operations.Select(operation =>
                $"#{operation.Index} {operation.Status}: {operation.Message}"));

    private static string FormatValues(IEnumerable<string> values) =>
        string.Join(", ", values.Select(value => $"[{value}]"));

    private static string FormatUrlReplacements(
        IEnumerable<CspUrlReplacement> urlReplacements) =>
        string.Join(
            ", ",
            urlReplacements.Select(item => $"[{item.OldUrl}] -> [{item.NewUrl}]"));

    private static string FormatKeywordReplacements(
        IEnumerable<CspKeywordReplacement> replacements) =>
        string.Join(
            ", ",
            replacements.Select(item =>
                $"[{item.OldKeyword}] -> [{item.NewKeyword}]"));

    private static List<XmlElement> FindHeaderNodes(XmlElement configuration, string headerName)
    {
        var customHeaders = FindDirectChild(
            FindDirectChild(
                FindDirectChild(configuration, "system.webServer"),
                "httpProtocol"),
            "customHeaders");

        if (customHeaders is null)
            return new List<XmlElement>();

        return customHeaders.ChildNodes
            .OfType<XmlElement>()
            .Where(element =>
                (element.LocalName.Equals("add", StringComparison.OrdinalIgnoreCase) ||
                 element.LocalName.Equals("remove", StringComparison.OrdinalIgnoreCase)) &&
                string.Equals(element.GetAttribute("name"), headerName, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private static void SetHeader(XmlElement configuration, string headerName, string value)
    {
        var customHeaders = GetOrCreateCustomHeaders(configuration);
        RemoveAddHeaderEntries(customHeaders, headerName);

        var add = customHeaders.OwnerDocument!.CreateElement("add");
        add.SetAttribute("name", headerName);
        add.SetAttribute("value", value);
        customHeaders.AppendChild(add);
    }

    private static void RemoveHeader(XmlElement configuration, string headerName)
    {
        var customHeaders = GetOrCreateCustomHeaders(configuration);
        RemoveAddHeaderEntries(customHeaders, headerName);

        // Preserve an existing architectural <remove> entry exactly where it
        // already is. Only create one when the web.config did not have one.
        bool hasRemoveHeader = customHeaders.ChildNodes
            .OfType<XmlElement>()
            .Any(element =>
                element.LocalName.Equals("remove", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(
                    element.GetAttribute("name"),
                    headerName,
                    StringComparison.OrdinalIgnoreCase));
        if (!hasRemoveHeader)
        {
            var remove = customHeaders.OwnerDocument!.CreateElement("remove");
            remove.SetAttribute("name", headerName);
            customHeaders.AppendChild(remove);
        }
    }

    private static void RemoveAddHeaderEntries(XmlElement customHeaders, string headerName)
    {
        var matchingEntries = customHeaders.ChildNodes
            .OfType<XmlElement>()
            .Where(element =>
                element.LocalName.Equals("add", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(element.GetAttribute("name"), headerName, StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (XmlElement element in matchingEntries)
            customHeaders.RemoveChild(element);
    }

    private static XmlElement GetOrCreateCustomHeaders(XmlElement configuration)
    {
        var systemWebServer = FindDirectChild(configuration, "system.webServer")
            ?? AppendElement(configuration, "system.webServer");
        var httpProtocol = FindDirectChild(systemWebServer, "httpProtocol")
            ?? AppendElement(systemWebServer, "httpProtocol");
        var customHeaders = FindDirectChild(httpProtocol, "customHeaders")
            ?? AppendElement(httpProtocol, "customHeaders");

        if (customHeaders.HasAttribute("configSource") || customHeaders.HasAttribute("file"))
        {
            throw new InvalidOperationException(
                "The <customHeaders> element uses configSource or file. Update that external configuration file instead.");
        }

        return customHeaders;
    }

    private static XmlElement? FindDirectChild(XmlElement? parent, string localName) =>
        parent?.ChildNodes.OfType<XmlElement>().FirstOrDefault(element =>
            element.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase));

    private static XmlElement AppendElement(XmlElement parent, string localName)
    {
        var element = parent.OwnerDocument!.CreateElement(localName);
        parent.AppendChild(element);
        return element;
    }

    private static string CreateBackup(string webConfigPath, string backupDirectory)
    {
        Directory.CreateDirectory(backupDirectory);
        string fileName = $"web.config.{DateTime.Now:yyyyMMdd_HHmmss_fff}.{Guid.NewGuid():N}.bak";
        string backupPath = Path.Combine(backupDirectory, fileName);
        File.Copy(webConfigPath, backupPath, overwrite: false);
        return backupPath;
    }

    private static void SaveAtomically(XmlDocument document, string targetPath)
    {
        string tempPath = $"{targetPath}.csp-tmp-{Guid.NewGuid():N}";
        try
        {
            using (var writer = XmlWriter.Create(tempPath, new XmlWriterSettings
            {
                Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                Indent = true,
                NewLineChars = Environment.NewLine,
                NewLineHandling = NewLineHandling.Replace
            }))
            {
                document.Save(writer);
            }

            try
            {
                File.Replace(tempPath, targetPath, null, ignoreMetadataErrors: true);
            }
            catch (PlatformNotSupportedException)
            {
                File.Move(tempPath, targetPath, overwrite: true);
            }
            catch (IOException)
            {
                File.Move(tempPath, targetPath, overwrite: true);
            }
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    private static void RestoreBackupAtomically(string backupPath, string targetPath)
    {
        string tempPath = $"{targetPath}.csp-rollback-{Guid.NewGuid():N}";
        try
        {
            File.Copy(backupPath, tempPath, overwrite: false);
            try
            {
                File.Replace(tempPath, targetPath, null, ignoreMetadataErrors: true);
            }
            catch (PlatformNotSupportedException)
            {
                File.Move(tempPath, targetPath, overwrite: true);
            }
            catch (IOException)
            {
                File.Move(tempPath, targetPath, overwrite: true);
            }
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }
}
