using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Assimalign.Viu.LanguageService;

namespace Assimalign.Viu.LanguageServer;

internal sealed class LanguageServerHost
{
    private static readonly TimeSpan DocumentPublicationDebounceDelay =
        TimeSpan.FromMilliseconds(75);

    private const int ParseErrorCode = -32700;
    private const int InvalidRequestCode = -32600;
    private const int MethodNotFoundCode = -32601;
    private const int InvalidParametersCode = -32602;
    private const int InternalErrorCode = -32603;
    // The Language Server Protocol's RequestCancelled code: the reply for a request whose
    // $/cancelRequest arrived while it was still in flight.
    private const int RequestCancelledCode = -32800;
    private const int RequestFailedCode = -32803;

    private readonly ILanguageService languageService;
    private readonly HashSet<string> openSupportedDocuments =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ViuProjectContextReader projectContextReader = new();
    private readonly ViuClassCatalogReader classCatalogReader = new();
    // The status transition ledger ([V01.01.12.23], #259): project file path -> the last reported
    // state signature. A status is reported only when its signature differs from the project's
    // last reported one — never once per keystroke, and never merely once ever: recovery
    // overwrites the signature, so a later re-degradation re-warns. Concurrent request tasks race
    // through TryAdd/TryUpdate, so exactly one task wins any given transition.
    private readonly ConcurrentDictionary<string, string> reportedProjectStatuses =
        new(StringComparer.OrdinalIgnoreCase);
    // Keyed by the request identifier's raw JSON text (JsonElement.GetRawText()), so the numeric
    // identifier 1 and the string identifier "1" stay distinct per JSON-RPC. The loop thread adds
    // entries; request tasks remove their own entry from pool threads.
    private readonly ConcurrentDictionary<string, LanguageServerPendingRequestCancellation>
        pendingRequestCancellations =
        new(StringComparer.Ordinal);
    // Loop-thread only: the dispatched request tasks. Completed tasks are pruned each iteration,
    // and the list is drained before the shutdown reply and before RunAsync returns.
    private readonly List<Task> inFlightRequests = new();
    // Loop-thread only: every scheduled publication remains tracked even after a newer edit cancels
    // it, so shutdown and stream teardown never leave a task writing to a disposed output stream.
    private readonly List<Task> inFlightPublications = new();
    // State objects survive close/reopen so an older canceled task and a newer inline close/open
    // publication share the same write gate and can never reverse their notification order.
    private readonly Dictionary<string, LanguageServerDocumentPublicationState> documentPublications =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<CancellationToken, Task> documentPublicationDelay;
    private LanguageServerClientCapabilities clientCapabilities =
        LanguageServerClientCapabilities.Default;
    private bool shutdownRequested;

    internal LanguageServerHost()
        : this(LanguageServices.Create())
    {
    }

    internal LanguageServerHost(ILanguageService languageService)
        : this(
            languageService,
            cancellationToken => Task.Delay(DocumentPublicationDebounceDelay, cancellationToken))
    {
    }

    internal LanguageServerHost(
        ILanguageService languageService,
        Func<CancellationToken, Task> documentPublicationDelay)
    {
        this.languageService = languageService ?? throw new ArgumentNullException(nameof(languageService));
        this.documentPublicationDelay = documentPublicationDelay ??
            throw new ArgumentNullException(nameof(documentPublicationDelay));
    }

    /// <summary>
    /// Runs the JSON-RPC message loop. Notifications and lifecycle messages apply inline in
    /// receive order before the next message is read; feature requests dispatch to tracked tasks
    /// and may answer out of receive order relative to each other. A dispatched request may
    /// therefore observe document synchronization newer than its send time (monotonic reads) —
    /// the accepted Language Server Protocol idiom, which clients compensate for with document
    /// versions and <c>$/cancelRequest</c>.
    /// </summary>
    internal async Task<int> RunAsync(
        Stream input,
        Stream output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);

        var reader = new LanguageServerProtocolMessageReader(input);
        var writer = new LanguageServerProtocolMessageWriter(output);

        while (!cancellationToken.IsCancellationRequested)
        {
            inFlightRequests.RemoveAll(task => task.IsCompleted);
            inFlightPublications.RemoveAll(task => task.IsCompleted);

            JsonDocument? document;
            try
            {
                document = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (JsonException exception)
            {
                await WriteErrorAsync(
                        writer,
                        identifier: (JsonNode?)null,
                        ParseErrorCode,
                        exception.Message,
                        cancellationToken)
                    .ConfigureAwait(false);
                continue;
            }
            catch (InvalidDataException exception)
            {
                await WriteErrorAsync(
                        writer,
                        identifier: (JsonNode?)null,
                        ParseErrorCode,
                        exception.Message,
                        cancellationToken)
                    .ConfigureAwait(false);
                continue;
            }

            if (document is null)
            {
                // End of input without an exit message: drain so no request task is left writing
                // to an output stream the caller disposes right after RunAsync returns.
                await DrainInFlightOperationsAsync().ConfigureAwait(false);
                return 0;
            }

            using (document)
            {
                var shouldExit = await ProcessMessageAsync(
                        document.RootElement,
                        writer,
                        cancellationToken)
                    .ConfigureAwait(false);
                if (shouldExit)
                {
                    return shutdownRequested ? 0 : 1;
                }
            }
        }

        return 0;
    }

