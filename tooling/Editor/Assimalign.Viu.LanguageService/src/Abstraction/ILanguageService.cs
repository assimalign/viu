using System.Collections.Generic;
using System.Threading;

namespace Assimalign.Viu.LanguageService;

/// <summary>
/// Provides editor-neutral language features for open Viu single-file-component documents.
/// </summary>
/// <remarks>
/// Mutations (<see cref="OpenDocument"/>, <see cref="ChangeDocument"/>, <see cref="CloseDocument"/>)
/// apply serially in call order. Reads compute over a snapshot captured at call time, so a read that
/// runs concurrently with document synchronization may observe state newer than the moment it was
/// issued (monotonic reads) — the accepted Language Server Protocol idiom, which clients compensate
/// for with document versions and request cancellation.
/// </remarks>
public interface ILanguageService
{
    /// <summary>Opens or replaces a document in the language-service workspace.</summary>
    /// <param name="documentUri">The document URI used by the editor.</param>
    /// <param name="text">The complete document text.</param>
    /// <param name="version">The editor-supplied document version.</param>
    void OpenDocument(string documentUri, string text, int? version);

    /// <summary>Applies one or more ordered content changes to an open document.</summary>
    /// <param name="documentUri">The document URI used by the editor.</param>
    /// <param name="version">The new editor-supplied document version.</param>
    /// <param name="changes">The full-document or ranged changes, in application order.</param>
    /// <returns>
    /// <see langword="true"/> when the document was open and the changes were applied;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    bool ChangeDocument(string documentUri, int? version, IReadOnlyList<LanguageDocumentChange> changes);

    /// <summary>Closes a document and releases its cached parse result.</summary>
    /// <param name="documentUri">The document URI used by the editor.</param>
    /// <returns><see langword="true"/> when an open document was removed.</returns>
    bool CloseDocument(string documentUri);

