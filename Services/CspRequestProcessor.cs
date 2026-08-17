using System.Text.Json;
using System.Text.Json.Serialization;
using CspWebConfigService.Models;

namespace CspWebConfigService.Services;

public sealed class CspRequestProcessor
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private readonly CspWebConfigEditor _editor;
    private readonly AppLogger _logger;

    public CspRequestProcessor(
        CspWebConfigEditor editor,
        AppLogger logger)
    {
        _editor = editor;
        _logger = logger;
    }

    public async Task ProcessPendingAsync(
        ServiceOptions options,
        CancellationToken cancellationToken)
    {
        foreach ((string siteName, SiteOptions site) in
                 options.Sites.OrderBy(item => item.Key, StringComparer.OrdinalIgnoreCase))
        {
            foreach ((string targetName, TargetOptions target) in
                     site.Targets.OrderBy(item => item.Key, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    await ProcessDirectoryAsync(
                        siteName,
                        targetName,
                        target,
                        target.IncomingDirectory,
                        isAdminRequest: false,
                        options,
                        cancellationToken);
                    await ProcessDirectoryAsync(
                        siteName,
                        targetName,
                        target,
                        target.AdminIncomingDirectory,
                        isAdminRequest: true,
                        options,
                        cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.Error(
                        ex,
                        "Could not process target request folders; other targets will continue. " +
                        "Site={Site}; Target={Target}",
                        siteName,
                        targetName);
                }
            }
        }
    }

    private async Task ProcessDirectoryAsync(
        string siteName,
        string targetName,
        TargetOptions target,
        string incomingDirectory,
        bool isAdminRequest,
        ServiceOptions options,
        CancellationToken cancellationToken)
    {
        var files = Directory.EnumerateFiles(
                incomingDirectory,
                "*.json",
                SearchOption.TopDirectoryOnly)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (files.Count > 0)
        {
            _logger.Information(
                "Found {RequestCount} pending CSP request file(s). Site={Site}; Target={Target}; " +
                "Channel={RequestChannel}; Directory={IncomingDirectory}",
                files.Count,
                siteName,
                targetName,
                isAdminRequest ? "IT Admin" : "User",
                incomingDirectory);
        }

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await ProcessFileAsync(
                file,
                siteName,
                targetName,
                target,
                isAdminRequest,
                options,
                cancellationToken);
        }
    }

    private async Task ProcessFileAsync(
        string filePath,
        string siteName,
        string targetName,
        TargetOptions target,
        bool isAdminRequest,
        ServiceOptions options,
        CancellationToken cancellationToken)
    {
        var result = new RequestResult
        {
            SourceFileName = Path.GetFileName(filePath),
            RequestId = Guid.NewGuid().ToString("N"),
            IsAdminRequest = isAdminRequest,
            Site = siteName,
            Target = targetName,
            WebConfigPath = target.WebConfigPath
        };
        var workflow = new RequestWorkflowLog(
            _logger,
            result.RequestId!,
            siteName,
            targetName,
            result.RequestChannel);
        workflow.Information(
            "REQUEST DETECTED",
            $"File={result.SourceFileName}; SourcePath={filePath}");

        try
        {
            string json = await ReadWhenReadyAsync(filePath, options, cancellationToken);
            workflow.Information(
                "FILE READ",
                $"Read {json.Length} character(s) after confirming the file was ready.");
            var request = JsonSerializer.Deserialize<CspRequest>(json, JsonOptions)
                ?? throw new InvalidDataException("The JSON request is empty.");
            workflow.Information(
                "JSON PARSED",
                "The request JSON was parsed and unknown properties were rejected.");

            if (string.IsNullOrWhiteSpace(request.Target))
            {
                request.Target = targetName;
            }
            else if (!request.Target.Trim().Equals(
                         targetName,
                         StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"Request target '{request.Target.Trim()}' does not match the configured target " +
                    $"'{targetName}' that owns this request directory. Remove target from the JSON or " +
                    "move the file to the matching target's configured user request directory.");
            }
            workflow.Information(
                "ROUTE CONFIRMED",
                $"The containing directory authoritatively maps to Site={siteName}; Target={targetName}.");

            result.Author = request.Author;
            PopulateRequestSummary(request, result);

            List<CspOperation> operations = RequestValidator.ValidateAndExpand(
                request,
                options,
                isAdminRequest);
            workflow.Information(
                "REQUEST EXPANDED",
                $"Expanded grouped JSON into {operations.Count} item-level operation(s); " +
                $"Author={(request.Author ?? "not supplied")}.");
            string webConfigPath = options.GetTargetPath(siteName, targetName);
            result.WebConfigPath = webConfigPath;

            HashSet<string> existingDirectives = _editor.ReadExistingDirectives(
                webConfigPath,
                options.HeaderName);
            workflow.Information(
                "CURRENT CSP INSPECTED",
                $"Read {existingDirectives.Count} existing directive(s) from '{webConfigPath}'.");
            var reportedMissingDirectives = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var executableOperations = new List<CspOperation>();
            var preliminaryResults = new List<CspOperationResult>();
            foreach (CspOperation operation in operations)
            {
                bool directiveExists = existingDirectives.Contains(operation.Directive);
                if (operation.CreateDirective)
                {
                    if (directiveExists)
                    {
                        preliminaryResults.Add(CreateFailedOperationResult(
                            operation,
                            $"Directive '{operation.Directive}' already exists in the current CSP."));
                        continue;
                    }
                }
                else if (!directiveExists)
                {
                    if (reportedMissingDirectives.Add(operation.Directive))
                    {
                        string failure = operation.Action == "add"
                            ? $"Directive '{operation.Directive}' was not found in the current CSP. " +
                              "Add requests can only append sources to an existing directive."
                            : $"Directive '{operation.Directive}' was not found in the current CSP.";
                        preliminaryResults.Add(CreateFailedOperationResult(operation, failure));
                    }
                    continue;
                }

                try
                {
                    RequestValidator.ValidateIntroducedSources(operation);
                    executableOperations.Add(operation);
                }
                catch (Exception ex)
                {
                    preliminaryResults.Add(CreateFailedOperationResult(operation, ex.Message));
                }
            }

            result.Actions = operations.Select(operation => operation.Action)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            result.Directives = operations.Select(operation => operation.Directive)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            workflow.Information(
                "PREFLIGHT COMPLETED",
                $"EligibleOperations={executableOperations.Count}; " +
                $"RejectedOperations={preliminaryResults.Count}; " +
                $"Actions={string.Join(",", result.Actions)}; " +
                $"Directives={string.Join(",", result.Directives)}.");

            CspChangeResult change = _editor.Apply(
                siteName,
                targetName,
                target,
                executableOperations,
                webConfigPath,
                options,
                preliminaryResults,
                workflow,
                cancellationToken);
            bool hasSuccessfulOperations = change.Operations.Any(operation => operation.Successful);
            bool hasFailedOperations = change.Operations.Any(operation => !operation.Successful);
            result.Successful = hasSuccessfulOperations;
            result.PartiallySuccessful = hasSuccessfulOperations && hasFailedOperations;
            result.Changed = change.Changed;
            result.Message = change.Message;
            result.FailureCause = hasFailedOperations
                ? string.Join(
                    " ",
                    change.Operations
                        .Where(operation => !operation.Successful)
                        .Select(operation => $"#{operation.Index}: {operation.FailureCause}"))
                : null;
            result.BackupPath = change.BackupPath;
            result.ChangedUrlCount = change.ChangedUrlCount;
            result.Operations = change.Operations.ToList();

            foreach (CspOperationResult operation in change.Operations)
            {
                if (operation.Successful)
                {
                    workflow.Information(
                        "OPERATION RESULT",
                        $"Operation #{operation.Index}; Status={operation.Status}; " +
                        $"Action={operation.Action}; Directive={operation.Directive}; " +
                        $"Details={operation.Message}");
                }
                else
                {
                    workflow.Warning(
                        "OPERATION RESULT",
                        $"Operation #{operation.Index}; Status={operation.Status}; " +
                        $"Action={operation.Action}; Directive={operation.Directive}; " +
                        $"Details={operation.Message}");
                }
            }

            if (result.PartiallySuccessful || !result.Successful)
            {
                workflow.Warning(
                    "OUTCOME CALCULATED",
                    $"Status={result.Status}; Changed={change.Changed}; " +
                    $"ChangedSources={result.ChangedUrlCount}; Outcome={change.Message}");
            }
            else
            {
                workflow.Information(
                    "OUTCOME CALCULATED",
                    $"Status={result.Status}; Changed={change.Changed}; " +
                    $"ChangedSources={result.ChangedUrlCount}; Outcome={change.Message}");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            workflow.Warning(
                "PROCESSING CANCELLED",
                "The service is stopping; the request remains available for a later processing cycle.");
            throw;
        }
        catch (JsonException ex)
        {
            result.Message = $"Invalid JSON: {ex.Message}";
            result.FailureCause = result.Message;
            workflow.Error(
                ex,
                "JSON REJECTED",
                result.Message);
        }
        catch (Exception ex)
        {
            result.Message = ex.Message;
            result.FailureCause = ex.Message;
            workflow.Error(
                ex,
                "REQUEST FAILED",
                ex.Message);
        }

        string destinationDirectory = result.Successful
            ? target.ProcessedDirectory
            : target.FailedDirectory;
        workflow.Information(
            "ARCHIVE STARTED",
            $"Moving the source request to '{destinationDirectory}'.");
        string movedPath = MoveToResultFolder(filePath, destinationDirectory);
        workflow.Information(
            "REQUEST ARCHIVED",
            $"Moved request to '{movedPath}'.");

        await File.WriteAllTextAsync(
            movedPath + ".result.json",
            JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }),
            cancellationToken);
        workflow.Information(
            "RESULT WRITTEN",
            $"Wrote machine-readable result '{movedPath}.result.json'.");

        bool auditWritten = await WriteAuditLogAsync(
            result,
            options,
            workflow,
            cancellationToken);
        if (auditWritten)
        {
            workflow.Information(
                "AUDIT WRITTEN",
                $"Appended the request result to the daily JSONL audit log in '{options.LogDirectory}'.");
        }
        workflow.Complete(
            result.Status,
            $"Changed={result.Changed}; ChangedSources={result.ChangedUrlCount}; " +
            $"Request={movedPath}; Result={movedPath}.result.json");
    }

    private static CspOperationResult CreateFailedOperationResult(
        CspOperation operation,
        string failureCause) =>
        new()
        {
            Index = operation.Index,
            Action = operation.Action,
            Directive = operation.Directive,
            Successful = false,
            FailureCause = failureCause,
            Message = failureCause
        };

    private static void PopulateRequestSummary(CspRequest request, RequestResult result)
    {
        var groups = new (string Action, CspActionGroup? Group)[]
        {
            ("add", request.Actions?.Add),
            ("edit", request.Actions?.Edit),
            ("delete", request.Actions?.Delete)
        };

        result.Actions = groups
            .Where(item => item.Group is not null)
            .Select(item => item.Action)
            .ToList();
        result.Directives = groups
            .Where(item => item.Group?.Directives is not null)
            .SelectMany(item => item.Group!.Directives)
            .Where(change => change is not null && !string.IsNullOrWhiteSpace(change.Directive))
            .Select(change => change.Directive.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static async Task<string> ReadWhenReadyAsync(
        string path,
        ServiceOptions options,
        CancellationToken cancellationToken)
    {
        Exception? lastException = null;

        for (int attempt = 1; attempt <= options.FileReadyRetryCount; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await using var stream = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.None,
                    bufferSize: 4096,
                    options: FileOptions.SequentialScan);

                if (stream.Length > options.MaxRequestFileSizeBytes)
                {
                    throw new InvalidDataException(
                        $"Request is larger than MaxRequestFileSizeBytes ({options.MaxRequestFileSizeBytes}).");
                }

                using var reader = new StreamReader(stream);
                return await reader.ReadToEndAsync(cancellationToken);
            }
            catch (IOException ex)
            {
                lastException = ex;
                await Task.Delay(options.FileReadyDelayMilliseconds, cancellationToken);
            }
            catch (UnauthorizedAccessException ex)
            {
                lastException = ex;
                await Task.Delay(options.FileReadyDelayMilliseconds, cancellationToken);
            }
        }

        throw new IOException($"Could not read '{path}' because it may still be copied or locked.", lastException);
    }

    private static string MoveToResultFolder(string sourcePath, string destinationDirectory)
    {
        Directory.CreateDirectory(destinationDirectory);
        string fileName = Path.GetFileName(sourcePath);
        string destinationPath = Path.Combine(destinationDirectory, fileName);

        if (File.Exists(destinationPath))
        {
            destinationPath = Path.Combine(
                destinationDirectory,
                $"{Path.GetFileNameWithoutExtension(fileName)}.{DateTime.Now:yyyyMMdd_HHmmss_fff}.{Guid.NewGuid():N}.json");
        }

        File.Move(sourcePath, destinationPath);
        return destinationPath;
    }

    private static async Task<bool> WriteAuditLogAsync(
        RequestResult result,
        ServiceOptions options,
        RequestWorkflowLog workflow,
        CancellationToken cancellationToken)
    {
        try
        {
            Directory.CreateDirectory(options.LogDirectory);
            string path = Path.Combine(options.LogDirectory, $"csp-audit-{DateTime.Now:yyyy-MM-dd}.jsonl");
            await File.AppendAllTextAsync(path, JsonSerializer.Serialize(result) + Environment.NewLine, cancellationToken);
            return true;
        }
        catch (Exception ex)
        {
            workflow.Error(
                ex,
                "AUDIT WRITE FAILED",
                $"Could not append the result for '{result.SourceFileName}' to the daily JSONL audit log.");
            return false;
        }
    }
}
