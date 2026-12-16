using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;

using Assimalign.Viu.Syntax;
using Assimalign.Viu.Syntax.SingleFileComponent;
using Assimalign.Viu.Compiler.SingleFileComponent;

namespace Assimalign.Viu.LanguageService;

internal sealed class ViuLanguageService :
    ILanguageService,
    IClassCatalogLanguageService,
    IScriptSemanticLanguageService
{
    private static readonly IReadOnlyDictionary<string, string> HoverDocumentation =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // Hybrid .viu container ([V01.01.06.10]): <template>/<style> are the canonical tag
            // containers, @script stays an @-block, and the legacy @template/@style containers hover
            // as migration guidance during the transition window.
            ["template"] = "**`<template>`** contains the component's template markup, compiled to a render function at build time.",
            ["@script"] = "**`@script`** contains C# members merged into the generated partial component.",
            ["style"] = "**`<style>`** contains component CSS and can be `scoped` or a CSS `module`.",
            ["@template"] = "**`@template { }`** is the legacy Viu template container. Rewrite the block as `<template>...</template>`; block options become tag attributes.",
            ["@style"] = "**`@style { }`** is the legacy Viu style container. Rewrite the block as `<style>...</style>`; block options become tag attributes such as `scoped`.",
            ["v-if"] = "**`v-if`** conditionally renders an element or component.",
            ["v-for"] = "**`v-for`** repeats an element or component for values in a source.",
            ["v-model"] = "**`v-model`** creates a two-way form value binding.",
            ["@click"] = "**`@click`** registers a click event handler. Task-returning handlers are supported.",
            ["Context"] = "**`Context`** is the generated component's `ComponentContext`.",
            ["Context.Bindings"] = "**`Context.Bindings`** exposes the contract-resolved parent invocation.",
            ["Context.Services"] = "**`Context.Services`** is the application's independent `IServiceProvider`.",
            ["Context.Lifecycle"] = "**`Context.Lifecycle`** registers lifecycle callbacks and exposes component cancellation.",
            ["Context.Scope"] = "**`Context.Scope`** owns this component's reactive effects and watches.",
            ["Context.WatchScheduler"] = "**`Context.WatchScheduler`** schedules this component's watch callbacks.",
            ["Context.Parent"] = "**`Context.Parent`** is the parent component context, or `null` at a root.",
            ["Context.Emit"] = "**`Context.Emit`** emits a declared component event to the parent.",
            ["Context.Expose"] = "**`Context.Expose`** selects the public surface returned through template references.",
            ["Context.Warn"] = "**`Context.Warn`** routes a development warning through the application.",
            ["Context.Watch"] = "**`Context.Watch`** observes a getter within this component's reactive scope.",
            // The root-level lifecycle registrations every component inherits from
            // ComponentTemplateBase ([CMP-32]). Each is a pass-through to the Context.Lifecycle form
            // above, so the two are interchangeable and may be mixed within one component.
            ["OnBeforeMount"] = "**`OnBeforeMount(callback)`** registers a callback that runs before the initial subtree is mounted — the root-level equivalent of `Context.Lifecycle.OnBeforeMount`. Specified by `[CMP-32]`.",
            ["OnMounted"] = "**`OnMounted(callback)`** registers a callback that runs after the initial subtree is mounted — the root-level equivalent of `Context.Lifecycle.OnMounted`. Specified by `[CMP-32]`.",
            ["OnBeforeUpdate"] = "**`OnBeforeUpdate(callback)`** registers a callback that runs before a later subtree is patched — the root-level equivalent of `Context.Lifecycle.OnBeforeUpdate`. Specified by `[CMP-32]`.",
            ["OnUpdated"] = "**`OnUpdated(callback)`** registers a callback that runs after a later subtree is patched — the root-level equivalent of `Context.Lifecycle.OnUpdated`. Specified by `[CMP-32]`.",
            ["OnBeforeUnmount"] = "**`OnBeforeUnmount(callback)`** registers a callback that runs before the component is unmounted — the root-level equivalent of `Context.Lifecycle.OnBeforeUnmount`. Specified by `[CMP-32]`.",
            ["OnUnmounted"] = "**`OnUnmounted(callback)`** registers a callback that runs after the component is unmounted — the root-level equivalent of `Context.Lifecycle.OnUnmounted`. Specified by `[CMP-32]`.",
            ["OnErrorCaptured"] = "**`OnErrorCaptured(callback)`** registers a callback that captures an error from a descendant, returning `false` to stop propagation — the root-level equivalent of `Context.Lifecycle.OnErrorCaptured`. Specified by `[CMP-32]`.",
            ["OnServerPrefetch"] = "**`OnServerPrefetch(callback)`** registers a task server-side rendering awaits before the component is serialized — the root-level equivalent of `Context.Lifecycle.OnServerPrefetch`. Specified by `[CMP-32]`.",
            ["OnActivated"] = "**`OnActivated(callback)`** registers a callback that runs when a cached subtree is reactivated — the root-level equivalent of `Context.Lifecycle.OnActivated`. Specified by `[CMP-32]`.",
            ["OnDeactivated"] = "**`OnDeactivated(callback)`** registers a callback that runs when a cached subtree is deactivated — the root-level equivalent of `Context.Lifecycle.OnDeactivated`. Specified by `[CMP-32]`.",
            ["Reactive"] = "**`Reactive`** is Viu's reactivity facade: references, computeds, effects, watchers, and the tracking escape hatches.",
            ["Reactive.Reference"] = "**`Reactive.Reference(value)`** creates a reactive `Reference<T>` read and written through `.Value`.",
            ["Reactive.Computed"] = "**`Reactive.Computed(getter)`** creates a lazy cached computed value.",
            ["Reactive.Watch"] = "**`Reactive.Watch`** observes a reactive source and returns a disposable `WatchHandle`.",
            ["Reactive.WatchEffect"] = "**`Reactive.WatchEffect`** runs an automatically tracked watcher.",
        };

    private readonly object synchronization = new();
    private readonly LanguageDocumentStore documents = new();
    // Reads compute outside the synchronization lock, so the reader carries its own gate.
    private readonly ScriptDeclarationReader scriptDeclarations = new();
    // The artifact-fed semantic engine ([V01.01.12.23], #259) likewise computes outside the
    // service lock under its own gate; the service only snapshots the per-document context here.
    private readonly ScriptSemanticEngine scriptSemantics = new();
    // Host snapshots are reused by reference while the discovered catalog files are unchanged.
    // Parsed sets key off that identity so every document in a project shares one load, while an
    // invalidated snapshot becomes collectible after the last document releases it.
    private readonly ConditionalWeakTable<LanguageClassCatalogConfiguration, ClassCatalogSet>
        loadedClassCatalogs = new();
    private readonly Dictionary<string, LanguageClassCatalogConfiguration>
        classCatalogConfigurations = new(StringComparer.OrdinalIgnoreCase);
    // The host-fed project context per document ([V01.01.12.23], #259), snapshotted by script
    // completion and fed to the semantic engine; a document without one keeps the syntax-only
    // answers unchanged.
    private readonly Dictionary<string, LanguageProjectContext> projectContexts =
        new(StringComparer.OrdinalIgnoreCase);
    private int standaloneDocumentProjectionBuildCount;
    private int classCatalogLoadCount;

    /// <summary>Gets all component projections built by this workspace.</summary>
    internal int ComponentProjectionBuildCount
        => scriptSemantics.ComponentProjectionBuildCount +
            Volatile.Read(ref standaloneDocumentProjectionBuildCount);

    /// <summary>Gets how many stable component-contract closures this workspace built.</summary>
    internal int ComponentContractBuildCount => scriptSemantics.ComponentContractBuildCount;

    /// <summary>Gets how many project-scoped semantic states this workspace built.</summary>
    internal int ProjectStateBuildCount => scriptSemantics.ProjectStateBuildCount;

    /// <summary>Gets how many distinct class-catalog snapshots this workspace loaded.</summary>
    internal int ClassCatalogLoadCount => Volatile.Read(ref classCatalogLoadCount);

    public void ConfigureClassCatalogs(
        string documentUri,
        LanguageClassCatalogConfiguration? configuration)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentUri);

        lock (synchronization)
        {
            if (configuration is null)
            {
                classCatalogConfigurations.Remove(documentUri);
            }
            else if (!classCatalogConfigurations.TryGetValue(
                         documentUri,
                         out var existing) ||
                     !ReferenceEquals(existing, configuration))
            {
                classCatalogConfigurations[documentUri] = configuration;
            }
        }
    }

    public void ConfigureProjectContext(
        string documentUri,
        LanguageProjectContext? context)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentUri);

        lock (synchronization)
        {
            if (context is null)
            {
                projectContexts.Remove(documentUri);
            }
            else
            {
                projectContexts[documentUri] = context;
            }
        }
    }

    public void OpenDocument(string documentUri, string text, int? version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentUri);
        ArgumentNullException.ThrowIfNull(text);

        lock (synchronization)
        {
            documents.Open(documentUri, text, version);
        }

        ScriptFormatter.WarmInBackground();
    }

    public bool ChangeDocument(
        string documentUri,
        int? version,
        IReadOnlyList<LanguageDocumentChange> changes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentUri);
        ArgumentNullException.ThrowIfNull(changes);

        lock (synchronization)
        {
            return documents.Change(documentUri, version, changes);
        }
    }

    public bool CloseDocument(string documentUri)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentUri);

        // Eviction serializes with semantic work. Keep it outside the service lock so close cannot
        // invert the service/engine lock order while a feature request holds the engine gate.
        scriptSemantics.CloseDocument(documentUri);
        lock (synchronization)
        {
            classCatalogConfigurations.Remove(documentUri);
            projectContexts.Remove(documentUri);
            return documents.Close(documentUri);
        }
    }

    public IReadOnlyList<LanguageDiagnostic> GetDiagnostics(
        string documentUri,
        CancellationToken cancellationToken = default)
        => GetDocumentPublication(
            documentUri,
            includeSemanticClassifications: false,
            cancellationToken).Diagnostics;

    public LanguageDocumentPublication GetDocumentPublication(
        string documentUri,
        bool includeSemanticClassifications,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentUri);
        cancellationToken.ThrowIfCancellationRequested();

        LanguageDocument? document;
        LanguageProjectContext? context;
        lock (synchronization)
        {
            document = documents.TryGet(documentUri, out var openDocument)
                ? openDocument
                : null;
            context = projectContexts.TryGetValue(documentUri, out var configured)
                ? configured
                : null;
        }

        if (document is null)
        {
            return new LanguageDocumentPublication(
                ClassificationSnapshot: null,
                Diagnostics: Array.Empty<LanguageDiagnostic>());
        }

        // Keep the incremental parser's recovery order and Vue-compatibility contract intact.
        // Nested compiler diagnostics are appended below instead of replacing this baseline.
        var diagnostics = document.Syntax.Errors
            .Select(ToLanguageDiagnostic)
            .ToList();
        AddVueCompatibilityDiagnostics(document.Syntax, diagnostics);

        var hasCSharpScript =
            IsCSharpScript(document.Syntax.Script) ||
            IsCSharpScript(document.Syntax.ScriptSetup);
        var hasTemplate = document.Syntax.Template is not null;
        ScriptSemanticPublication? semanticPublication = null;
        if (context is not null && (hasCSharpScript || hasTemplate))
        {
            semanticPublication = scriptSemantics.GetPublicationSemantics(
                context,
                GetDocumentFilePath(documentUri),
                document.Text,
                includeSemanticClassifications && hasCSharpScript,
                // A template's expressions are compiled C# whose binding errors belong to the author
                // exactly as the @script block's do, so a component that declares only a template
                // still reports them.
                includeDiagnostics: hasCSharpScript || hasTemplate,
                includeComponentContracts: hasTemplate,
                cancellationToken);
        }

        ComponentDeclarationCatalog? componentCatalog =
            semanticPublication?.ComponentContracts is not { } componentContracts
            ? null
            : new TemplateComponentCatalog(componentContracts).CompilerCatalog;
        var projection = semanticPublication?.Projection ??
            ProjectDocument(document, context, cancellationToken);
        diagnostics.AddRange(
            LanguageDiagnosticProvider.GetProjectionDiagnostics(
                projection,
                componentCatalog,
                cancellationToken));
        if (semanticPublication is not null)
        {
            diagnostics.AddRange(semanticPublication.Diagnostics);
        }

        var classificationSnapshot = includeSemanticClassifications
            ? new LanguageClassificationSnapshot(
                document.Version,
                LanguageTextChecksum.Compute(document.Text),
                semanticPublication?.Classifications ?? Array.Empty<LanguageClassification>())
            : null;
        return new LanguageDocumentPublication(classificationSnapshot, diagnostics);
    }

    public IReadOnlyList<LanguageClassification> GetClassifications(
        string documentUri,
        CancellationToken cancellationToken = default)
        => GetClassificationSnapshot(documentUri, cancellationToken)?.Classifications
            ?? Array.Empty<LanguageClassification>();

    public LanguageClassificationSnapshot? GetClassificationSnapshot(
        string documentUri,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentUri);
        cancellationToken.ThrowIfCancellationRequested();

        LanguageDocument? document;
        LanguageProjectContext? context;
        lock (synchronization)
        {
            document = documents.TryGet(documentUri, out var openDocument)
                ? openDocument
                : null;
            context = projectContexts.TryGetValue(documentUri, out var configured)
                ? configured
                : null;
        }

        if (document is null)
        {
            return null;
        }

        IReadOnlyList<LanguageClassification> classifications =
            context is not null &&
            (IsCSharpScript(document.Syntax.Script) ||
             IsCSharpScript(document.Syntax.ScriptSetup))
                ? scriptSemantics.GetClassifications(
                        context,
                        GetDocumentFilePath(documentUri),
                        document.Text,
                        cancellationToken)
                    ?? Array.Empty<LanguageClassification>()
                : Array.Empty<LanguageClassification>();

        return new LanguageClassificationSnapshot(
            document.Version,
            LanguageTextChecksum.Compute(document.Text),
            classifications);
    }

    public IReadOnlyList<LanguageCompletionItem> GetCompletions(
        string documentUri,
        LanguagePosition position,
        CancellationToken cancellationToken = default)
        => GetCompletionList(documentUri, position, cancellationToken).Items;

    public LanguageCompletionList GetCompletionList(
        string documentUri,
        LanguagePosition position,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentUri);
        cancellationToken.ThrowIfCancellationRequested();

        var (document, catalogs) = CaptureDocumentAndClassCatalogSnapshot(documentUri);
        if (document is null ||
            !TextCoordinateConverter.TryGetOffset(document.Text, position, out var offset))
        {
            return Complete(Array.Empty<LanguageCompletionItem>());
        }

        var block = FindBlock(document.Syntax, offset);
        var template = block as SingleFileComponentTemplateBlock;
        if (template is not null &&
            TemplateCompletionProvider.IsInsideComment(
                template.Content,
                offset - template.ContentLocation.Start.Offset))
        {
            return Complete(Array.Empty<LanguageCompletionItem>());
        }

        if (template is not null &&
            TemplateClassValueContext.TryCreate(
                template.Content,
                template.ContentLocation.Start.Offset,
                offset,
                out var classValueContext))
        {
            return StyleClassCompletionProvider.Merge(
                document.Text,
                document.Syntax,
                classValueContext,
                catalogs,
                cancellationToken);
        }

        if (template is not null)
        {
            var contextualCompletions = TemplateCompletionProvider.GetCompletions(
                document,
                template,
                offset,
                scriptDeclarations,
                scriptSemantics,
                CaptureProjectContext(documentUri),
                documentUri,
                GetDocumentFilePath(documentUri),
                cancellationToken);
            if (contextualCompletions is not null)
            {
                return Complete(contextualCompletions);
            }
        }

        if (block is SingleFileComponentStyleBlock styleBlock &&
            StyleClassCompletionProvider.IsInsideComment(
                styleBlock.Content,
                offset - styleBlock.ContentLocation.Start.Offset))
        {
            return Complete(Array.Empty<LanguageCompletionItem>());
        }

        var linePrefix = TextCoordinateConverter.GetLinePrefix(document.Text, offset);
        if (template is null)
        {
            // Block header options describe a block header, never markup inside a template block.
            // Gating on the template block keeps the recovered `@style ` header working, whose
            // block does contain the cursor.
            var headerCompletions = GetHeaderOptionCompletions(
                linePrefix,
                document.Syntax.Format);
            if (headerCompletions.Count > 0)
            {
                return Complete(headerCompletions);
            }
        }

        return Complete(
            block switch
            {
                SingleFileComponentTemplateBlock => GetTemplateCompletions(
                    document.Text,
                    offset,
                    linePrefix),
                SingleFileComponentScriptBlock scriptBlock => GetScriptCompletions(
                    documentUri,
                    document,
                    scriptBlock,
                    offset,
                    linePrefix,
                    cancellationToken),
                SingleFileComponentStyleBlock styleContent => StyleDeclarationCompletionProvider.GetCompletions(
                    document.Text,
                    document.Syntax,
                    styleContent,
                    offset),
                _ => GetRootCompletions(document.Syntax),
            });
    }

    public IReadOnlyList<LanguageLocation> GetDefinition(
        string documentUri,
        LanguagePosition position,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentUri);
        cancellationToken.ThrowIfCancellationRequested();

        var document = CaptureDocumentSnapshot(documentUri);
        var projectContext = CaptureProjectContext(documentUri);
        if (document is null ||
            projectContext is null ||
            !TextCoordinateConverter.TryGetOffset(document.Text, position, out var offset))
        {
            return Array.Empty<LanguageLocation>();
        }

        return scriptSemantics.GetDefinition(
            projectContext,
            GetDocumentFilePath(documentUri),
            document.Text,
            offset,
            cancellationToken);
    }

    public LanguageSignatureHelp? GetSignatureHelp(
        string documentUri,
        LanguagePosition position,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentUri);
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryCaptureNavigationInputs(documentUri, position, out var document, out var context, out var offset))
        {
            return null;
        }

        return scriptSemantics.GetSignatureHelp(
            context,
            GetDocumentFilePath(documentUri),
            document.Text,
            offset,
            cancellationToken);
    }

    public IReadOnlyList<LanguageLocation> GetReferences(
        string documentUri,
        LanguagePosition position,
        bool includeDeclaration,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentUri);
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryCaptureNavigationInputs(documentUri, position, out var document, out var context, out var offset))
        {
            return Array.Empty<LanguageLocation>();
        }

        return scriptSemantics.GetReferences(
            context,
            GetDocumentFilePath(documentUri),
            document.Text,
            offset,
            includeDeclaration,
            cancellationToken);
    }

    public IReadOnlyList<LanguageDocumentHighlight> GetDocumentHighlights(
        string documentUri,
        LanguagePosition position,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentUri);
        cancellationToken.ThrowIfCancellationRequested();

        // A tag name highlights its partner tag without any project semantics.
        var tags = GetLinkedEditingRanges(documentUri, position, cancellationToken);
        if (tags is not null)
        {
            return tags.Ranges
                .Select(range => new LanguageDocumentHighlight(range, LanguageDocumentHighlightKind.Text))
                .ToArray();
        }

        if (!TryCaptureNavigationInputs(documentUri, position, out var document, out var context, out var offset))
        {
            return Array.Empty<LanguageDocumentHighlight>();
        }

        return scriptSemantics.GetDocumentHighlights(
            context,
            GetDocumentFilePath(documentUri),
            document.Text,
            offset,
            cancellationToken);
    }

    public LanguageRenameTarget? PrepareRename(
        string documentUri,
        LanguagePosition position,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentUri);
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryCaptureNavigationInputs(documentUri, position, out var document, out var context, out var offset))
        {
            return null;
        }

        return scriptSemantics.PrepareRename(
            context,
            GetDocumentFilePath(documentUri),
            document.Text,
            offset,
            cancellationToken);
    }

    public LanguageRenameResult GetRenameEdits(
        string documentUri,
        LanguagePosition position,
        string newName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentUri);
        ArgumentNullException.ThrowIfNull(newName);
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryCaptureNavigationInputs(documentUri, position, out var document, out var context, out var offset))
        {
            return new LanguageRenameResult(
                Array.Empty<LanguageFileEdit>(),
                "Rename needs the project to be restored so its symbols can be resolved.");
        }

        return scriptSemantics.GetRenameEdits(
            context,
            GetDocumentFilePath(documentUri),
            document.Text,
            offset,
            newName,
            cancellationToken);
    }

    public LanguageLinkedEditingRanges? GetLinkedEditingRanges(
        string documentUri,
        LanguagePosition position,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentUri);
        cancellationToken.ThrowIfCancellationRequested();

        var document = CaptureDocumentSnapshot(documentUri);
        if (document is null ||
            !TextCoordinateConverter.TryGetOffset(document.Text, position, out var offset) ||
            FindBlock(document.Syntax, offset) is not SingleFileComponentTemplateBlock template)
        {
            return null;
        }

        var contentStart = template.ContentLocation.Start.Offset;
        if (!TemplateTagPairScanner.TryFindPair(
                template.Content,
                offset - contentStart,
                out var openingStart,
                out var closingStart,
                out var nameLength))
        {
            return null;
        }

        LanguageRange ToRange(int relativeStart)
            => new(
                TextCoordinateConverter.GetPosition(document.Text, contentStart + relativeStart),
                TextCoordinateConverter.GetPosition(document.Text, contentStart + relativeStart + nameLength));

        return new LanguageLinkedEditingRanges(
            [ToRange(openingStart), ToRange(closingStart)],
            TagNameWordPattern);
    }

    // A tag or component name as the template scanner reads one; typing a space or '>' ends the
    // linkage so the author can go on to write attributes.
    private const string TagNameWordPattern = @"[A-Za-z][A-Za-z0-9\-_:.]*";

    private bool TryCaptureNavigationInputs(
        string documentUri,
        LanguagePosition position,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out LanguageDocument? document,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out LanguageProjectContext? context,
        out int offset)
    {
        document = CaptureDocumentSnapshot(documentUri);
        context = CaptureProjectContext(documentUri);
        offset = 0;
        return document is not null &&
            context is not null &&
            TextCoordinateConverter.TryGetOffset(document.Text, position, out offset);
    }

    public IReadOnlyList<LanguageTextEdit> GetFormattingEdits(
        string documentUri,
        LanguageFormattingOptions options,
        LanguageRange? range = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentUri);
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();

        var document = CaptureDocumentSnapshot(documentUri);
        if (document is null)
        {
            return Array.Empty<LanguageTextEdit>();
        }

        var filePath = GetDocumentFilePath(documentUri);
        var settings = FormattingSettings.Resolve(filePath, document.Text, options);
        var edits = ViuDocumentFormatter.Format(document, filePath, settings, cancellationToken);
        if (edits.Count == 0)
        {
            return Array.Empty<LanguageTextEdit>();
        }

        // Range formatting widens the range to whole lines and keeps only the edits that lie inside it.
        var rangeStart = 0;
        var rangeEnd = document.Text.Length;
        if (range is { } requested)
        {
            if (!TextCoordinateConverter.TryGetOffset(document.Text, new LanguagePosition(requested.Start.Line, 0), out rangeStart) ||
                !TextCoordinateConverter.TryGetOffset(document.Text, requested.End, out rangeEnd))
            {
                return Array.Empty<LanguageTextEdit>();
            }

            var lineEnd = document.Text.IndexOf('\n', rangeEnd);
            rangeEnd = lineEnd < 0 ? document.Text.Length : lineEnd + 1;
        }

        var result = new List<LanguageTextEdit>(edits.Count);
        foreach (var edit in edits)
        {
            if (edit.Start >= rangeStart && edit.End <= rangeEnd)
            {
                result.Add(new LanguageTextEdit(
                    new LanguageRange(
                        TextCoordinateConverter.GetPosition(document.Text, edit.Start),
                        TextCoordinateConverter.GetPosition(document.Text, edit.End)),
                    edit.NewText));
            }
        }

        return result;
    }

    public string? ResolveCompletionDocumentation(
        string documentUri,
        string completionLabel,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentUri);
        ArgumentNullException.ThrowIfNull(completionLabel);

        if (completionLabel.Length == 0)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();

        // Semantic script labels resolve from the engine's cached symbols for this document's most
        // recent semantic completion ([V01.01.12.23], #259). Unknown and stale labels return no
        // documentation.
        return scriptSemantics.ResolveDocumentation(
            documentUri,
            completionLabel,
            cancellationToken);
    }

    public IReadOnlyList<LanguageDocumentSymbol> GetDocumentSymbols(
        string documentUri,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentUri);
        cancellationToken.ThrowIfCancellationRequested();

        var document = CaptureDocumentSnapshot(documentUri);
        if (document is null)
        {
            return Array.Empty<LanguageDocumentSymbol>();
        }

        var blocks = CollectBlocks(document.Syntax);
        var symbols = new List<LanguageDocumentSymbol>(blocks.Count);
        foreach (var block in blocks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            symbols.Add(
                CreateBlockSymbol(
                    document.Text,
                    block,
                    document.Syntax,
                    CreateScriptMemberSymbols(block)));
        }

        return symbols;
    }

    public IReadOnlyList<LanguageFoldingRange> GetFoldingRanges(
        string documentUri,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentUri);
        cancellationToken.ThrowIfCancellationRequested();

        var document = CaptureDocumentSnapshot(documentUri);
        if (document is null)
        {
            return Array.Empty<LanguageFoldingRange>();
        }

        var ranges = new List<LanguageFoldingRange>();
        foreach (var block in CollectBlocks(document.Syntax))
        {
            cancellationToken.ThrowIfCancellationRequested();

            // The fold stops one line short of the block end so the closing delimiter ('}' or
            // '</template>') stays visible while the block is collapsed.
            var startLine = ToLanguagePosition(block.Location.Start).Line;
            var endLine = ToLanguagePosition(block.Location.End).Line - 1;
            if (endLine > startLine)
            {
                ranges.Add(new LanguageFoldingRange(startLine, endLine));
            }

            // Element folding ([V01.01.12.07.07]) and script-interior folding ([V01.01.12.07.10]) are
            // additive: the section range above is unchanged and each multi-line construct inside the
            // block contributes a nested range, emitted right after its section so the whole result
            // stays in document order.
            if (ReferenceEquals(block, document.Syntax.Template))
            {
                ranges.AddRange(document.TemplateElementFoldingRanges);
            }
            else if (ReferenceEquals(block, document.Syntax.Script))
            {
                ranges.AddRange(document.ScriptFoldingRanges);
            }
            else if (ReferenceEquals(block, document.Syntax.ScriptSetup))
            {
                ranges.AddRange(document.ScriptSetupFoldingRanges);
            }
        }

        return ranges;
    }

    public IReadOnlyList<LanguageCodeAction> GetCodeActions(
        string documentUri,
        LanguageRange range,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentUri);
        cancellationToken.ThrowIfCancellationRequested();

        var document = CaptureDocumentSnapshot(documentUri);
        if (document is null)
        {
            return Array.Empty<LanguageCodeAction>();
        }

        // The parse is authoritative: the Vue-compatibility diagnostics are recomputed here
        // rather than trusting whatever diagnostics the client echoed into the request.
        var actions = new List<LanguageCodeAction>();
        if (document.Syntax.Format == LanguageDocumentFormat.Vue)
        {
            AddScriptLanguageCodeAction(document.Text, document.Syntax.Script, range, actions);
            AddScriptLanguageCodeAction(document.Text, document.Syntax.ScriptSetup, range, actions);
        }

        // Semantic quick fixes ([V01.01.12.07]) are recomputed from the live compilation for the
        // same reason, and need the project context the diagnostics they fix came from.
        var projectContext = CaptureProjectContext(documentUri);
        var script = document.Syntax.Script ?? document.Syntax.ScriptSetup;
        if (projectContext is not null &&
            script is not null &&
            IsCSharpScript(script))
        {
            var fixes = scriptSemantics.GetCodeFixes(
                projectContext,
                GetDocumentFilePath(documentUri),
                document.Text,
                range,
                cancellationToken);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var fix in fixes)
            {
                var action = fix.Kind == ScriptCodeFixKind.AddUsing
                    ? CreateAddUsingAction(document.Text, script, fix, fixes)
                    : CreateHandlerAction(document.Text, script, fix);
                if (action is not null && seen.Add(action.Title))
                {
                    actions.Add(action);
                }
            }
        }

        return actions;
    }

    // `using X;` after the script block's last using directive, at its indentation; before the first
    // line of content when there is none. Preferred only when exactly one namespace declares the name.
    private static LanguageCodeAction? CreateAddUsingAction(
        string documentText,
        SingleFileComponentScriptBlock script,
        ScriptCodeFix fix,
        IReadOnlyList<ScriptCodeFix> fixes)
    {
        var contentStart = script.ContentLocation.Start.Offset;
        var content = script.Content;
        int? insertAfterLineEnd = null;
        int? firstContentLineStart = null;
        var indentation = "    ";
        var lineStart = 0;
        while (lineStart < content.Length)
        {
            var lineEnd = content.IndexOf('\n', lineStart);
            if (lineEnd < 0)
            {
                lineEnd = content.Length;
            }

            var line = content.Substring(lineStart, lineEnd - lineStart).TrimEnd('\r');
            var trimmed = line.TrimStart();
            if (trimmed.Length > 0)
            {
                if (firstContentLineStart is null)
                {
                    firstContentLineStart = lineStart;
                    indentation = line.Substring(0, line.Length - trimmed.Length);
                }

                if (UsingDirectiveLine.IsMatch(trimmed))
                {
                    insertAfterLineEnd = lineEnd;
                    indentation = line.Substring(0, line.Length - trimmed.Length);
                }
                else if (!trimmed.StartsWith("//", StringComparison.Ordinal))
                {
                    break;
                }
            }

            lineStart = lineEnd + 1;
        }

        LanguageTextEdit edit;
        if (insertAfterLineEnd is { } afterOffset)
        {
            var position = TextCoordinateConverter.GetPosition(documentText, contentStart + afterOffset);
            edit = new LanguageTextEdit(
                new LanguageRange(position, position),
                "\n" + indentation + "using " + fix.Name + ";");
        }
        else if (firstContentLineStart is { } firstOffset)
        {
            var position = TextCoordinateConverter.GetPosition(documentText, contentStart + firstOffset);
            edit = new LanguageTextEdit(
                new LanguageRange(position, position),
                indentation + "using " + fix.Name + ";\n\n");
        }
        else
        {
            return null;
        }

        var candidates = fixes.Count(other =>
            other.Kind == ScriptCodeFixKind.AddUsing &&
            other.Diagnostic.Range == fix.Diagnostic.Range);
        return new LanguageCodeAction(
            "using " + fix.Name + ";",
            "quickfix",
            [fix.Diagnostic],
            [edit],
            IsPreferred: candidates == 1);
    }

    // `private void Name() { }` as the script block's last member, at its members' indentation.
    private static LanguageCodeAction? CreateHandlerAction(
        string documentText,
        SingleFileComponentScriptBlock script,
        ScriptCodeFix fix)
    {
        var contentStart = script.ContentLocation.Start.Offset;
        var content = script.Content;
        var trimmedLength = content.TrimEnd().Length;
        var indentation = "    ";
        foreach (var rawLine in content.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var trimmed = line.TrimStart();
            if (trimmed.Length > 0)
            {
                indentation = line.Substring(0, line.Length - trimmed.Length);
                break;
            }
        }

        var position = TextCoordinateConverter.GetPosition(documentText, contentStart + trimmedLength);
        var separator = trimmedLength == 0 ? string.Empty : "\n\n";
        var trailing = trimmedLength == content.Length ? "\n" : string.Empty;
        var text = separator +
            indentation + "private void " + fix.Name + "()\n" +
            indentation + "{\n" +
            indentation + "}" +
            trailing;
        return new LanguageCodeAction(
            $"Create handler '{fix.Name}'",
            "quickfix",
            [fix.Diagnostic],
            [new LanguageTextEdit(new LanguageRange(position, position), text)],
            IsPreferred: true);
    }

    private static readonly System.Text.RegularExpressions.Regex UsingDirectiveLine = new(
        @"^(global\s+)?using\s+(static\s+)?[\w.]+(\s*=\s*[\w.<>, ]+)?\s*;",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public LanguageHover? GetHover(
        string documentUri,
        LanguagePosition position,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentUri);
        cancellationToken.ThrowIfCancellationRequested();

        var (document, catalogs) = CaptureDocumentAndClassCatalogSnapshot(documentUri);
        if (document is null ||
            !TextCoordinateConverter.TryGetOffset(document.Text, position, out var offset))
        {
            return null;
        }

        var block = FindBlock(document.Syntax, offset);
        var template = block as SingleFileComponentTemplateBlock;
        if (template is not null &&
            TemplateClassValueContext.TryCreate(
                template.Content,
                template.ContentLocation.Start.Offset,
                offset,
                out var classValueContext))
        {
            var componentStyleHover = StyleClassHoverProvider.GetHover(
                document,
                classValueContext,
                cancellationToken);
            return componentStyleHover ??
                ClassCatalogHoverProvider.GetHover(
                    document,
                    classValueContext,
                    catalogs);
        }

        var projectContext = CaptureProjectContext(documentUri);

        // A C# expression inside an attribute value or interpolation is C#, and documenting it as
        // markup would answer `title="v-if"` with the v-if directive. It is bound where the compiler
        // put it — the same route the alias completion takes — so a name in a template reads exactly
        // as the same name reads in the script block. Without a compilation there is nothing to bind
        // against, and silence remains the honest answer.
        if (template is not null &&
            IsExpressionContext(document.Text, template, offset))
        {
            return projectContext is null
                ? null
                : scriptSemantics.GetTemplateExpressionHover(
                    projectContext,
                    GetDocumentFilePath(documentUri),
                    document.Text,
                    offset,
                    cancellationToken);
        }

        if (block is SingleFileComponentScriptBlock script &&
            IsCSharpScript(script) &&
            projectContext is not null)
        {
            var scriptHover = scriptSemantics.GetHover(
                projectContext,
                GetDocumentFilePath(documentUri),
                document.Text,
                offset,
                cancellationToken);
            if (scriptHover is not null)
            {
                return scriptHover;
            }
        }

        if (template is not null)
        {
            if (TemplateCompletionProvider.IsInsideComment(
                    template.Content,
                    offset - template.ContentLocation.Start.Offset))
            {
                return null;
            }

            ScriptComponentContractSnapshot? componentContractSnapshot = null;
            if (projectContext is not null)
            {
                componentContractSnapshot = scriptSemantics.GetComponentContractSnapshot(
                    projectContext,
                    GetDocumentFilePath(documentUri),
                    document.Text,
                    cancellationToken);
            }

            var projection = componentContractSnapshot?.Projection ??
                ProjectDocument(document, projectContext, cancellationToken);
            return TemplateHoverProvider.GetHover(
                document,
                projection,
                new TemplateComponentCatalog(componentContractSnapshot?.Declarations),
                offset);
        }

        var tokenRange = GetTokenRange(document.Text, offset);
        if (tokenRange.End <= tokenRange.Start)
        {
            return null;
        }

        var token = document.Text.Substring(
            tokenRange.Start,
            tokenRange.End - tokenRange.Start);
        if (!TryGetHoverDocumentation(token, out var markdown))
        {
            return null;
        }

        return new LanguageHover(
            markdown,
            new LanguageRange(
                TextCoordinateConverter.GetPosition(document.Text, tokenRange.Start),
                TextCoordinateConverter.GetPosition(document.Text, tokenRange.End)));
    }

    private SingleFileComponentProjectionResult ProjectDocument(
        LanguageDocument document,
        LanguageProjectContext? context,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref standaloneDocumentProjectionBuildCount);
        return LanguageDocumentProjection.Project(document, context, cancellationToken);
    }

    /// <summary>
    /// Captures the immutable document a read computes over. The lock is held only for the lookup;
    /// the compute runs outside it, so document synchronization is never stalled by a long feature
    /// computation.
    /// </summary>
    private LanguageDocument? CaptureDocumentSnapshot(string documentUri)
    {
        lock (synchronization)
        {
            return documents.TryGet(documentUri, out var openDocument)
                ? openDocument
                : null;
        }
    }

    /// <summary>
    /// Captures the immutable document and host configuration under one lock, then loads the
    /// catalog set outside it so JSON parsing never stalls document synchronization.
    /// </summary>
    private (LanguageDocument? Document, ClassCatalogSet Catalogs)
        CaptureDocumentAndClassCatalogSnapshot(string documentUri)
    {
        LanguageDocument? document;
        LanguageClassCatalogConfiguration? configuration;
        lock (synchronization)
        {
            document = documents.TryGet(documentUri, out var openDocument)
                ? openDocument
                : null;
            configuration = classCatalogConfigurations.TryGetValue(
                documentUri,
                out var configured)
                    ? configured
                    : null;
        }

        var catalogs = configuration is null
            ? ClassCatalogSet.Empty
            : loadedClassCatalogs.GetValue(configuration, LoadClassCatalogs);
        return (document, catalogs);
    }

    private ClassCatalogSet LoadClassCatalogs(
        LanguageClassCatalogConfiguration configuration)
    {
        Interlocked.Increment(ref classCatalogLoadCount);
        return ClassCatalogSet.Load(configuration);
    }

    private LanguageProjectContext? CaptureProjectContext(string documentUri)
    {
        lock (synchronization)
        {
            return projectContexts.TryGetValue(documentUri, out var context)
                ? context
                : null;
        }
    }

    private static LanguageCompletionList Complete(
        IReadOnlyList<LanguageCompletionItem> items)
        => new(
            items,
            items.Count >= LanguageCompletionLimits.MaximumItems);

    private static IReadOnlyList<LanguageCompletionItem> GetRootCompletions(
        LanguageDocumentSyntax syntax)
    {
        var completions = new List<LanguageCompletionItem>();
        var blockHeaders = syntax.Format == LanguageDocumentFormat.Vue
            ? ViuCompletionCatalog.VueBlockHeaders
            : ViuCompletionCatalog.BlockHeaders;
        foreach (var completion in blockHeaders)
        {
            // Both catalogs label the singleton template block "template" ([V01.01.06.10] made the
            // .viu container a tag, so the legacy "@template" label no longer exists).
            if (completion.Label == "template" &&
                syntax.Template is not null)
            {
                continue;
            }

            if ((completion.Label == "@script" || completion.Label == "script") &&
                syntax.Script is not null)
            {
                continue;
            }

            if (completion.Label == "script setup" &&
                syntax.ScriptSetup is not null)
            {
                continue;
            }

            completions.Add(completion);
        }

        return completions;
    }

    private static IReadOnlyList<LanguageCompletionItem> GetHeaderOptionCompletions(
        string linePrefix,
        LanguageDocumentFormat format)
    {
        var trimmed = linePrefix.TrimStart();

        // A completed header is followed by block content, never further options: '>' closes a tag
        // header, '{' opens an @-block. The '{'-gate applies only to @-headers — a tag header never
        // carries one — and the '>'-gate only to tag headers.
        if (trimmed.StartsWith("<", StringComparison.Ordinal))
        {
            if (trimmed.Contains('>', StringComparison.Ordinal))
            {
                return Array.Empty<LanguageCompletionItem>();
            }
        }
        else if (format == LanguageDocumentFormat.Viu &&
                 trimmed.Contains('{', StringComparison.Ordinal))
        {
            return Array.Empty<LanguageCompletionItem>();
        }

        if (format == LanguageDocumentFormat.Vue)
        {
            if (trimmed.StartsWith("<template ", StringComparison.Ordinal))
            {
                return ViuCompletionCatalog.TemplateHeaderOptions;
            }

            if (trimmed.StartsWith("<script ", StringComparison.Ordinal))
            {
                return ViuCompletionCatalog.VueScriptHeaderOptions;
            }

            if (trimmed.StartsWith("<style ", StringComparison.Ordinal))
            {
                return ViuCompletionCatalog.StyleHeaderOptions;
            }

            return Array.Empty<LanguageCompletionItem>();
        }

        // Hybrid .viu ([V01.01.06.10]): template/style options are tag attributes, @script keeps the
        // @-option grammar, and the legacy @template/@style headers keep completing during the
        // migration window (the option catalogs are valid in both grammars).
        if (trimmed.StartsWith("<template ", StringComparison.Ordinal) ||
            trimmed.StartsWith("@template ", StringComparison.Ordinal))
        {
            return ViuCompletionCatalog.TemplateHeaderOptions;
        }

        if (trimmed.StartsWith("@script ", StringComparison.Ordinal))
        {
            return ViuCompletionCatalog.ScriptHeaderOptions;
        }

        if (trimmed.StartsWith("<style ", StringComparison.Ordinal) ||
            trimmed.StartsWith("@style ", StringComparison.Ordinal))
        {
            return ViuCompletionCatalog.StyleHeaderOptions;
        }

        return Array.Empty<LanguageCompletionItem>();
    }

    private static IReadOnlyList<LanguageCompletionItem> GetTemplateCompletions(
        string documentText,
        int offset,
        string linePrefix)
    {
        var trimmed = linePrefix.TrimStart();
        if (trimmed.EndsWith('@') || LastTokenStartsWith(trimmed, "@"))
        {
            return ViuCompletionCatalog.TemplateEvents;
        }

        if (LastTokenStartsWith(trimmed, "v-"))
        {
            return ViuCompletionCatalog.TemplateDirectives;
        }

        if (trimmed.EndsWith(':') || LastTokenStartsWith(trimmed, ":"))
        {
            return ViuCompletionCatalog.TemplateBindings;
        }

        // Every position that can host a node, an expression, or a tag context is answered by
        // TemplateCompletionProvider before this runs. What is left is an attribute-name position,
        // where the attribute vocabularies are the whole answer — an element is not one of them.
        var completions = new List<LanguageCompletionItem>(
            ViuCompletionCatalog.TemplateDirectives.Count +
            ViuCompletionCatalog.TemplateEvents.Count +
            ViuCompletionCatalog.TemplateBindings.Count);
        completions.AddRange(ViuCompletionCatalog.TemplateDirectives);
        completions.AddRange(ViuCompletionCatalog.TemplateEvents);
        completions.AddRange(ViuCompletionCatalog.TemplateBindings);
        return completions;
    }

    private static bool IsExpressionContext(
        string documentText,
        SingleFileComponentTemplateBlock template,
        int offset)
    {
        if (TemplateClassTokenScanner.IsInsideAttributeValue(
                template.Content,
                offset - template.ContentLocation.Start.Offset))
        {
            return true;
        }

        // Mustache interpolations do not nest, so the nearest unmatched opener decides.
        var prefix = documentText.AsSpan(0, offset);
        return prefix.LastIndexOf("{{".AsSpan()) > prefix.LastIndexOf("}}".AsSpan());
    }

    private IReadOnlyList<LanguageCompletionItem> GetScriptCompletions(
        string documentUri,
        LanguageDocument document,
        SingleFileComponentScriptBlock script,
        int offset,
        string linePrefix,
        CancellationToken cancellationToken)
    {
        // Every completion source is gated by the position's syntactic context first: the member
        // lookup, the Viu scaffold catalog, and the keyword catalog are all illegal inside a
        // using directive's namespace-or-type name, and offering them there — the component's own
        // private field included — reads as the editor ignoring the C# grammar entirely.
        var contextKind = ScriptCompletionContext.Classify(
            script.Content,
            offset - script.ContentLocation.Start.Offset);
        if (contextKind == ScriptCompletionContextKind.Suppressed)
        {
            return Array.Empty<LanguageCompletionItem>();
        }

        var word = GetTrailingIdentifier(linePrefix);
        var semantic = GetScriptSemanticCompletions(
            documentUri,
            document,
            script,
            offset,
            word,
            contextKind,
            cancellationToken);
        if (semantic is null)
        {
            // ANY engine miss — no project context, an unmapped position, a binder failure —
            // falls through to the existing syntax-only path unchanged: the fallback is the
            // existing code, not a new one. A using directive is the one exception: without a
            // compilation the service knows no namespace, and the honest degraded answer is
            // nothing rather than the member-and-snippet list that is illegal there.
            return contextKind == ScriptCompletionContextKind.UsingDirective
                ? Array.Empty<LanguageCompletionItem>()
                : WithScriptIdentifierRange(
                    GetSyntaxOnlyScriptCompletions(linePrefix, document.Syntax), document.Text, offset, word);
        }

        // The engine already restricted a using directive's lookup to namespaces and types and
        // ordered namespaces first; appending the scaffold or keyword catalogs would put them back.
        var completions = contextKind == ScriptCompletionContextKind.UsingDirective
            ? semantic.Items
            : MergeScriptSemanticCompletions(semantic, word);
        return WithScriptIdentifierRange(completions, document.Text, offset, word);
    }

    // [V01.01.12.07.18] The suffix belongs to the current identifier, never the next dotted segment.
    // At a token's end the client's ordinary insertion behavior remains sufficient.
    private static IReadOnlyList<LanguageCompletionItem> WithScriptIdentifierRange(
        IReadOnlyList<LanguageCompletionItem> completions, string text, int offset, string prefix)
    {
        int end = offset;
        while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_'))
        {
            end++;
        }

        if (end == offset || completions.Count == 0)
        {
            return completions;
        }

        var range = new LanguageRange(
            TextCoordinateConverter.GetPosition(text, offset - prefix.Length),
            TextCoordinateConverter.GetPosition(text, end));
        return completions.Select(item => item with { EditRange = range }).ToArray();
    }

    // The semantic gate ([V01.01.12.23], #259): only an (implicitly or explicitly) C# script
    // block with a host-fed project context reaches the engine; a .vue block in another language
    // already carries VIU1206 and is never treated as C#.
    private ScriptSemanticCompletionResult? GetScriptSemanticCompletions(
        string documentUri,
        LanguageDocument document,
        SingleFileComponentScriptBlock script,
        int offset,
        string word,
        ScriptCompletionContextKind contextKind,
        CancellationToken cancellationToken)
    {
        if (script.Lang is not null &&
            !string.Equals(script.Lang, "csharp", StringComparison.Ordinal))
        {
            return null;
        }

        LanguageProjectContext? context;
        lock (synchronization)
        {
            context = projectContexts.TryGetValue(documentUri, out var configured)
                ? configured
                : null;
        }

        if (context is null)
        {
            return null;
        }

        return scriptSemantics.GetCompletions(
            context,
            documentUri,
            GetDocumentFilePath(documentUri),
            document.Text,
            offset,
            word,
            contextKind,
            cancellationToken);
    }

    // On an engine hit the semantic items REPLACE the declared-member list; the scaffold, root
    // lifecycle, and keyword catalogs still append with the existing first-wins label dedup and
    // SortText bands ("00:" semantic, "01"–"07" scaffold, "08" root lifecycle, "90" keywords).
    // After a member access only the matching Context./Reactive. member catalog appends — keywords
    // never follow a dot, exactly as the syntax-only path never offered them there.
    private static IReadOnlyList<LanguageCompletionItem> MergeScriptSemanticCompletions(
        ScriptSemanticCompletionResult semantic,
        string word)
    {
        var completions = new List<LanguageCompletionItem>(
            semantic.Items.Count +
            ViuCompletionCatalog.ScriptGeneral.Count +
            ViuCompletionCatalog.RootLifecycleRegistrations.Count +
            ViuCompletionCatalog.ScriptKeywords.Count);
        var seenLabels = new HashSet<string>(StringComparer.Ordinal);
        AppendCatalogItems(semantic.Items, completions, seenLabels);
        if (semantic.IsMemberAccess)
        {
            if (string.Equals(
                    semantic.MemberAccessTargetText,
                    "Context",
                    StringComparison.Ordinal))
            {
                AppendCatalogItems(ViuCompletionCatalog.ContextMembers, completions, seenLabels);
            }
            else if (string.Equals(
                         semantic.MemberAccessTargetText,
                         "Reactive",
                         StringComparison.Ordinal))
            {
                AppendCatalogItems(ViuCompletionCatalog.ReactiveMembers, completions, seenLabels);
            }
        }
        else
        {
            AppendCatalogItems(ViuCompletionCatalog.ScriptGeneral, completions, seenLabels);
            AppendCatalogItems(
                ViuCompletionCatalog.RootLifecycleRegistrations,
                completions,
                seenLabels);
            AppendCatalogItems(ViuCompletionCatalog.ScriptKeywords, completions, seenLabels);
        }

        if (word.Length == 0)
        {
            return completions;
        }

        var matches = completions
            .Where(
                completion => completion.Label.StartsWith(
                    word,
                    StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return matches.Length > 0 ? matches : completions;
    }

    private static string GetDocumentFilePath(string documentUri)
        => Uri.TryCreate(documentUri, UriKind.Absolute, out var uri) && uri.IsFile
            ? uri.LocalPath
            : documentUri;

    private static bool IsCSharpScript(SingleFileComponentScriptBlock? script)
        => script is not null &&
           (script.Lang is null ||
            string.Equals(script.Lang, "csharp", StringComparison.Ordinal));

    private IReadOnlyList<LanguageCompletionItem> GetSyntaxOnlyScriptCompletions(
        string linePrefix,
        LanguageDocumentSyntax syntax)
    {
        if (linePrefix.Contains("Context.", StringComparison.Ordinal))
        {
            return ViuCompletionCatalog.ContextMembers;
        }

        if (linePrefix.Contains("Reactive.", StringComparison.Ordinal))
        {
            return ViuCompletionCatalog.ReactiveMembers;
        }

        // Declared members ([V01.01.12.07.04], #261), the Viu scaffold items, and the C# keywords
        // are offered together, then filtered by the partially typed word. Returning the unfiltered
        // scaffold list answered `u` with "mounted callback" and never with `using`, which reads as
        // the editor ignoring what was typed. Ranking comes from SortText: declared "00:" orders
        // before scaffold "01"–"07", which orders before keyword "90". Deduplication is first-wins
        // by label, so an author-declared `Context`/`OnSetup` (already flagged VIU1204 by the
        // generator) shows the author's real declaration rather than a duplicate pair; keywords
        // cannot collide because a member identifier spelled as a keyword carries its `@`.
        var word = GetTrailingIdentifier(linePrefix);
        var completions = new List<LanguageCompletionItem>(
            ViuCompletionCatalog.ScriptGeneral.Count +
            ViuCompletionCatalog.RootLifecycleRegistrations.Count +
            ViuCompletionCatalog.ScriptKeywords.Count);
        var seenLabels = new HashSet<string>(StringComparer.Ordinal);

        // The union of both script blocks: a .vue file's plain and setup scripts merge into one
        // generated partial class, so a completion in either block legitimately sees both.
        AppendDeclaredMembers(syntax.Script, completions, seenLabels);
        AppendDeclaredMembers(syntax.ScriptSetup, completions, seenLabels);
        AppendCatalogItems(ViuCompletionCatalog.ScriptGeneral, completions, seenLabels);
        // The root-level lifecycle registrations ([CMP-32]) are inherited members the semantic
        // engine binds for itself; the static catalog carries them so the degraded, compilation-free
        // answer still knows the idiomatic authoring surface.
        AppendCatalogItems(
            ViuCompletionCatalog.RootLifecycleRegistrations,
            completions,
            seenLabels);
        AppendCatalogItems(ViuCompletionCatalog.ScriptKeywords, completions, seenLabels);

        if (word.Length == 0)
        {
            return completions;
        }

        var matches = completions
            .Where(
                completion => completion.Label.StartsWith(
                    word,
                    StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return matches.Length > 0 ? matches : completions;
    }

    private void AppendDeclaredMembers(
        SingleFileComponentScriptBlock? script,
        List<LanguageCompletionItem> completions,
        HashSet<string> seenLabels)
    {
        if (script is null)
        {
            return;
        }

        foreach (var member in scriptDeclarations.Read(script.Content))
        {
            if (!seenLabels.Add(member.Name))
            {
                continue;
            }

            completions.Add(new LanguageCompletionItem(
                member.Name,
                ToCompletionKind(member.Kind),
                member.Detail,
                member.DocumentationSummary ??
                    $"Declared in this file's @script block as `{member.Detail} {member.Name}`.",
                member.Name,
                IsSnippet: false,
                SortText: "00:" + member.Name));
        }
    }

    // The service-edge materialization of the shared projection's host-neutral member kind
    // ([V01.01.06.11], #258): the library deliberately names no editor enum, so each host maps at
    // its own boundary — the completion analogue of the generator's diagnostic adapter.
    private static LanguageCompletionItemKind ToCompletionKind(ScriptDeclaredMemberKind kind)
        => kind switch
        {
            ScriptDeclaredMemberKind.Property => LanguageCompletionItemKind.Property,
            ScriptDeclaredMemberKind.Method => LanguageCompletionItemKind.Method,
            _ => LanguageCompletionItemKind.Field,
        };

    private static void AppendCatalogItems(
        IReadOnlyList<LanguageCompletionItem> catalog,
        List<LanguageCompletionItem> completions,
        HashSet<string> seenLabels)
    {
        foreach (var item in catalog)
        {
            if (seenLabels.Add(item.Label))
            {
                completions.Add(item);
            }
        }
    }

    private static string GetTrailingIdentifier(string linePrefix)
    {
        var start = linePrefix.Length;
        while (start > 0 &&
               (char.IsLetterOrDigit(linePrefix[start - 1]) || linePrefix[start - 1] == '_'))
        {
            start--;
        }

        return linePrefix.Substring(start);
    }

    private static SingleFileComponentBlock? FindBlock(
        LanguageDocumentSyntax syntax,
        int offset)
    {
        if (ContainsOffset(syntax.Template, offset))
        {
            return syntax.Template;
        }

        if (ContainsOffset(syntax.Script, offset))
        {
            return syntax.Script;
        }

        if (ContainsOffset(syntax.ScriptSetup, offset))
        {
            return syntax.ScriptSetup;
        }

        foreach (var style in syntax.Styles)
        {
            if (ContainsOffset(style, offset))
            {
                return style;
            }
        }

        foreach (var customBlock in syntax.CustomBlocks)
        {
            if (ContainsOffset(customBlock, offset))
            {
                return customBlock;
            }
        }

        return null;
    }

    private static bool ContainsOffset(SingleFileComponentBlock? block, int offset)
        => block is not null &&
           offset >= block.ContentLocation.Start.Offset &&
           offset <= block.ContentLocation.End.Offset;

    private static LanguageDiagnostic ToLanguageDiagnostic(SingleFileComponentError error)
        => new(
            new LanguageRange(
                ToLanguagePosition(error.Location.Start),
                ToLanguagePosition(error.Location.End)),
            error.Severity switch
            {
                DiagnosticSeverity.Warning => LanguageDiagnosticSeverity.Warning,
                DiagnosticSeverity.Information => LanguageDiagnosticSeverity.Information,
                DiagnosticSeverity.Hidden => LanguageDiagnosticSeverity.Hint,
                _ => LanguageDiagnosticSeverity.Error,
            },
            $"VIU{error.RawCode}",
            error.Message,
            "viu");

    private static void AddVueCompatibilityDiagnostics(
        LanguageDocumentSyntax syntax,
        ICollection<LanguageDiagnostic> diagnostics)
    {
        if (syntax.Format != LanguageDocumentFormat.Vue)
        {
            return;
        }

        AddVueScriptLanguageDiagnostic(syntax.Script, diagnostics);
        AddVueScriptLanguageDiagnostic(syntax.ScriptSetup, diagnostics);
    }

    private static void AddVueScriptLanguageDiagnostic(
        SingleFileComponentScriptBlock? script,
        ICollection<LanguageDiagnostic> diagnostics)
    {
        var diagnostic = CreateVueScriptLanguageDiagnostic(script);
        if (diagnostic is not null)
        {
            diagnostics.Add(diagnostic);
        }
    }

    private static LanguageDiagnostic? CreateVueScriptLanguageDiagnostic(
        SingleFileComponentScriptBlock? script)
    {
        if (script is null ||
            string.Equals(script.Lang, "csharp", StringComparison.Ordinal))
        {
            return null;
        }

        var languageOption = FindOption(script, "lang");
        var authoredLanguage = script.Lang is null
            ? "an implicit JavaScript language"
            : $"'{script.Lang}'";
        return new LanguageDiagnostic(
            ToLanguageRange(languageOption?.Location ?? script.Location),
            LanguageDiagnosticSeverity.Error,
            "VIU1206",
            $"The .vue script uses {authoredLanguage}. Viu accepts only an explicit lang=\"csharp\" attribute and never executes JavaScript.",
            "viu");
    }

    private static void AddScriptLanguageCodeAction(
        string documentText,
        SingleFileComponentScriptBlock? script,
        LanguageRange requestRange,
        ICollection<LanguageCodeAction> actions)
    {
        var diagnostic = CreateVueScriptLanguageDiagnostic(script);
        if (diagnostic is null ||
            !RangesIntersect(diagnostic.Range, requestRange))
        {
            return;
        }

        LanguageTextEdit edit;
        var languageOption = FindOption(script!, "lang");
        if (languageOption is not null)
        {
            edit = new LanguageTextEdit(
                ToLanguageRange(languageOption.Location),
                "lang=\"csharp\"");
        }
        else
        {
            // Absent lang: insert before the header's '>'. Parser recovery can leave a malformed
            // header whose content does not start right after '>', in which case no edit is safe.
            var insertOffset = script!.ContentLocation.Start.Offset - 1;
            if (insertOffset < 0 ||
                insertOffset >= documentText.Length ||
                documentText[insertOffset] != '>')
            {
                return;
            }

            var insertPosition = TextCoordinateConverter.GetPosition(documentText, insertOffset);
            edit = new LanguageTextEdit(
                new LanguageRange(insertPosition, insertPosition),
                " lang=\"csharp\"");
        }

        actions.Add(
            new LanguageCodeAction(
                "Use lang=\"csharp\"",
                "quickfix",
                [diagnostic],
                [edit],
                IsPreferred: true));
    }

    private static IReadOnlyList<SingleFileComponentBlock> CollectBlocks(
        LanguageDocumentSyntax syntax)
    {
        var blocks = new List<SingleFileComponentBlock>();
        if (syntax.Template is not null)
        {
            blocks.Add(syntax.Template);
        }

        if (syntax.Script is not null)
        {
            blocks.Add(syntax.Script);
        }

        if (syntax.ScriptSetup is not null)
        {
            blocks.Add(syntax.ScriptSetup);
        }

        foreach (var style in syntax.Styles)
        {
            blocks.Add(style);
        }

        foreach (var customBlock in syntax.CustomBlocks)
        {
            blocks.Add(customBlock);
        }

        blocks.Sort(
            (left, right) =>
                left.Location.Start.Offset.CompareTo(right.Location.Start.Offset));
        return blocks;
    }

    private static LanguageDocumentSymbol CreateBlockSymbol(
        string documentText,
        SingleFileComponentBlock block,
        LanguageDocumentSyntax syntax,
        IReadOnlyList<LanguageDocumentSymbol> children)
    {
        // The hybrid container ([V01.01.06.10]) mixes tag blocks and @-blocks in one document, so
        // the authored container decides the symbol name: the block starts at '<' for a tag and at
        // '@' for an @-block.
        var startOffset = block.Location.Start.Offset;
        var isTagContainer =
            startOffset < documentText.Length &&
            documentText[startOffset] == '<';
        var isSetupScript = ReferenceEquals(block, syntax.ScriptSetup);
        var name = isTagContainer
            ? isSetupScript ? $"<{block.Name} setup>" : $"<{block.Name}>"
            : $"@{block.Name}";

        var start = ToLanguagePosition(block.Location.Start);
        // The selection is the header name token: '@name' for an @-block, 'name' after '<' for a
        // tag. The Language Server Protocol requires the selection to sit inside the full range.
        var selectionStart = isTagContainer
            ? start with { Character = start.Character + 1 }
            : start;
        var selectionLength = isTagContainer
            ? block.Name.Length
            : block.Name.Length + 1;
        var selectionRange = new LanguageRange(
            selectionStart,
            selectionStart with { Character = selectionStart.Character + selectionLength });

        return new LanguageDocumentSymbol(
            name,
            CreateBlockDetail(block, includeSetupOption: !isSetupScript),
            block.Kind == SingleFileComponentBlockKind.Script
                ? LanguageSymbolKind.Class
                : LanguageSymbolKind.Module,
            ToLanguageRange(block.Location),
            selectionRange,
            children);
    }

    private IReadOnlyList<LanguageDocumentSymbol> CreateScriptMemberSymbols(
        SingleFileComponentBlock block)
    {
        // Only a C# script block contributes member children: .viu @script is implicitly C#, and a
        // .vue script participates only with an explicit lang="csharp" (anything else already carries
        // the VIU1206 diagnostic and is never parsed as C#).
        if (block is not SingleFileComponentScriptBlock script ||
            (script.Lang is not null &&
             !string.Equals(script.Lang, "csharp", StringComparison.Ordinal)))
        {
            return Array.Empty<LanguageDocumentSymbol>();
        }

        var members = scriptDeclarations.Read(script.Content);
        if (members.Count == 0)
        {
            return Array.Empty<LanguageDocumentSymbol>();
        }

        var contentStart = script.ContentLocation.Start;
        var symbols = new List<LanguageDocumentSymbol>(members.Count);
        foreach (var member in members)
        {
            symbols.Add(
                new LanguageDocumentSymbol(
                    member.Name,
                    member.Detail,
                    ToSymbolKind(member.Kind),
                    ComposeScriptRange(contentStart, member.MemberLocation),
                    ComposeScriptRange(contentStart, member.IdentifierLocation),
                    Array.Empty<LanguageDocumentSymbol>()));
        }

        return symbols;
    }

    private static LanguageRange ComposeScriptRange(
        Position blockContentStart,
        SourceLocation relative)
        => new(
            ComposeScriptPosition(blockContentStart, relative.Start),
            ComposeScriptPosition(blockContentStart, relative.End));

    private static LanguagePosition ComposeScriptPosition(
        Position blockContentStart,
        Position relative)
    {
        // The same block-to-file arithmetic the emitted #line map uses
        // (SingleFileComponentDiagnostics.ComposeToFilePosition), so outline positions and build
        // positions cannot disagree ([V01.01.06.11]).
        var (line, column) = SingleFileComponentDiagnostics.ComposeToFilePosition(
            blockContentStart,
            relative);
        return new LanguagePosition(line - 1, column - 1);
    }

    private static LanguageSymbolKind ToSymbolKind(ScriptDeclaredMemberKind kind)
        => kind switch
        {
            ScriptDeclaredMemberKind.Field => LanguageSymbolKind.Field,
            ScriptDeclaredMemberKind.Property => LanguageSymbolKind.Property,
            _ => LanguageSymbolKind.Method,
        };

    private static string? CreateBlockDetail(
        SingleFileComponentBlock block,
        bool includeSetupOption)
    {
        var parts = new List<string>(block.Options.Count);
        foreach (var option in block.Options)
        {
            // A setup script folds the 'setup' flag into the symbol name; repeating it in the
            // detail would read as a duplicate option.
            if (!includeSetupOption &&
                option.Value is null &&
                string.Equals(option.Name, "setup", StringComparison.Ordinal))
            {
                continue;
            }

            parts.Add(
                option.Value is null
                    ? option.Name
                    : $"{option.Name}=\"{option.Value}\"");
        }

        return parts.Count == 0 ? null : string.Join(' ', parts);
    }

    private static bool RangesIntersect(LanguageRange left, LanguageRange right)
        => ComparePositions(left.Start, right.End) <= 0 &&
           ComparePositions(right.Start, left.End) <= 0;

    private static int ComparePositions(LanguagePosition left, LanguagePosition right)
        => left.Line != right.Line
            ? left.Line.CompareTo(right.Line)
            : left.Character.CompareTo(right.Character);

    private static SingleFileComponentBlockOption? FindOption(
        SingleFileComponentBlock block,
        string name)
    {
        foreach (var option in block.Options)
        {
            if (string.Equals(option.Name, name, StringComparison.Ordinal))
            {
                return option;
            }
        }

        return null;
    }

    private static LanguageRange ToLanguageRange(SourceLocation location)
        => new(
            ToLanguagePosition(location.Start),
            ToLanguagePosition(location.End));

    private static LanguagePosition ToLanguagePosition(Position position)
        => new(
            Math.Max(position.Line - 1, 0),
            Math.Max(position.Column - 1, 0));

    private static bool LastTokenStartsWith(string text, string prefix)
    {
        var lastWhitespace = text.LastIndexOfAny([' ', '\t', '\r', '\n', '<']);
        var tokenStart = lastWhitespace + 1;
        return text.AsSpan(tokenStart).StartsWith(prefix, StringComparison.Ordinal);
    }

    private static (int Start, int End) GetTokenRange(string text, int offset)
    {
        if (offset == text.Length && offset > 0)
        {
            offset--;
        }
        else if (offset < text.Length &&
                 !IsTokenCharacter(text[offset]) &&
                 offset > 0 &&
                 IsTokenCharacter(text[offset - 1]))
        {
            offset--;
        }

        if (offset < 0 || offset >= text.Length || !IsTokenCharacter(text[offset]))
        {
            return (offset, offset);
        }

        var start = offset;
        while (start > 0 && IsTokenCharacter(text[start - 1]))
        {
            start--;
        }

        var end = offset + 1;
        while (end < text.Length && IsTokenCharacter(text[end]))
        {
            end++;
        }

        return (start, end);
    }

    private static bool IsTokenCharacter(char character)
        => char.IsLetterOrDigit(character) ||
           character is '_' or '-' or '.' or '@';

    private static bool TryGetHoverDocumentation(string token, out string markdown)
    {
        var candidate = token;
        while (candidate.Length > 0)
        {
            if (HoverDocumentation.TryGetValue(candidate, out markdown!))
            {
                return true;
            }

            var lastDot = candidate.LastIndexOf('.');
            if (lastDot < 0)
            {
                break;
            }

            candidate = candidate.Substring(0, lastDot);
        }

        markdown = string.Empty;
        return false;
    }
}