    /// <summary>
    /// Gets authored-position parser, template, projected C#, style, and component-contract
    /// diagnostics for an open document. Generated component scaffold spans are suppressed.
    /// [V01.01.12.07.15]
    /// </summary>
    /// <param name="documentUri">The document URI used by the editor.</param>
    /// <param name="cancellationToken">
    /// The token that cancels the computation. Cancellation is cooperative; a canceled call throws
    /// <see cref="System.OperationCanceledException"/> and leaves no service state modified.
    /// </param>
    /// <returns>The current diagnostics, or an empty list when the document is not open.</returns>
    IReadOnlyList<LanguageDiagnostic> GetDiagnostics(
        string documentUri,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets semantic classifications for authored C# identifiers in an open document's script
    /// block. Generated component scaffold spans are suppressed. [V01.01.12.07.11]
    /// </summary>
    /// <param name="documentUri">The document URI used by the editor.</param>
    /// <param name="cancellationToken">
    /// The token that cancels the computation. Cancellation is cooperative; a canceled call throws
    /// <see cref="System.OperationCanceledException"/> and leaves no service state modified.
    /// </param>
    /// <returns>
    /// The classifications in authored source order, or an empty list when the document is not open
    /// or project semantics are unavailable.
    /// </returns>
    IReadOnlyList<LanguageClassification> GetClassifications(
        string documentUri,
        CancellationToken cancellationToken = default)
        => [];

    /// <summary>
    /// Gets semantic classifications and the immutable open-document identity they describe. The
    /// identity lets an asynchronous editor adapter reject stale spans without loading the language
    /// parser or Roslyn into the editor process. [V01.01.12.07.11]
    /// </summary>
    /// <param name="documentUri">The document URI used by the editor.</param>
    /// <param name="cancellationToken">
    /// The token that cancels the computation. Cancellation is cooperative; a canceled call throws
    /// <see cref="System.OperationCanceledException"/> and leaves no service state modified.
    /// </param>
    /// <returns>
    /// The atomic classification snapshot, or <see langword="null"/> when the document is not open.
    /// Implementations that do not provide semantic classification snapshots may retain this default.
    /// </returns>
    LanguageClassificationSnapshot? GetClassificationSnapshot(
        string documentUri,
        CancellationToken cancellationToken = default)
        => null;

    /// <summary>
    /// Gets the complete semantic publication for one immutable open-document snapshot. A service
    /// can share its projection and compilation work across classifications and diagnostics.
    /// Implementations retaining the default publish diagnostics only; an implementation that
    /// supplies classifications must override this member so both layers come from one snapshot
    /// rather than sequentially composing independently captured reads.
    /// [V01.01.12.07.11] [V01.01.12.07.15]
    /// </summary>
    /// <param name="documentUri">The document URI used by the editor.</param>
    /// <param name="includeSemanticClassifications">
    /// <see langword="true"/> when the host negotiated semantic-classification publication;
    /// otherwise, <see langword="false"/> so the service can skip that semantic bind.
    /// </param>
    /// <param name="cancellationToken">
    /// The token that cancels the complete publication computation. Cancellation is cooperative
    /// and leaves no partially published service state.
    /// </param>
    /// <returns>The classifications and diagnostics computed for the captured snapshot.</returns>
    LanguageDocumentPublication GetDocumentPublication(
        string documentUri,
        bool includeSemanticClassifications,
        CancellationToken cancellationToken = default)
        => new(
            ClassificationSnapshot: null,
            Diagnostics: GetDiagnostics(documentUri, cancellationToken));

    /// <summary>Gets context-sensitive completion items at a document position.</summary>
    /// <param name="documentUri">The document URI used by the editor.</param>
    /// <param name="position">The zero-based editor position.</param>
    /// <param name="cancellationToken">
    /// The token that cancels the computation. Cancellation is cooperative; a canceled call throws
    /// <see cref="System.OperationCanceledException"/> and leaves no service state modified.
    /// </param>
    /// <returns>The completion items, or an empty list when the document is not open.</returns>
    IReadOnlyList<LanguageCompletionItem> GetCompletions(
        string documentUri,
        LanguagePosition position,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets context-sensitive completion items together with the source-set truncation state.
    /// </summary>
    /// <param name="documentUri">The document URI used by the editor.</param>
    /// <param name="position">The zero-based editor position.</param>
    /// <param name="cancellationToken">
    /// The token that cancels the computation. Cancellation is cooperative; a canceled call throws
    /// <see cref="System.OperationCanceledException"/> and leaves no service state modified.
    /// </param>
    /// <returns>
    /// The bounded completion list. Implementations retaining this default are considered
    /// incomplete when they fill the shared maximum, preserving the historical host behavior.
    /// </returns>
    LanguageCompletionList GetCompletionList(
        string documentUri,
        LanguagePosition position,
        CancellationToken cancellationToken = default)
    {
        var items = GetCompletions(documentUri, position, cancellationToken);
        return new LanguageCompletionList(
            items,
            items.Count >= LanguageCompletionLimits.MaximumItems);
    }

    /// <summary>Gets documentation for the language token at a document position.</summary>
    /// <param name="documentUri">The document URI used by the editor.</param>
    /// <param name="position">The zero-based editor position.</param>
    /// <param name="cancellationToken">
    /// The token that cancels the computation. Cancellation is cooperative; a canceled call throws
    /// <see cref="System.OperationCanceledException"/> and leaves no service state modified.
    /// </param>
    /// <returns>The hover result, or <see langword="null"/> when the token is unknown.</returns>
    LanguageHover? GetHover(
        string documentUri,
        LanguagePosition position,
        CancellationToken cancellationToken = default);

    /// <summary>Gets where the symbol at a document position is declared.</summary>
    /// <param name="documentUri">The document URI used by the editor.</param>
    /// <param name="position">The zero-based editor position.</param>
    /// <param name="cancellationToken">
    /// The token that cancels the computation. Cancellation is cooperative; a canceled call throws
    /// <see cref="System.OperationCanceledException"/> and leaves no service state modified.
    /// </param>
    /// <returns>
    /// The declaring locations, or an empty list when the position names nothing declared in source.
    /// A symbol declared in more than one place — a partial type — reports each of them.
    /// </returns>
    /// <remarks>
    /// <para>
    /// Every location is an authored one. A member declared in a single-file component lives in that
    /// component's generated document as far as the compiler is concerned, and reporting that
    /// position would send the editor to a file the author cannot edit; the position is mapped back
    /// through the same <c>#line</c> map the diagnostics use, and a declaration that cannot be mapped
    /// is omitted rather than reported somewhere wrong.
    /// </para>
    /// <para>
    /// Navigation is an optional capability and defaults to reporting none, so an implementation
    /// without a compilation to resolve against is complete without it.
    /// </para>
    /// </remarks>
    IReadOnlyList<LanguageLocation> GetDefinition(
        string documentUri,
        LanguagePosition position,
        CancellationToken cancellationToken = default)
        => System.Array.Empty<LanguageLocation>();

    /// <summary>
    /// Gets the callable signatures for the argument list enclosing a position in the
    /// <c>@script</c> block or a template expression. [V01.01.12.07]
    /// </summary>
    /// <param name="documentUri">The document URI used by the editor.</param>
    /// <param name="position">The zero-based editor position.</param>
    /// <param name="cancellationToken">
    /// The token that cancels the computation. Cancellation is cooperative; a canceled call throws
    /// <see cref="System.OperationCanceledException"/> and leaves no service state modified.
    /// </param>
    /// <returns>
    /// The signatures, or <see langword="null"/> when the position is not inside a bindable argument
    /// list. Signature help needs project semantics, so it defaults to none.
    /// </returns>
    LanguageSignatureHelp? GetSignatureHelp(
        string documentUri,
        LanguagePosition position,
        CancellationToken cancellationToken = default)
        => null;

    /// <summary>
    /// Gets every authored location that names the symbol at a position, across the
    /// <c>@script</c> block, template expressions, sibling components, and plain C# files of the
    /// project. [V01.01.12.07]
    /// </summary>
    /// <param name="documentUri">The document URI used by the editor.</param>
    /// <param name="position">The zero-based editor position.</param>
    /// <param name="includeDeclaration">Whether the symbol's declarations are reported too.</param>
    /// <param name="cancellationToken">
    /// The token that cancels the computation. Cancellation is cooperative; a canceled call throws
    /// <see cref="System.OperationCanceledException"/> and leaves no service state modified.
    /// </param>
    /// <returns>
    /// The locations ordered by file and position, or an empty list when the position names nothing
    /// declared in source. Like <see cref="GetDefinition"/>, a reference that lives only in generated
    /// scaffold is omitted rather than reported somewhere the author cannot edit.
    /// </returns>
    IReadOnlyList<LanguageLocation> GetReferences(
        string documentUri,
        LanguagePosition position,
        bool includeDeclaration,
        CancellationToken cancellationToken = default)
        => System.Array.Empty<LanguageLocation>();

    /// <summary>
    /// Gets the occurrences, within the same document, of the symbol at a position — or, on a
    /// template tag name, of that element's opening and closing tag names. [V01.01.12.07]
    /// </summary>
    /// <param name="documentUri">The document URI used by the editor.</param>
    /// <param name="position">The zero-based editor position.</param>
    /// <param name="cancellationToken">
    /// The token that cancels the computation. Cancellation is cooperative; a canceled call throws
    /// <see cref="System.OperationCanceledException"/> and leaves no service state modified.
    /// </param>
    /// <returns>The highlights in document order, or an empty list when nothing applies.</returns>
    IReadOnlyList<LanguageDocumentHighlight> GetDocumentHighlights(
        string documentUri,
        LanguagePosition position,
        CancellationToken cancellationToken = default)
        => System.Array.Empty<LanguageDocumentHighlight>();

    /// <summary>
    /// Reports whether the symbol at a position can be renamed, and the authored name a rename would
    /// replace. [V01.01.12.07]
    /// </summary>
    /// <param name="documentUri">The document URI used by the editor.</param>
    /// <param name="position">The zero-based editor position.</param>
    /// <param name="cancellationToken">
    /// The token that cancels the computation. Cancellation is cooperative; a canceled call throws
    /// <see cref="System.OperationCanceledException"/> and leaves no service state modified.
    /// </param>
    /// <returns>
    /// The rename target, or <see langword="null"/> when the position names nothing the project
    /// declares in authored source.
    /// </returns>
    LanguageRenameTarget? PrepareRename(
        string documentUri,
        LanguagePosition position,
        CancellationToken cancellationToken = default)
        => null;

    /// <summary>
    /// Computes the edits that rename the symbol at a position everywhere the project names it.
    /// [V01.01.12.07]
    /// </summary>
    /// <param name="documentUri">The document URI used by the editor.</param>
    /// <param name="position">The zero-based editor position.</param>
    /// <param name="newName">The new identifier.</param>
    /// <param name="cancellationToken">
    /// The token that cancels the computation. Cancellation is cooperative; a canceled call throws
    /// <see cref="System.OperationCanceledException"/> and leaves no service state modified.
    /// </param>
    /// <returns>
    /// The edits, or a result carrying the reason the rename was refused. Computing edits never
    /// changes an open document: the editor applies them and synchronizes back.
    /// </returns>
    LanguageRenameResult GetRenameEdits(
        string documentUri,
        LanguagePosition position,
        string newName,
        CancellationToken cancellationToken = default)
        => new(System.Array.Empty<LanguageFileEdit>(), "Rename is not available for this document.");

    /// <summary>
    /// Gets the opening and closing tag-name ranges of the template element at a position, so
    /// editing one renames the other. [V01.01.12.07]
    /// </summary>
    /// <param name="documentUri">The document URI used by the editor.</param>
    /// <param name="position">The zero-based editor position.</param>
    /// <param name="cancellationToken">
    /// The token that cancels the computation. Cancellation is cooperative; a canceled call throws
    /// <see cref="System.OperationCanceledException"/> and leaves no service state modified.
    /// </param>
    /// <returns>
    /// The linked ranges, or <see langword="null"/> when the position is not on the name of an
    /// element that has both an opening and a closing tag.
    /// </returns>
    LanguageLinkedEditingRanges? GetLinkedEditingRanges(
        string documentUri,
        LanguagePosition position,
        CancellationToken cancellationToken = default)
        => null;

    /// <summary>
    /// Computes the edits that format a document, or the lines of one range of it. [V01.01.12.07]
    /// </summary>
    /// <remarks>
    /// Every returned edit changes only whitespace: removing all whitespace from the document gives the
    /// same text before and after the edits are applied. Formatting is idempotent, so formatting the
    /// result again returns no edits. A block whose markup or C# would change meaning under a
    /// whitespace edit is left as written, and a document that does not parse into its blocks returns
    /// no edits.
    /// </remarks>
    /// <param name="documentUri">The document URI used by the editor.</param>
    /// <param name="options">The editor's formatting preferences; <c>.editorconfig</c> overrides them.</param>
    /// <param name="range">
    /// The range to format, widened to whole lines, or <see langword="null"/> for the whole document.
    /// No returned edit falls outside it.
    /// </param>
    /// <param name="cancellationToken">
    /// The token that cancels the computation. Cancellation is cooperative; a canceled call throws
    /// <see cref="System.OperationCanceledException"/> and leaves no service state modified.
    /// </param>
    /// <returns>The non-overlapping edits in document order, or an empty list when nothing changes.</returns>
    IReadOnlyList<LanguageTextEdit> GetFormattingEdits(
        string documentUri,
        LanguageFormattingOptions options,
        LanguageRange? range = null,
        CancellationToken cancellationToken = default)
        => System.Array.Empty<LanguageTextEdit>();

    /// <summary>Computes the deferred documentation body for a previously returned completion item.</summary>
    /// <param name="documentUri">The document URI used by the editor.</param>
    /// <param name="completionLabel">The label of the completion item being resolved.</param>
    /// <param name="cancellationToken">
    /// The token that cancels the computation. Cancellation is cooperative; a canceled call throws
    /// <see cref="System.OperationCanceledException"/> and leaves no service state modified.
    /// </param>
    /// <returns>
    /// The Markdown documentation, or <see langword="null"/> when the label is not a resolvable
    /// candidate.
    /// </returns>
    string? ResolveCompletionDocumentation(
        string documentUri,
        string completionLabel,
        CancellationToken cancellationToken = default);

    /// <summary>Gets the hierarchical block outline for an open document.</summary>
    /// <param name="documentUri">The document URI used by the editor.</param>
    /// <param name="cancellationToken">
    /// The token that cancels the computation. Cancellation is cooperative; a canceled call throws
    /// <see cref="System.OperationCanceledException"/> and leaves no service state modified.
    /// </param>
    /// <returns>The block symbols in source order, or an empty list when the document is not open.</returns>
    IReadOnlyList<LanguageDocumentSymbol> GetDocumentSymbols(
        string documentUri,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the foldable ranges for an open document: one range per multi-line block container, plus
    /// one per multi-line element inside the template block ([V01.01.12.07.07]) — nested elements and
    /// nested <c>&lt;template&gt;</c> fragments included — plus one per multi-line C# construct inside
    /// a script block ([V01.01.12.07.10]): member and statement blocks, accessor lists, object and
    /// collection initializers, collection expressions, nested type and switch bodies, and
    /// <c>#region</c> pairs.
    /// <para>
    /// Two collapse conventions apply, one per family, because a collapsed template reads as markup and
    /// a collapsed script reads as C#. A block-container range and a template-element range end one line
    /// <em>above</em> the closing delimiter, so <c>}</c> and <c>&lt;/div&gt;</c> stay visible. A script
    /// construct's range instead starts on the line of the token before its opening delimiter and ends
    /// <em>on</em> the closing delimiter's line, so the construct collapses beside its signature with
    /// both delimiters hidden — what the C# editor does for a <c>.cs</c> file ([V01.01.12.07.10]).
    /// Ranges still nest: a construct closes strictly inside its own section.
    /// </para>
    /// A single-line construct folds nothing; neither does a self-closing element, an expression-bodied
    /// member (no delimiter pair), or a construct the parse had to recover from missing markup or
    /// missing C#.
    /// </summary>
    /// <param name="documentUri">The document URI used by the editor.</param>
    /// <param name="cancellationToken">
    /// The token that cancels the computation. Cancellation is cooperative; a canceled call throws
    /// <see cref="System.OperationCanceledException"/> and leaves no service state modified.
    /// </param>
    /// <returns>
    /// The folding ranges in document order — a container's range ahead of the ranges nested inside
    /// it — or an empty list when the document is not open. The result is not truncated: a document
    /// contributes one range per foldable construct, however many that is.
    /// </returns>
    IReadOnlyList<LanguageFoldingRange> GetFoldingRanges(
        string documentUri,
        CancellationToken cancellationToken = default);

    /// <summary>Gets quick fixes for diagnostics intersecting a range in an open document.</summary>
    /// <param name="documentUri">The document URI used by the editor.</param>
    /// <param name="range">The zero-based document range the editor is requesting actions for.</param>
    /// <param name="cancellationToken">
    /// The token that cancels the computation. Cancellation is cooperative; a canceled call throws
    /// <see cref="System.OperationCanceledException"/> and leaves no service state modified.
    /// </param>
    /// <returns>The applicable code actions, or an empty list when none apply.</returns>
    IReadOnlyList<LanguageCodeAction> GetCodeActions(
        string documentUri,
        LanguageRange range,
        CancellationToken cancellationToken = default);
}