    private async ValueTask<bool> ProcessMessageAsync(
        JsonElement message,
        LanguageServerProtocolMessageWriter writer,
        CancellationToken cancellationToken)
    {
        if (message.ValueKind != JsonValueKind.Object ||
            !message.TryGetProperty("method", out var methodElement) ||
            methodElement.ValueKind != JsonValueKind.String)
        {
            var optionalIdentifier = GetOptionalIdentifier(message);
            await WriteErrorAsync(
                    writer,
                    optionalIdentifier.HasValue ? CloneElement(optionalIdentifier.Value) : null,
                    InvalidRequestCode,
                    "A JSON-RPC message must contain a string method.",
                    cancellationToken)
                .ConfigureAwait(false);
            return false;
        }

        var method = methodElement.GetString()!;
        var hasIdentifier = message.TryGetProperty("id", out var identifier);
        var parameters = message.TryGetProperty("params", out var parameterElement)
            ? parameterElement
            : default;

        try
        {
            switch (method)
            {
                case "initialize":
                    clientCapabilities = LanguageServerClientCapabilities.Read(parameters);
                    await WriteResultAsync(
                            writer,
                            RequireIdentifier(hasIdentifier, identifier),
                            CreateInitializeResult(clientCapabilities),
                            cancellationToken)
                        .ConfigureAwait(false);
                    return false;

                case "initialized":
                case "$/setTrace":
                    return false;

                case "$/cancelRequest":
                    HandleCancelRequest(parameters);
                    return false;

                case "shutdown":
                    shutdownRequested = true;
                    // Draining before the reply preserves the contract that every response
                    // precedes the shutdown reply.
                    await DrainInFlightOperationsAsync().ConfigureAwait(false);
                    await WriteResultAsync(
                            writer,
                            RequireIdentifier(hasIdentifier, identifier),
                            result: null,
                            cancellationToken)
                        .ConfigureAwait(false);
                    return false;

                case "exit":
                    // Deliberate deviation from the protocol's "exit immediately": publications
                    // are canceled, while already-dispatched feature requests drain so no response
                    // writes to an output stream the caller disposes right after RunAsync returns.
                    await DrainInFlightOperationsAsync().ConfigureAwait(false);
                    return true;

                case "textDocument/didOpen":
                    await HandleDidOpenAsync(parameters, writer, cancellationToken).ConfigureAwait(false);
                    return false;

                case "textDocument/didChange":
                    await HandleDidChangeAsync(parameters, writer, cancellationToken).ConfigureAwait(false);
                    return false;

                case "textDocument/didClose":
                    await HandleDidCloseAsync(parameters, writer, cancellationToken).ConfigureAwait(false);
                    return false;

                case "textDocument/completion":
                case "textDocument/hover":
                case "textDocument/definition":
                case "completionItem/resolve":
                case "textDocument/documentSymbol":
                case "textDocument/foldingRange":
                case "textDocument/semanticTokens/full":
                case "textDocument/codeAction":
                case "textDocument/signatureHelp":
                case "textDocument/references":
                case "textDocument/documentHighlight":
                case "textDocument/prepareRename":
                case "textDocument/rename":
                case "textDocument/linkedEditingRange":
                case "textDocument/formatting":
                case "textDocument/rangeFormatting":
                    await DispatchFeatureRequestAsync(
                            method,
                            RequireIdentifier(hasIdentifier, identifier),
                            parameters,
                            writer,
                            cancellationToken)
                        .ConfigureAwait(false);
                    return false;

                default:
                    if (hasIdentifier)
                    {
                        await WriteErrorAsync(
                                writer,
                                identifier,
                                MethodNotFoundCode,
                                $"The method '{method}' is not supported.",
                                cancellationToken)
                            .ConfigureAwait(false);
                    }

                    return false;
            }
        }
        catch (LanguageServerProtocolRequestException exception)
        {
            if (hasIdentifier)
            {
                await WriteErrorAsync(
                        writer,
                        identifier,
                        exception.Code,
                        exception.Message,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            return false;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (hasIdentifier)
            {
                await WriteErrorAsync(
                        writer,
                        identifier,
                        InternalErrorCode,
                        exception.Message,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            return false;
        }
    }

    private void HandleCancelRequest(JsonElement parameters)
    {
        if (parameters.ValueKind != JsonValueKind.Object ||
            !parameters.TryGetProperty("id", out var identifier))
        {
            return;
        }

        // An unknown identifier is silently ignored: the request either never dispatched or has
        // already answered, and cancellation of a finished request is a no-op per the protocol.
        if (pendingRequestCancellations.TryGetValue(identifier.GetRawText(), out var pendingCancellation))
        {
            CancelRequest(pendingCancellation.Source);
        }
    }

    private async ValueTask DrainInFlightOperationsAsync()
    {
        CancelAllDocumentPublications();
        await DrainInFlightRequestsAsync().ConfigureAwait(false);
        if (inFlightPublications.Count == 0)
        {
            return;
        }

        // Publication tasks translate cancellation and compute failures into an omitted stale
        // round, so the tracked task list has the same never-fault contract as feature requests.
        await Task.WhenAll(inFlightPublications).ConfigureAwait(false);
        inFlightPublications.Clear();
    }

    private async ValueTask DrainInFlightRequestsAsync()
    {
        if (inFlightRequests.Count == 0)
        {
            return;
        }

        // A tracked request task never faults — every failure becomes a JSON-RPC reply or is
        // swallowed on host teardown — so a bare WhenAll is safe here.
        await Task.WhenAll(inFlightRequests).ConfigureAwait(false);
        inFlightRequests.Clear();
    }

    private async ValueTask DispatchFeatureRequestAsync(
        string method,
        JsonElement identifier,
        JsonElement parameters,
        LanguageServerProtocolMessageWriter writer,
        CancellationToken cancellationToken)
    {
        // Parameters are parsed fully on the loop thread: every JsonElement points into the pooled
        // JsonDocument the loop disposes at the end of this iteration, so a dispatched task must
        // only ever see the JsonDocument-independent pending-request record.
        var pending = CreatePendingRequest(method, identifier, parameters, out var inlineResult);
        if (pending is null)
        {
            // Closed or unsupported documents (and clients without a required capability) answer
            // inline with the empty/echo result, keeping those replies in strict receive order.
            await WriteResultAsync(writer, identifier, inlineResult, cancellationToken).ConfigureAwait(false);
            return;
        }

        var requestCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pendingCancellation = new LanguageServerPendingRequestCancellation(
            pending.DocumentUri,
            requestCancellation);
        if (!pendingRequestCancellations.TryAdd(pending.IdentifierKey, pendingCancellation))
        {
            // A duplicate in-flight identifier would make $/cancelRequest ambiguous, so the
            // protocol-violating request is rejected instead of orphaning a cancellation source.
            requestCancellation.Dispose();
            await WriteErrorAsync(
                    writer,
                    identifier,
                    InvalidRequestCode,
                    "A request with this identifier is already in flight.",
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        LanguageServerDocumentPublicationState? publicationState = null;
        var replacePublication = false;
        if (IsSemanticFeatureRequest(pending.Method))
        {
            // Semantic feature requests are latency-sensitive. Invalidate the current background
            // round before the request can enter the language service, then keep its replacement
            // behind the per-document feature barrier until the response has been written.
            publicationState = GetDocumentPublicationState(pending.DocumentUri);
            replacePublication = publicationState.BeginFeatureRequest();
        }

        var requestTask = RunRequestAsync(
            pending,
            requestCancellation,
            publicationState,
            writer,
            cancellationToken);
        inFlightRequests.Add(
            publicationState is null
                ? requestTask
                : CompleteFeatureRequestAsync(requestTask, publicationState));
        if (replacePublication)
        {
            ScheduleDocumentPublication(writer, pending.DocumentUri, cancellationToken);
        }
    }

    private static async Task CompleteFeatureRequestAsync(
        Task requestTask,
        LanguageServerDocumentPublicationState publicationState)
    {
        try
        {
            await requestTask.ConfigureAwait(false);
        }
        finally
        {
            publicationState.EndFeatureRequest();
        }
    }

    private LanguageServerPendingRequest? CreatePendingRequest(
        string method,
        JsonElement identifier,
        JsonElement parameters,
        out JsonNode? inlineResult)
    {
        switch (method)
        {
            case "textDocument/completion":
            case "textDocument/hover":
            case "textDocument/definition":
            case "textDocument/signatureHelp":
            case "textDocument/references":
            case "textDocument/documentHighlight":
            case "textDocument/prepareRename":
            case "textDocument/rename":
            case "textDocument/linkedEditingRange":
            {
                var (documentUri, position) = GetDocumentPosition(parameters);
                var newName = method == "textDocument/rename"
                    ? GetRequiredString(parameters, "newName")
                    : null;
                if (!IsOpenAndSupported(documentUri))
                {
                    if (method == "textDocument/rename")
                    {
                        throw new LanguageServerProtocolRequestException(
                            RequestFailedCode,
                            "The document is not open in the Viu language server.");
                    }

                    inlineResult = method switch
                    {
                        "textDocument/completion" =>
                            CreateCompletionList(new JsonArray(), isIncomplete: false),
                        "textDocument/definition" or
                        "textDocument/references" or
                        "textDocument/documentHighlight" => new JsonArray(),
                        _ => null,
                    };
                    return null;
                }

                inlineResult = null;
                return new LanguageServerPendingRequest
                {
                    Method = method,
                    Identifier = CloneElement(identifier),
                    IdentifierKey = identifier.GetRawText(),
                    ClientCapabilities = clientCapabilities,
                    DocumentUri = documentUri,
                    Position = position,
                    IncludeDeclaration = method == "textDocument/references" &&
                        GetIncludeDeclaration(parameters),
                    NewName = newName,
                };
            }

            case "completionItem/resolve":
            {
                if (parameters.ValueKind != JsonValueKind.Object)
                {
                    throw InvalidParameters("The completion item is required.");
                }

                var completionLabel = GetRequiredString(parameters, "label");
                var item = (JsonObject)CloneElement(parameters)!;

                // A missing payload or a closed document echoes the item back unchanged: Visual
                // Studio resolves items asynchronously, and a race with didClose must never
                // surface as an error.
                if (!parameters.TryGetProperty("data", out var data) ||
                    data.ValueKind != JsonValueKind.Object ||
                    !data.TryGetProperty("documentUri", out var uriElement) ||
                    uriElement.ValueKind != JsonValueKind.String)
                {
                    inlineResult = item;
                    return null;
                }

                var documentUri = uriElement.GetString()!;
                if (!IsOpenAndSupported(documentUri))
                {
                    inlineResult = item;
                    return null;
                }

                inlineResult = null;
                return new LanguageServerPendingRequest
                {
                    Method = method,
                    Identifier = CloneElement(identifier),
                    IdentifierKey = identifier.GetRawText(),
                    ClientCapabilities = clientCapabilities,
                    DocumentUri = documentUri,
                    CompletionLabel = completionLabel,
                    ResolveItem = item,
                };
            }

            case "textDocument/formatting":
            case "textDocument/rangeFormatting":
            {
                var textDocument = GetRequiredObject(parameters, "textDocument");
                var documentUri = GetRequiredString(textDocument, "uri");
                var options = GetFormattingOptions(GetRequiredObject(parameters, "options"));
                LanguageRange? range = method == "textDocument/rangeFormatting"
                    ? GetRange(GetRequiredObject(parameters, "range"))
                    : null;

                // Nothing to format is an empty edit list, never an error ([V01.01.12.07]).
                if (!IsOpenAndSupported(documentUri))
                {
                    inlineResult = new JsonArray();
                    return null;
                }

                inlineResult = null;
                return new LanguageServerPendingRequest
                {
                    Method = method,
                    Identifier = CloneElement(identifier),
                    IdentifierKey = identifier.GetRawText(),
                    ClientCapabilities = clientCapabilities,
                    DocumentUri = documentUri,
                    FormattingOptions = options,
                    FormattingRange = range,
                };
            }

            case "textDocument/documentSymbol":
            case "textDocument/foldingRange":
            case "textDocument/semanticTokens/full":
            {
                var textDocument = GetRequiredObject(parameters, "textDocument");
                var documentUri = GetRequiredString(textDocument, "uri");
                if (!IsOpenAndSupported(documentUri))
                {
                    inlineResult = method == "textDocument/semanticTokens/full"
                        ? LanguageServerSemanticTokens.CreateResult([])
                        : new JsonArray();
                    return null;
                }

                inlineResult = null;
                return new LanguageServerPendingRequest
                {
                    Method = method,
                    Identifier = CloneElement(identifier),
                    IdentifierKey = identifier.GetRawText(),
                    ClientCapabilities = clientCapabilities,
                    DocumentUri = documentUri,
                };
            }

            default:
            {
                var textDocument = GetRequiredObject(parameters, "textDocument");
                var documentUri = GetRequiredString(textDocument, "uri");
                var range = GetRange(GetRequiredObject(parameters, "range"));

                // Without codeActionLiteralSupport only Command[] results are legal, and this
                // server implements no commands, so the honest answer is an empty result.
                if (!clientCapabilities.SupportsCodeActionLiterals ||
                    !IsOpenAndSupported(documentUri))
                {
                    inlineResult = new JsonArray();
                    return null;
                }

                inlineResult = null;
                return new LanguageServerPendingRequest
                {
                    Method = method,
                    Identifier = CloneElement(identifier),
                    IdentifierKey = identifier.GetRawText(),
                    ClientCapabilities = clientCapabilities,
                    DocumentUri = documentUri,
                    Range = range,
                };
            }
        }
    }

    private async Task RunRequestAsync(
        LanguageServerPendingRequest request,
        CancellationTokenSource requestCancellation,
        LanguageServerDocumentPublicationState? documentState,
        LanguageServerProtocolMessageWriter writer,
        CancellationToken hostCancellation)
    {
        JsonNode? result = null;
        JsonObject? statusNotification = null;
        LanguageServerProtocolRequestException? requestFailure = null;
        Exception? internalFailure = null;
        var cancelled = false;
        try
        {
            result = await Task.Run(
                    () =>
                    {
                        // The project-context probe (disk IO included) runs on the request task, and
                        // its status notification is written below before the reply.
                        if (IsSemanticFeatureRequest(request.Method))
                        {
                            statusNotification = ConfigureProjectContext(
                                request.DocumentUri,
                                documentState!,
                                IsClassCatalogFeatureRequest(request.Method),
                                requestCancellation.Token);
                        }

                        return ComputeRequestResult(
                            request,
                            requestCancellation.Token);
                    },
                    requestCancellation.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (LanguageServerProtocolRequestException exception)
        {
            requestFailure = exception;
        }
        catch (Exception exception)
        {
            internalFailure = exception;
        }
        finally
        {
            pendingRequestCancellations.TryRemove(request.IdentifierKey, out _);
            requestCancellation.Dispose();
        }

        try
        {
            // The status notification precedes the reply — legal interleaving, and the shared
            // writer serializes whole messages so the pair can never interleave with another
            // task's frames.
            if (statusNotification is not null)
            {
                await WriteNotificationAsync(
                        writer,
                        "window/logMessage",
                        statusNotification,
                        hostCancellation)
                    .ConfigureAwait(false);
            }

            // Replies use the host token only: a per-request token firing between the header and
            // payload writes would corrupt the stream framing for every later message.
            if (cancelled)
            {
                await WriteErrorAsync(
                        writer,
                        request.Identifier,
                        RequestCancelledCode,
                        "The request was canceled.",
                        hostCancellation)
                    .ConfigureAwait(false);
            }
            else if (requestFailure is not null)
            {
                await WriteErrorAsync(
                        writer,
                        request.Identifier,
                        requestFailure.Code,
                        requestFailure.Message,
                        hostCancellation)
                    .ConfigureAwait(false);
            }
            else if (internalFailure is not null)
            {
                await WriteErrorAsync(
                        writer,
                        request.Identifier,
                        InternalErrorCode,
                        internalFailure.Message,
                        hostCancellation)
                    .ConfigureAwait(false);
            }
            else
            {
                await WriteResultAsync(writer, request.Identifier, result, hostCancellation)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // Host teardown mid-write: a tracked task must always complete successfully so the
            // shutdown/exit drains stay bare Task.WhenAll calls.
        }
    }

    private JsonNode? ComputeRequestResult(
        LanguageServerPendingRequest request,
        CancellationToken cancellationToken)
        => request.Method switch
        {
            "textDocument/completion" => ComputeCompletionResult(
                request,
                cancellationToken),
            "textDocument/hover" => ComputeHoverResult(
                request,
                cancellationToken),
            "textDocument/definition" => ComputeDefinitionResult(
                request,
                cancellationToken),
            "completionItem/resolve" => ComputeCompletionItemResolveResult(
                request,
                cancellationToken),
            "textDocument/documentSymbol" => ComputeDocumentSymbolResult(request, cancellationToken),
            "textDocument/foldingRange" => ComputeFoldingRangeResult(request, cancellationToken),
            "textDocument/semanticTokens/full" => ComputeSemanticTokenResult(request, cancellationToken),
            "textDocument/signatureHelp" => ComputeSignatureHelpResult(request, cancellationToken),
            "textDocument/references" => ComputeReferencesResult(request, cancellationToken),
            "textDocument/documentHighlight" => ComputeDocumentHighlightResult(request, cancellationToken),
            "textDocument/prepareRename" => ComputePrepareRenameResult(request, cancellationToken),
            "textDocument/rename" => ComputeRenameResult(request, cancellationToken),
            "textDocument/linkedEditingRange" => ComputeLinkedEditingRangeResult(request, cancellationToken),
            "textDocument/formatting" or
            "textDocument/rangeFormatting" => ComputeFormattingResult(request, cancellationToken),
            _ => ComputeCodeActionResult(request, cancellationToken),
        };

    private async ValueTask HandleDidOpenAsync(
        JsonElement parameters,
        LanguageServerProtocolMessageWriter writer,
        CancellationToken cancellationToken)
    {
        var textDocument = GetRequiredObject(parameters, "textDocument");
        var documentUri = GetRequiredString(textDocument, "uri");
        var text = GetRequiredString(textDocument, "text");
        var version = GetOptionalInteger(textDocument, "version");

        JsonObject? statusNotification = null;
        var isSupported = ViuDocumentSupport.IsSupported(documentUri);
        if (isSupported)
        {
            openSupportedDocuments.Add(documentUri);
            statusNotification = ConfigureProjectContext(documentUri, cancellationToken);
            languageService.OpenDocument(documentUri, text, version);
        }
        else if (openSupportedDocuments.Remove(documentUri))
        {
            CancelDocumentRequests(documentUri);
            CloseLanguageDocument(documentUri);
        }

        CancelDocumentPublication(documentUri);
        await PublishSynchronizedDocumentAsync(
                writer,
                documentUri,
                isClosed: !isSupported,
                statusNotification,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async ValueTask HandleDidChangeAsync(
        JsonElement parameters,
        LanguageServerProtocolMessageWriter writer,
        CancellationToken cancellationToken)
    {
        var textDocument = GetRequiredObject(parameters, "textDocument");
        var documentUri = GetRequiredString(textDocument, "uri");
        var version = GetOptionalInteger(textDocument, "version");

        if (!IsOpenAndSupported(documentUri))
        {
            CancelDocumentPublication(documentUri);
            await PublishSynchronizedDocumentAsync(
                    writer,
                    documentUri,
                    isClosed: true,
                    statusNotification: null,
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        var contentChanges = GetRequiredArray(parameters, "contentChanges");
        var changes = new List<LanguageDocumentChange>();

        foreach (var contentChange in contentChanges.EnumerateArray())
        {
            if (contentChange.ValueKind != JsonValueKind.Object)
            {
                throw InvalidParameters("Each content change must be an object.");
            }

            var text = GetRequiredString(contentChange, "text");
            LanguageRange? range = null;
            if (contentChange.TryGetProperty("range", out var rangeElement) &&
                rangeElement.ValueKind != JsonValueKind.Null)
            {
                range = GetRange(rangeElement);
            }

            changes.Add(new LanguageDocumentChange(range, text));
        }

        // The next edit invalidates the current round before it mutates the live document. Project
        // context resolution is part of the replacement task after its debounce, never this loop.
        CancelDocumentPublication(documentUri);
        languageService.ChangeDocument(documentUri, version, changes);
        ScheduleDocumentPublication(writer, documentUri, cancellationToken);
    }

    private async ValueTask HandleDidCloseAsync(
        JsonElement parameters,
        LanguageServerProtocolMessageWriter writer,
        CancellationToken cancellationToken)
    {
        var textDocument = GetRequiredObject(parameters, "textDocument");
        var documentUri = GetRequiredString(textDocument, "uri");

        CancelDocumentRequests(documentUri);
        CancelDocumentPublication(documentUri);
        if (openSupportedDocuments.Remove(documentUri))
        {
            CloseLanguageDocument(documentUri);
        }

        await PublishSynchronizedDocumentAsync(
                writer,
                documentUri,
                isClosed: true,
                statusNotification: null,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private JsonObject ComputeCompletionResult(
        LanguageServerPendingRequest request,
        CancellationToken cancellationToken)
    {
        var completionList = languageService.GetCompletionList(
            request.DocumentUri,
            request.Position,
            cancellationToken);
        var completions = completionList.Items;
        var items = new JsonArray();
        var supportsSnippets = request.ClientCapabilities.CompletionSupportsSnippets;
        foreach (var completion in completions)
        {
            // A snippet reaches a client that cannot expand it as literal "$1"/"$0" in the author's
            // buffer, so the placeholders are rendered out and the item is sent as plain text.
            var isSnippet = completion.IsSnippet && supportsSnippets;
            var insertText = completion.IsSnippet && !supportsSnippets
                ? LanguageServerSnippetText.ToPlainText(completion.InsertText)
                : completion.InsertText;
            var item = new JsonObject
            {
                ["label"] = completion.Label,
                ["kind"] = (int)completion.Kind,
                ["detail"] = completion.Detail,
                ["insertText"] = insertText,
                ["insertTextFormat"] = isSnippet ? 2 : 1,
                ["sortText"] = completion.SortText,
                // Every item carries the resolve round-trip payload: the label is a sufficient
                // lookup key (resolution recomputes through the hover path) and the URI selects
                // the per-document stylesheet context, keeping the server stateless.
                ["data"] = new JsonObject
                {
                    ["documentUri"] = request.DocumentUri,
                    ["label"] = completion.Label,
                },
            };

            if (completion.ColorValue is not null)
            {
                // CompletionItem.data is an opaque extension payload retained for a Viu-aware
                // adapter. The standard Color kind selects stock client presentation; the computed
                // value remains available without requiring an adapter to parse CSS.
                ((JsonObject)item["data"]!)["colorValue"] = completion.ColorValue;
            }

            // Deferred documentation is omitted entirely and computed by completionItem/resolve;
            // inline one-liners keep shipping with the item.
            if (!string.IsNullOrEmpty(completion.Documentation))
            {
                item["documentation"] = LanguageServerMarkupContent.Create(
                    completion.Documentation,
                    request.ClientCapabilities.CompletionDocumentationSupportsMarkdown);
            }

            if (!string.IsNullOrEmpty(completion.FilterText))
            {
                item["filterText"] = completion.FilterText;
            }

            if (completion.EditRange is { } editRange)
            {
                item["textEdit"] = new JsonObject
                {
                    ["range"] = ToJsonRange(editRange),
                    ["newText"] = insertText,
                };
            }

            items.Add((JsonNode)item);
        }

        // A truncated result must be advertised as incomplete, otherwise the client filters its
        // cached page instead of re-requesting and the narrower candidate is never offered.
        return CreateCompletionList(
            items,
            completionList.IsIncomplete);
    }

    /// <summary>
    /// Answers <c>textDocument/definition</c> with the authored declarations of the symbol at the
    /// requested position.
    /// </summary>
    /// <remarks>
    /// Always an array, empty included: the protocol allows a null result, but a symbol with more
    /// than one declaration is ordinary in C# and one shape for every answer keeps the client from
    /// having to tell the two apart. Paths become URIs here because a path is what the language
    /// service speaks and a URI is what the protocol does.
    /// </remarks>
    private JsonNode ComputeDefinitionResult(
        LanguageServerPendingRequest request,
        CancellationToken cancellationToken)
    {
        var locations = new JsonArray();
        foreach (var location in languageService.GetDefinition(
                     request.DocumentUri,
                     request.Position,
                     cancellationToken))
        {
            if (!TryCreateDocumentUri(location.FilePath, out var uri))
            {
                continue;
            }

            locations.Add((JsonNode)new JsonObject
            {
                ["uri"] = uri,
                ["range"] = ToJsonRange(location.Range),
            });
        }

        return locations;
    }

    /// <summary>
    /// Translates signature help ([V01.01.12.07]). A parameter label is sent as an offset pair when
    /// the client supports it, because a parameter's text can occur twice in one signature; otherwise
    /// as the substring itself, which the protocol requires every client to accept.
    /// </summary>
    private JsonNode? ComputeSignatureHelpResult(
        LanguageServerPendingRequest request,
        CancellationToken cancellationToken)
    {
        var help = languageService.GetSignatureHelp(
            request.DocumentUri,
            request.Position,
            cancellationToken);
        if (help is null)
        {
            return null;
        }

        var markdown = request.ClientCapabilities.SignatureHelpSupportsMarkdown;
        var signatures = new JsonArray();
        foreach (var signature in help.Signatures)
        {
            var parameters = new JsonArray();
            foreach (var parameter in signature.Parameters)
            {
                var information = new JsonObject
                {
                    ["label"] = request.ClientCapabilities.SignatureHelpSupportsLabelOffsets
                        ? new JsonArray(
                            parameter.LabelStart,
                            parameter.LabelStart + parameter.Label.Length)
                        : parameter.Label,
                };
                if (parameter.Documentation is not null)
                {
                    information["documentation"] =
                        LanguageServerMarkupContent.Create(parameter.Documentation, markdown);
                }

                parameters.Add((JsonNode)information);
            }

            var signatureInformation = new JsonObject
            {
                ["label"] = signature.Label,
                ["parameters"] = parameters,
            };
            if (signature.Documentation is not null)
            {
                signatureInformation["documentation"] =
                    LanguageServerMarkupContent.Create(signature.Documentation, markdown);
            }

            signatures.Add((JsonNode)signatureInformation);
        }

        return new JsonObject
        {
            ["signatures"] = signatures,
            ["activeSignature"] = help.ActiveSignature,
            ["activeParameter"] = help.ActiveParameter,
        };
    }

    private JsonNode ComputeReferencesResult(
        LanguageServerPendingRequest request,
        CancellationToken cancellationToken)
    {
        var locations = new JsonArray();
        foreach (var location in languageService.GetReferences(
                     request.DocumentUri,
                     request.Position,
                     request.IncludeDeclaration,
                     cancellationToken))
        {
            if (TryCreateDocumentUri(location.FilePath, out var uri))
            {
                locations.Add((JsonNode)new JsonObject
                {
                    ["uri"] = uri,
                    ["range"] = ToJsonRange(location.Range),
                });
            }
        }

        return locations;
    }

    private JsonNode ComputeDocumentHighlightResult(
        LanguageServerPendingRequest request,
        CancellationToken cancellationToken)
    {
        var highlights = new JsonArray();
        foreach (var highlight in languageService.GetDocumentHighlights(
                     request.DocumentUri,
                     request.Position,
                     cancellationToken))
        {
            highlights.Add((JsonNode)new JsonObject
            {
                ["range"] = ToJsonRange(highlight.Range),
                ["kind"] = (int)highlight.Kind,
            });
        }

        return highlights;
    }

    private JsonNode ComputeFormattingResult(
        LanguageServerPendingRequest request,
        CancellationToken cancellationToken)
    {
        var edits = new JsonArray();
        foreach (var edit in languageService.GetFormattingEdits(
                     request.DocumentUri,
                     request.FormattingOptions!,
                     request.FormattingRange,
                     cancellationToken))
        {
            edits.Add((JsonNode)new JsonObject
            {
                ["range"] = ToJsonRange(edit.Range),
                ["newText"] = edit.NewText,
            });
        }

        return edits;
    }

    // FormattingOptions (LSP 3.17): tabSize and insertSpaces are required; the final-newline and
    // trailing-whitespace flags are optional, and an absent flag leaves the formatter's default.
    private static LanguageFormattingOptions GetFormattingOptions(JsonElement options)
        => new(
            GetRequiredInteger(options, "tabSize"),
            options.TryGetProperty("insertSpaces", out var insertSpaces) &&
                insertSpaces.ValueKind == JsonValueKind.True)
        {
            InsertFinalNewline = GetOptionalBoolean(options, "insertFinalNewline"),
            TrimTrailingWhitespace = GetOptionalBoolean(options, "trimTrailingWhitespace"),
        };

    private static bool? GetOptionalBoolean(JsonElement element, string name)
        => element.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null,
            }
            : null;

    private JsonNode? ComputePrepareRenameResult(
        LanguageServerPendingRequest request,
        CancellationToken cancellationToken)
    {
        var target = languageService.PrepareRename(
            request.DocumentUri,
            request.Position,
            cancellationToken);
        return target is null
            ? null
            : new JsonObject
            {
                ["range"] = ToJsonRange(target.Range),
                ["placeholder"] = target.Placeholder,
            };
    }

    /// <summary>
    /// Translates a rename into a <c>WorkspaceEdit</c> keyed by document URI ([V01.01.12.07]). A
    /// refused rename is a <c>RequestFailed</c> error carrying the reason, which editors show the
    /// author, rather than an empty edit that would look like success.
    /// </summary>
    private JsonNode ComputeRenameResult(
        LanguageServerPendingRequest request,
        CancellationToken cancellationToken)
    {
        var result = languageService.GetRenameEdits(
            request.DocumentUri,
            request.Position,
            request.NewName!,
            cancellationToken);
        if (result.FailureReason is not null)
        {
            throw new LanguageServerProtocolRequestException(RequestFailedCode, result.FailureReason);
        }

        var changes = new JsonObject();
        foreach (var file in result.Changes)
        {
            if (!TryCreateDocumentUri(file.FilePath, out var uri))
            {
                throw new LanguageServerProtocolRequestException(
                    RequestFailedCode,
                    $"The rename would edit '{file.FilePath}', which has no document URI.");
            }

            var edits = new JsonArray();
            foreach (var edit in file.Edits)
            {
                edits.Add((JsonNode)new JsonObject
                {
                    ["range"] = ToJsonRange(edit.Range),
                    ["newText"] = edit.NewText,
                });
            }

            changes[uri] = edits;
        }

        return new JsonObject { ["changes"] = changes };
    }

    private JsonNode? ComputeLinkedEditingRangeResult(
        LanguageServerPendingRequest request,
        CancellationToken cancellationToken)
    {
        var linked = languageService.GetLinkedEditingRanges(
            request.DocumentUri,
            request.Position,
            cancellationToken);
        if (linked is null)
        {
            return null;
        }

        var ranges = new JsonArray();
        foreach (var range in linked.Ranges)
        {
            ranges.Add((JsonNode)ToJsonRange(range));
        }

        var result = new JsonObject { ["ranges"] = ranges };
        if (linked.WordPattern is not null)
        {
            result["wordPattern"] = linked.WordPattern;
        }

        return result;
    }

    private static bool GetIncludeDeclaration(JsonElement parameters)
        => parameters.TryGetProperty("context", out var context) &&
            context.ValueKind == JsonValueKind.Object &&
            context.TryGetProperty("includeDeclaration", out var includeDeclaration) &&
            includeDeclaration.ValueKind == JsonValueKind.True;

    private static bool TryCreateDocumentUri(string filePath, out string uri)
    {
        uri = string.Empty;
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }

        if (Uri.TryCreate(filePath, UriKind.Absolute, out var absolute))
        {
            uri = absolute.AbsoluteUri;
            return true;
        }

        return false;
    }

    private JsonNode? ComputeHoverResult(
        LanguageServerPendingRequest request,
        CancellationToken cancellationToken)
    {
        var hover = languageService.GetHover(
            request.DocumentUri,
            request.Position,
            cancellationToken);
        if (hover is null)
        {
            return null;
        }

        return new JsonObject
        {
            ["contents"] = LanguageServerMarkupContent.Create(
                hover.Markdown,
                request.ClientCapabilities.HoverSupportsMarkdown),
            ["range"] = ToJsonRange(hover.Range),
        };
    }

    private JsonNode ComputeCompletionItemResolveResult(
        LanguageServerPendingRequest request,
        CancellationToken cancellationToken)
    {
        var documentation = languageService.ResolveCompletionDocumentation(
            request.DocumentUri,
            request.CompletionLabel!,
            cancellationToken);
        var item = request.ResolveItem!;
        if (documentation is not null)
        {
            item["documentation"] = LanguageServerMarkupContent.Create(
                documentation,
                request.ClientCapabilities.CompletionDocumentationSupportsMarkdown);
        }

        return item;
    }

    private JsonArray ComputeDocumentSymbolResult(
        LanguageServerPendingRequest request,
        CancellationToken cancellationToken)
    {
        var results = new JsonArray();
        foreach (var symbol in languageService.GetDocumentSymbols(
                     request.DocumentUri,
                     cancellationToken))
        {
            if (request.ClientCapabilities.SupportsHierarchicalDocumentSymbols)
            {
                results.Add((JsonNode)ToJsonDocumentSymbol(symbol));
            }
            else
            {
                AppendSymbolInformation(symbol, request.DocumentUri, results);
            }
        }

        return results;
    }

    private JsonArray ComputeFoldingRangeResult(
        LanguageServerPendingRequest request,
        CancellationToken cancellationToken)
    {
        var results = new JsonArray();
        foreach (var foldingRange in languageService.GetFoldingRanges(
                     request.DocumentUri,
                     cancellationToken))
        {
            var json = new JsonObject
            {
                ["startLine"] = foldingRange.StartLine,
                ["endLine"] = foldingRange.EndLine,
            };
            if (foldingRange.Kind is not null)
            {
                json["kind"] = foldingRange.Kind;
            }

            results.Add((JsonNode)json);
        }

        return results;
    }

    private JsonObject ComputeSemanticTokenResult(
        LanguageServerPendingRequest request,
        CancellationToken cancellationToken)
        => LanguageServerSemanticTokens.CreateResult(
            languageService.GetClassifications(request.DocumentUri, cancellationToken));

    private JsonArray ComputeCodeActionResult(
        LanguageServerPendingRequest request,
        CancellationToken cancellationToken)
    {
        var results = new JsonArray();
        foreach (var action in languageService.GetCodeActions(
                     request.DocumentUri,
                     request.Range,
                     cancellationToken))
        {
            var diagnostics = new JsonArray();
            foreach (var diagnostic in action.Diagnostics)
            {
                diagnostics.Add((JsonNode)ToJsonDiagnostic(diagnostic));
            }

            var edits = new JsonArray();
            foreach (var edit in action.Edits)
            {
                edits.Add(
                    (JsonNode)new JsonObject
                    {
                        ["range"] = ToJsonRange(edit.Range),
                        ["newText"] = edit.NewText,
                    });
            }

            results.Add(
                (JsonNode)new JsonObject
                {
                    ["title"] = action.Title,
                    ["kind"] = action.Kind,
                    ["isPreferred"] = action.IsPreferred,
                    ["diagnostics"] = diagnostics,
                    ["edit"] = new JsonObject
                    {
                        ["changes"] = new JsonObject
                        {
                            [request.DocumentUri] = edits,
                        },
                    },
                });
        }

        return results;
    }

    private static JsonObject ToJsonDocumentSymbol(LanguageDocumentSymbol symbol)
    {
        var children = new JsonArray();
        foreach (var child in symbol.Children)
        {
            children.Add((JsonNode)ToJsonDocumentSymbol(child));
        }

        var json = new JsonObject
        {
            ["name"] = symbol.Name,
            ["kind"] = (int)symbol.Kind,
            ["range"] = ToJsonRange(symbol.Range),
            ["selectionRange"] = ToJsonRange(symbol.SelectionRange),
            ["children"] = children,
        };
        if (symbol.Detail is not null)
        {
            json["detail"] = symbol.Detail;
        }

        return json;
    }

    private static void AppendSymbolInformation(
        LanguageDocumentSymbol symbol,
        string documentUri,
        JsonArray results)
    {
        results.Add(
            (JsonNode)new JsonObject
            {
                ["name"] = symbol.Name,
                ["kind"] = (int)symbol.Kind,
                ["location"] = new JsonObject
                {
                    ["uri"] = documentUri,
                    ["range"] = ToJsonRange(symbol.Range),
                },
            });
        foreach (var child in symbol.Children)
        {
            AppendSymbolInformation(child, documentUri, results);
        }
    }

    private void ScheduleDocumentPublication(
        LanguageServerProtocolMessageWriter writer,
        string documentUri,
        CancellationToken hostCancellation)
    {
        var state = GetDocumentPublicationState(documentUri);
        var (generation, publicationCancellation) = state.Begin(hostCancellation);
        var includeClassifications =
            clientCapabilities.SupportsViuSemanticClassificationNotifications;
        var task = Task.Run(
            () => RunDocumentPublicationAsync(
                writer,
                documentUri,
                state,
                generation,
                publicationCancellation,
                includeClassifications,
                hostCancellation));
        inFlightPublications.Add(task);
    }

    private async Task RunDocumentPublicationAsync(
        LanguageServerProtocolMessageWriter writer,
        string documentUri,
        LanguageServerDocumentPublicationState state,
        long generation,
        CancellationTokenSource publicationCancellation,
        bool includeClassifications,
        CancellationToken hostCancellation)
    {
        try
        {
            await documentPublicationDelay(publicationCancellation.Token).ConfigureAwait(false);
            await state.WaitForFeatureRequestsAsync(publicationCancellation.Token)
                .ConfigureAwait(false);

            var (isCurrent, projectContextStatus) = ConfigureCurrentProjectContext(
                documentUri,
                state,
                generation,
                publicationCancellation,
                publicationCancellation.Token);
            if (!isCurrent)
            {
                return;
            }

            // This synchronous Roslyn work is intentionally reached from Task.Run, never from the
            // protocol loop. One service call captures one document and shares its semantic fork.
            var publication = languageService.GetDocumentPublication(
                documentUri,
                includeClassifications,
                publicationCancellation.Token);
            publicationCancellation.Token.ThrowIfCancellationRequested();

            await state.WriteGate.WaitAsync(publicationCancellation.Token).ConfigureAwait(false);
            try
            {
                if (!state.IsCurrent(generation, publicationCancellation))
                {
                    return;
                }

                // Output uses only the host token. Canceling a per-document source after a header
                // write must never interrupt its payload and corrupt later JSON-RPC framing.
                var statusNotification = projectContextStatus is null
                    ? null
                    : CreateProjectContextStatusNotification(projectContextStatus);
                await WriteDocumentPublicationAsync(
                        writer,
                        documentUri,
                        publication,
                        includeClassifications,
                        isClosed: false,
                        statusNotification,
                        hostCancellation)
                    .ConfigureAwait(false);
            }
            finally
            {
                state.WriteGate.Release();
            }
        }
        catch (Exception exception) when (
            exception is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // A superseding edit or host teardown omits this round. No partial publication state
            // was committed before the document write gate/current-generation check.
        }
        catch
        {
            // Publication is additive; a semantic-engine miss must not fault the protocol loop.
        }
        finally
        {
            state.Complete(generation, publicationCancellation);
            publicationCancellation.Dispose();
        }
    }

    private async ValueTask PublishSynchronizedDocumentAsync(
        LanguageServerProtocolMessageWriter writer,
        string documentUri,
        bool isClosed,
        JsonObject? statusNotification,
        CancellationToken cancellationToken)
    {
        var state = GetDocumentPublicationState(documentUri);
        await state.WriteGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var includeClassifications =
                clientCapabilities.SupportsViuSemanticClassificationNotifications;
            var publication = isClosed
                ? new LanguageDocumentPublication(
                    ClassificationSnapshot: null,
                    Diagnostics: Array.Empty<LanguageDiagnostic>())
                : languageService.GetDocumentPublication(
                    documentUri,
                    includeClassifications,
                    cancellationToken);
            await WriteDocumentPublicationAsync(
                    writer,
                    documentUri,
                    publication,
                    includeClassifications,
                    isClosed,
                    statusNotification,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            state.WriteGate.Release();
        }
    }

    private static async ValueTask WriteDocumentPublicationAsync(
        LanguageServerProtocolMessageWriter writer,
        string documentUri,
        LanguageDocumentPublication publication,
        bool includeClassifications,
        bool isClosed,
        JsonObject? statusNotification,
        CancellationToken cancellationToken)
    {
        if (includeClassifications)
        {
            await WriteNotificationAsync(
                    writer,
                    LanguageServerSemanticClassificationPublication.MethodName,
                    LanguageServerSemanticClassificationPublication.Create(
                        documentUri,
                        isClosed ? null : publication.ClassificationSnapshot,
                        isClosed),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        if (statusNotification is not null)
        {
            await WriteNotificationAsync(
                    writer,
                    "window/logMessage",
                    statusNotification,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        var diagnostics = new JsonArray();
        foreach (var diagnostic in publication.Diagnostics)
        {
            diagnostics.Add((JsonNode)ToJsonDiagnostic(diagnostic));
        }

        await WriteNotificationAsync(
                writer,
                "textDocument/publishDiagnostics",
                new JsonObject
                {
                    ["uri"] = documentUri,
                    ["diagnostics"] = diagnostics,
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    private void CancelDocumentPublication(string documentUri)
        => GetDocumentPublicationState(documentUri).CancelCurrent();

    private void CloseLanguageDocument(string documentUri)
        => GetDocumentPublicationState(documentUri).ApplyDocumentClose(
            () => languageService.CloseDocument(documentUri));

    private void CancelDocumentRequests(string documentUri)
    {
        foreach (var pendingCancellation in pendingRequestCancellations.Values)
        {
            if (string.Equals(
                    pendingCancellation.DocumentUri,
                    documentUri,
                    StringComparison.OrdinalIgnoreCase))
            {
                CancelRequest(pendingCancellation.Source);
            }
        }
    }

    private static void CancelRequest(CancellationTokenSource requestCancellation)
    {
        try
        {
            requestCancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Benign race: the request completed and disposed its source between the lookup
            // and cancellation.
        }
    }

    private void CancelAllDocumentPublications()
    {
        foreach (var state in documentPublications.Values)
        {
            state.CancelCurrent();
        }
    }

    // Loop-thread only: background tasks receive the resolved state object and never access this
    // dictionary, so no concurrent collection or lock is required.
    private LanguageServerDocumentPublicationState GetDocumentPublicationState(string documentUri)
    {
        if (!documentPublications.TryGetValue(documentUri, out var state))
        {
            state = new LanguageServerDocumentPublicationState();
            documentPublications.Add(documentUri, state);
        }

        return state;
    }

    // Loop-thread only: reads and mutates openSupportedDocuments, so a dispatched request task
    // must never call this — the open/supported evaluation happens before dispatch.
    private bool IsOpenAndSupported(string documentUri)
    {
        if (!openSupportedDocuments.Contains(documentUri))
        {
            return false;
        }

        if (ViuDocumentSupport.IsSupported(documentUri))
        {
            return true;
        }

        openSupportedDocuments.Remove(documentUri);
        CancelDocumentRequests(documentUri);
        CloseLanguageDocument(documentUri);
        return false;
    }

    private static JsonObject CreateCompletionList(JsonArray items, bool isIncomplete)
        => new()
        {
            ["isIncomplete"] = isIncomplete,
            ["items"] = items,
        };

    private static JsonObject CreateInitializeResult(LanguageServerClientCapabilities capabilities)
        => new()
        {
            ["capabilities"] = new JsonObject
            {
                ["positionEncoding"] = "utf-16",
                ["textDocumentSync"] = new JsonObject
                {
                    ["openClose"] = true,
                    ["change"] = 2,
                },
                ["completionProvider"] = new JsonObject
                {
                    ["resolveProvider"] = true,
                    // Quotes open component style-class completion at the start of a class value;
                    // the hyphen re-triggers it for the common dash-separated class-name shape.
                    ["triggerCharacters"] = new JsonArray(
                        "@",
                        "<",
                        ":",
                        ".",
                        "v",
                        " ",
                        "-",
                        "/",
                        "!",
                        "\"",
                        "'"),
                },
                ["hoverProvider"] = true,
                ["definitionProvider"] = true,
                ["documentSymbolProvider"] = true,
                ["foldingRangeProvider"] = true,
                ["semanticTokensProvider"] =
                    LanguageServerSemanticTokens.CreateProviderCapability(),
                ["codeActionProvider"] = new JsonObject
                {
                    ["codeActionKinds"] = new JsonArray("quickfix"),
                },
                // [V01.01.12.07] Parameter hints open on '(' and move on ','; ')' re-triggers so a
                // closed inner call hands the hint back to the enclosing one.
                ["signatureHelpProvider"] = new JsonObject
                {
                    ["triggerCharacters"] = new JsonArray("(", ","),
                    ["retriggerCharacters"] = new JsonArray(")"),
                },
                ["referencesProvider"] = true,
                ["documentHighlightProvider"] = true,
                ["renameProvider"] = capabilities.RenameSupportsPrepare
                    ? new JsonObject { ["prepareProvider"] = true }
                    : JsonValue.Create(true),
                ["linkedEditingRangeProvider"] = true,
                ["documentFormattingProvider"] = true,
                ["documentRangeFormattingProvider"] = true,
            },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = "Assimalign.Viu.LanguageServer",
                ["version"] = "0.2.0",
            },
        };

    // Semantic features consume host-provided project inputs, so the probes run on document open,
    // inside each debounced publication, and on the completion, hover, resolve, and semantic-token
    // request tasks ([V01.01.12.23], #259).
    private static bool IsSemanticFeatureRequest(string method)
        => method is
            "textDocument/completion" or
            "textDocument/hover" or
            "completionItem/resolve" or
            "textDocument/semanticTokens/full";

    // Catalog discovery performs an obj-tree walk only for the features that consume catalog
    // entries. Other semantic requests retain the existing project-context-only path.
    private static bool IsClassCatalogFeatureRequest(string method)
        => method is
            "textDocument/completion" or
            "textDocument/hover";

    /// <summary>
    /// Probes the document's host-provided project inputs, feeds them to the language service, and
    /// composes the <c>window/logMessage</c> payload the caller writes before its reply — or
    /// <see langword="null"/> when the status is silent or unchanged since the project's last
    /// reported state.
    /// </summary>
    private JsonObject? ConfigureProjectContext(
        string documentUri,
        CancellationToken cancellationToken = default)
    {
        if (languageService is not IScriptSemanticLanguageService scriptSemanticLanguageService)
        {
            return null;
        }

        var (context, status) = projectContextReader.Read(documentUri, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        scriptSemanticLanguageService.ConfigureProjectContext(documentUri, context);
        return CreateProjectContextStatusNotification(status);
    }

    private JsonObject? ConfigureProjectContext(
        string documentUri,
        LanguageServerDocumentPublicationState documentState,
        bool includeClassCatalogs,
        CancellationToken cancellationToken)
    {
        var scriptSemanticLanguageService = languageService as IScriptSemanticLanguageService;
        var classCatalogLanguageService = includeClassCatalogs
            ? languageService as IClassCatalogLanguageService
            : null;
        if (scriptSemanticLanguageService is null && classCatalogLanguageService is null)
        {
            return null;
        }

        var configurationGeneration = documentState.BeginFeatureConfiguration(
            scriptSemanticLanguageService is not null,
            classCatalogLanguageService is not null);

        LanguageProjectContext? context = null;
        ViuProjectContextStatus? status = null;
        if (scriptSemanticLanguageService is not null)
        {
            (context, status) = projectContextReader.Read(documentUri, cancellationToken);
        }

        var classCatalogConfiguration = classCatalogLanguageService is null
            ? null
            : classCatalogReader.Read(documentUri, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!documentState.TryApplyFeatureRequest(
                configurationGeneration.ProjectContext,
                scriptSemanticLanguageService is null
                    ? null
                    : () => scriptSemanticLanguageService.ConfigureProjectContext(
                        documentUri,
                        context),
                configurationGeneration.ClassCatalog,
                classCatalogLanguageService is null
                    ? null
                    : () => classCatalogLanguageService.ConfigureClassCatalogs(
                        documentUri,
                        classCatalogConfiguration),
                cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return status is null ? null : CreateProjectContextStatusNotification(status);
    }

    private (bool IsCurrent, ViuProjectContextStatus? Status) ConfigureCurrentProjectContext(
        string documentUri,
        LanguageServerDocumentPublicationState state,
        long generation,
        CancellationTokenSource publicationCancellation,
        CancellationToken cancellationToken)
    {
        if (languageService is not IScriptSemanticLanguageService scriptSemanticLanguageService)
        {
            return (state.IsCurrent(generation, publicationCancellation), null);
        }

        var (context, status) = projectContextReader.Read(documentUri, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var isCurrent = state.TryApplyCurrent(
            generation,
            publicationCancellation,
            () => scriptSemanticLanguageService.ConfigureProjectContext(documentUri, context));
        return (isCurrent, isCurrent ? status : null);
    }

    private JsonObject? CreateProjectContextStatusNotification(ViuProjectContextStatus status)
    {
        if (!status.TryCreateLogMessage(out var messageType, out var message) ||
            !TryRecordStatusTransition(status))
        {
            return null;
        }

        return new JsonObject
        {
            ["type"] = messageType,
            ["message"] = message,
        };
    }

    // Records a reportable status in the transition ledger: true exactly once per state-signature
    // transition per project, regardless of how many concurrent requests observe it.
    private bool TryRecordStatusTransition(ViuProjectContextStatus status)
    {
        // Every reportable status names its project; the silent NoOwningProject state never
        // reaches this method because TryCreateLogMessage already returned false for it.
        var projectFilePath = status.ProjectFilePath;
        if (projectFilePath is null)
        {
            return false;
        }

        var signature = status.StateSignature;
        while (true)
        {
            if (reportedProjectStatuses.TryGetValue(projectFilePath, out var lastSignature))
            {
                if (string.Equals(lastSignature, signature, StringComparison.Ordinal))
                {
                    return false;
                }

                if (reportedProjectStatuses.TryUpdate(projectFilePath, signature, lastSignature))
                {
                    return true;
                }
            }
            else if (reportedProjectStatuses.TryAdd(projectFilePath, signature))
            {
                return true;
            }
        }
    }

    private static (string DocumentUri, LanguagePosition Position) GetDocumentPosition(
        JsonElement parameters)
    {
        var textDocument = GetRequiredObject(parameters, "textDocument");
        var documentUri = GetRequiredString(textDocument, "uri");
        var positionElement = GetRequiredObject(parameters, "position");
        return (documentUri, GetPosition(positionElement));
    }

    private static LanguageRange GetRange(JsonElement element)
        => new(
            GetPosition(GetRequiredObject(element, "start")),
            GetPosition(GetRequiredObject(element, "end")));

    private static LanguagePosition GetPosition(JsonElement element)
        => new(
            GetRequiredInteger(element, "line"),
            GetRequiredInteger(element, "character"));

    private static JsonObject ToJsonDiagnostic(LanguageDiagnostic diagnostic)
        => new()
        {
            ["range"] = ToJsonRange(diagnostic.Range),
            ["severity"] = (int)diagnostic.Severity,
            ["code"] = diagnostic.Code,
            ["source"] = diagnostic.Source,
            ["message"] = diagnostic.Message,
        };

    private static JsonObject ToJsonRange(LanguageRange range)
        => new()
        {
            ["start"] = ToJsonPosition(range.Start),
            ["end"] = ToJsonPosition(range.End),
        };

    private static JsonObject ToJsonPosition(LanguagePosition position)
        => new()
        {
            ["line"] = position.Line,
            ["character"] = position.Character,
        };

    private static JsonElement GetRequiredObject(JsonElement parent, string propertyName)
    {
        if (parent.ValueKind != JsonValueKind.Object ||
            !parent.TryGetProperty(propertyName, out var property) ||
            property.ValueKind != JsonValueKind.Object)
        {
            throw InvalidParameters($"The '{propertyName}' object is required.");
        }

        return property;
    }

    private static JsonElement GetRequiredArray(JsonElement parent, string propertyName)
    {
        if (parent.ValueKind != JsonValueKind.Object ||
            !parent.TryGetProperty(propertyName, out var property) ||
            property.ValueKind != JsonValueKind.Array)
        {
            throw InvalidParameters($"The '{propertyName}' array is required.");
        }

        return property;
    }

    private static string GetRequiredString(JsonElement parent, string propertyName)
    {
        if (parent.ValueKind != JsonValueKind.Object ||
            !parent.TryGetProperty(propertyName, out var property) ||
            property.ValueKind != JsonValueKind.String)
        {
            throw InvalidParameters($"The '{propertyName}' string is required.");
        }

        return property.GetString()!;
    }

    private static int GetRequiredInteger(JsonElement parent, string propertyName)
    {
        if (parent.ValueKind != JsonValueKind.Object ||
            !parent.TryGetProperty(propertyName, out var property) ||
            !property.TryGetInt32(out var value))
        {
            throw InvalidParameters($"The '{propertyName}' integer is required.");
        }

        return value;
    }

    private static int? GetOptionalInteger(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out var property) ||
            property.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (property.TryGetInt32(out var value))
        {
            return value;
        }

        throw InvalidParameters($"The '{propertyName}' value must be an integer.");
    }

    private static JsonElement RequireIdentifier(bool hasIdentifier, JsonElement identifier)
    {
        if (!hasIdentifier)
        {
            throw InvalidParameters("The request identifier is required.");
        }

        return identifier;
    }

    private static JsonElement? GetOptionalIdentifier(JsonElement message)
    {
        if (message.ValueKind == JsonValueKind.Object &&
            message.TryGetProperty("id", out var identifier))
        {
            return identifier;
        }

        return null;
    }

    private static LanguageServerProtocolRequestException InvalidParameters(string message)
        => new(InvalidParametersCode, message);

    private static ValueTask WriteResultAsync(
        LanguageServerProtocolMessageWriter writer,
        JsonElement identifier,
        JsonNode? result,
        CancellationToken cancellationToken)
        => WriteResultAsync(writer, CloneElement(identifier), result, cancellationToken);

    private static async ValueTask WriteResultAsync(
        LanguageServerProtocolMessageWriter writer,
        JsonNode? identifier,
        JsonNode? result,
        CancellationToken cancellationToken)
    {
        await writer.WriteAsync(
                new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = identifier,
                    ["result"] = result,
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static ValueTask WriteErrorAsync(
        LanguageServerProtocolMessageWriter writer,
        JsonElement identifier,
        int code,
        string message,
        CancellationToken cancellationToken)
        => WriteErrorAsync(writer, CloneElement(identifier), code, message, cancellationToken);

    private static async ValueTask WriteErrorAsync(
        LanguageServerProtocolMessageWriter writer,
        JsonNode? identifier,
        int code,
        string message,
        CancellationToken cancellationToken)
    {
        await writer.WriteAsync(
                new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = identifier,
                    ["error"] = new JsonObject
                    {
                        ["code"] = code,
                        ["message"] = message,
                    },
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static async ValueTask WriteNotificationAsync(
        LanguageServerProtocolMessageWriter writer,
        string method,
        JsonObject parameters,
        CancellationToken cancellationToken)
    {
        await writer.WriteAsync(
                new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["method"] = method,
                    ["params"] = parameters,
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static JsonNode? CloneElement(JsonElement element)
        => JsonNode.Parse(element.GetRawText());
}
