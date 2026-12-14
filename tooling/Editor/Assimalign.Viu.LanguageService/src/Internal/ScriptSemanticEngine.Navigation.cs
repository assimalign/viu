using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Assimalign.Viu.LanguageService;

/// <summary>
/// Signature help, find references, document highlights, and rename over the same artifact-fed
/// compilation that answers completion, hover, and definition ([V01.01.12.07]). Every answer is
/// bound in the generated document and reported in authored coordinates through the
/// <c>#line</c> map; an occurrence the map cannot carry back is omitted rather than misplaced.
/// Still no workspace: references are found by walking the compilation's own trees and binding each
/// identifier that spells the symbol's name, which is what <c>SymbolFinder</c> does underneath
/// without the Features assemblies.
/// </summary>
internal sealed partial class ScriptSemanticEngine
{
    // The signature label format: return type, name, type parameters. Parameters are appended
    // one by one so each one's offset inside the label is known exactly.
    private static readonly SymbolDisplayFormat SignatureNameFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameOnly,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        memberOptions: SymbolDisplayMemberOptions.IncludeType |
            SymbolDisplayMemberOptions.IncludeContainingType,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers |
            SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    private static readonly SymbolDisplayFormat SignatureParameterFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameOnly,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType |
            SymbolDisplayParameterOptions.IncludeName |
            SymbolDisplayParameterOptions.IncludeParamsRefOut |
            SymbolDisplayParameterOptions.IncludeDefaultValue,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers |
            SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    /// <summary>Gets signature help for the argument list enclosing one authored position.</summary>
    internal LanguageSignatureHelp? GetSignatureHelp(
        LanguageProjectContext context,
        string documentFilePath,
        string documentText,
        int documentOffset,
        CancellationToken cancellationToken)
        => RunGated(
            () => GetSignatureHelpCore(
                context,
                documentFilePath,
                documentText,
                documentOffset,
                cancellationToken),
            null,
            cancellationToken);

    /// <summary>Gets every authored location naming the symbol at one authored position.</summary>
    internal IReadOnlyList<LanguageLocation> GetReferences(
        LanguageProjectContext context,
        string documentFilePath,
        string documentText,
        int documentOffset,
        bool includeDeclaration,
        CancellationToken cancellationToken)
        => RunGated(
            () =>
            {
                var request = CreateLiveDocumentRequest(
                    context,
                    documentFilePath,
                    documentText,
                    cancellationToken);
                var target = ResolveNavigationSymbol(request, documentOffset, cancellationToken);
                if (target is null)
                {
                    return (IReadOnlyList<LanguageLocation>)Array.Empty<LanguageLocation>();
                }

                return FindReferences(request, target.Value.Symbol, documentText, cancellationToken)
                    .Where(reference => includeDeclaration || !reference.IsDeclaration)
                    .Select(reference => reference.Location)
                    .ToArray();
            },
            Array.Empty<LanguageLocation>(),
            cancellationToken);

    /// <summary>Gets the same-document occurrences of the symbol at one authored position.</summary>
    internal IReadOnlyList<LanguageDocumentHighlight> GetDocumentHighlights(
        LanguageProjectContext context,
        string documentFilePath,
        string documentText,
        int documentOffset,
        CancellationToken cancellationToken)
        => RunGated(
            () =>
            {
                var request = CreateLiveDocumentRequest(
                    context,
                    documentFilePath,
                    documentText,
                    cancellationToken);
                var target = ResolveNavigationSymbol(request, documentOffset, cancellationToken);
                if (target is null)
                {
                    return (IReadOnlyList<LanguageDocumentHighlight>)Array.Empty<LanguageDocumentHighlight>();
                }

                return FindReferences(request, target.Value.Symbol, documentText, cancellationToken)
                    .Where(reference => string.Equals(
                        reference.Location.FilePath,
                        documentFilePath,
                        StringComparison.OrdinalIgnoreCase))
                    .Select(reference => new LanguageDocumentHighlight(
                        reference.Location.Range,
                        reference.IsDeclaration
                            ? LanguageDocumentHighlightKind.Write
                            : LanguageDocumentHighlightKind.Read))
                    .ToArray();
            },
            Array.Empty<LanguageDocumentHighlight>(),
            cancellationToken);

    /// <summary>Reports the authored name a rename at one position would replace.</summary>
    internal LanguageRenameTarget? PrepareRename(
        LanguageProjectContext context,
        string documentFilePath,
        string documentText,
        int documentOffset,
        CancellationToken cancellationToken)
        => RunGated(
            () =>
            {
                var request = CreateLiveDocumentRequest(
                    context,
                    documentFilePath,
                    documentText,
                    cancellationToken);
                var target = ResolveNavigationSymbol(request, documentOffset, cancellationToken);
                if (target is null ||
                    GetRenameRefusal(request, target.Value.Symbol, documentText, cancellationToken) is not null)
                {
                    return null;
                }

                return new LanguageRenameTarget(target.Value.AuthoredRange, target.Value.Symbol.Name);
            },
            null,
            cancellationToken);

    /// <summary>Computes the edits renaming the symbol at one authored position.</summary>
    internal LanguageRenameResult GetRenameEdits(
        LanguageProjectContext context,
        string documentFilePath,
        string documentText,
        int documentOffset,
        string newName,
        CancellationToken cancellationToken)
        => RunGated(
            () => GetRenameEditsCore(
                context,
                documentFilePath,
                documentText,
                documentOffset,
                newName,
                cancellationToken),
            new LanguageRenameResult(
                Array.Empty<LanguageFileEdit>(),
                "The symbol could not be resolved for rename."),
            cancellationToken);

    private T RunGated<T>(Func<T> compute, T fallback, CancellationToken cancellationToken)
    {
        try
        {
            gate.Wait(cancellationToken);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                return compute();
            }
            finally
            {
                gate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Navigation features are additive: a projection or binding failure answers with the
            // feature's empty result rather than failing the request.
            return fallback;
        }
    }

    private LanguageSignatureHelp? GetSignatureHelpCore(
        LanguageProjectContext context,
        string documentFilePath,
        string documentText,
        int documentOffset,
        CancellationToken cancellationToken)
    {
        var request = CreateLiveDocumentRequest(
            context,
            documentFilePath,
            documentText,
            cancellationToken);
        // A template expression maps verbatim only from its root up to the next rewritten name: in
        // `Format(Count)` the compiler rewrites `Count` to a component access, so a caret on it has no
        // image. The nearest earlier authored offset that does map still lies inside the same argument
        // list, and the top-level commas between it and the caret are counted from the authored text.
        var mappedOffset = documentOffset;
        int position;
        while (!TryMapAuthoredOffset(request, mappedOffset, out position))
        {
            if (mappedOffset == 0 ||
                documentOffset - mappedOffset >= MaximumSignatureBacktrack ||
                documentText[mappedOffset - 1] == '\n')
            {
                return null;
            }

            mappedOffset--;
        }

        var authoredCommas = CountTopLevelCommas(documentText, mappedOffset, documentOffset);
        var token = request.Root.FindToken(Math.Max(position - 1, 0));
        for (var node = token.Parent; node is not null; node = node.Parent)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (node is StatementSyntax or MemberDeclarationSyntax)
            {
                break;
            }

            if (!TryGetArgumentList(node, out var open, out var close, out var separators) ||
                position <= open.SpanStart ||
                (!close.IsMissing && position > close.SpanStart))
            {
                continue;
            }

            var candidates = GetSignatureCandidates(request.SemanticModel, node.Parent!, cancellationToken);
            if (candidates.Count == 0)
            {
                continue;
            }

            var activeParameter = authoredCommas + separators.Count(separator =>
                !separator.IsMissing && separator.SpanStart < position);
            var chosen = request.SemanticModel.GetSymbolInfo(node.Parent!, cancellationToken).Symbol;
            var activeSignature = -1;
            for (var index = 0; index < candidates.Count; index++)
            {
                if (chosen is not null &&
                    SymbolEqualityComparer.Default.Equals(
                        candidates[index].OriginalDefinition,
                        chosen.OriginalDefinition))
                {
                    activeSignature = index;
                    break;
                }
            }

            if (activeSignature < 0)
            {
                activeSignature = Math.Max(
                    0,
                    candidates.FindIndex(candidate =>
                        candidate.Parameters.Length > activeParameter ||
                        candidate.Parameters.LastOrDefault()?.IsParams == true));
            }

            var signatures = candidates
                .Select(candidate => CreateSignature(
                    candidate,
                    request.SemanticModel,
                    position,
                    cancellationToken))
                .ToArray();
            return new LanguageSignatureHelp(signatures, activeSignature, activeParameter);
        }

        return null;
    }

    // How far back on one line signature help looks for a mappable offset inside a template expression.
    private const int MaximumSignatureBacktrack = 256;

    private const string ComponentsNamespace = "Assimalign.Viu.Components";
    private const string ParameterAttributeName = "ParameterAttribute";
    private const string EventAttributeName = "EventAttribute";

    // Commas between two authored offsets that are not nested inside a deeper bracket pair. A closing
    // bracket with no opener in the range means the range left the argument list, so nothing counts.
    private static int CountTopLevelCommas(string text, int start, int end)
    {
        var depth = 0;
        var commas = 0;
        var quote = '\0';
        for (var index = start; index < end; index++)
        {
            var character = text[index];
            if (quote != '\0')
            {
                if (character == quote && text[index - 1] != '\\')
                {
                    quote = '\0';
                }

                continue;
            }

            switch (character)
            {
                case '"' or '\'':
                    quote = character;
                    break;
                case '(' or '[' or '{':
                    depth++;
                    break;
                case ')' or ']' or '}':
                    depth--;
                    if (depth < 0)
                    {
                        return 0;
                    }

                    break;
                case ',' when depth == 0:
                    commas++;
                    break;
            }
        }

        return commas;
    }

    private static bool TryGetArgumentList(
        SyntaxNode node,
        out SyntaxToken open,
        out SyntaxToken close,
        out IReadOnlyList<SyntaxToken> separators)
    {
        switch (node)
        {
            case ArgumentListSyntax argumentList
                when argumentList.Parent is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax:
                open = argumentList.OpenParenToken;
                close = argumentList.CloseParenToken;
                separators = argumentList.Arguments.GetSeparators().ToArray();
                return true;
            case AttributeArgumentListSyntax attributeArguments:
                open = attributeArguments.OpenParenToken;
                close = attributeArguments.CloseParenToken;
                separators = attributeArguments.Arguments.GetSeparators().ToArray();
                return true;
            default:
                open = default;
                close = default;
                separators = Array.Empty<SyntaxToken>();
                return false;
        }
    }

    private static List<IMethodSymbol> GetSignatureCandidates(
        SemanticModel semanticModel,
        SyntaxNode call,
        CancellationToken cancellationToken)
    {
        IEnumerable<ISymbol> members = call switch
        {
            InvocationExpressionSyntax invocation =>
                semanticModel.GetMemberGroup(invocation.Expression, cancellationToken),
            ObjectCreationExpressionSyntax creation =>
                semanticModel.GetTypeInfo(creation, cancellationToken).Type is INamedTypeSymbol created
                    ? created.InstanceConstructors
                    : [],
            ImplicitObjectCreationExpressionSyntax creation =>
                semanticModel.GetTypeInfo(creation, cancellationToken).Type is INamedTypeSymbol created
                    ? created.InstanceConstructors
                    : [],
            AttributeSyntax attribute =>
                semanticModel.GetTypeInfo(attribute, cancellationToken).Type is INamedTypeSymbol created
                    ? created.InstanceConstructors
                    : [],
            _ => [],
        };

        var position = call.SpanStart;
        return members
            .OfType<IMethodSymbol>()
            .Where(method => !method.IsImplicitlyDeclared || method.Parameters.Length > 0 ||
                method.MethodKind == MethodKind.Constructor)
            .Where(method => semanticModel.IsAccessible(position, method))
            .Distinct<IMethodSymbol>(SymbolEqualityComparer.Default)
            .OrderBy(method => method.Parameters.Length)
            .ToList();
    }

    private static LanguageSignature CreateSignature(
        IMethodSymbol method,
        SemanticModel semanticModel,
        int position,
        CancellationToken cancellationToken)
    {
        // A reduced extension displays as it is called — without its receiver parameter — which is
        // the shape the author is typing arguments into.
        var display = method;
        var label = new StringBuilder();
        if (display.MethodKind == MethodKind.Constructor)
        {
            label.Append(display.ContainingType.ToMinimalDisplayString(
                semanticModel,
                position,
                SignatureNameFormat));
        }
        else
        {
            label
                .Append(display.ReturnType.ToMinimalDisplayString(semanticModel, position, SignatureNameFormat))
                .Append(' ')
                .Append(display.Name);
            if (display.TypeParameters.Length > 0)
            {
                label.Append('<')
                    .Append(string.Join(", ", display.TypeArguments.Select(argument =>
                        argument.ToMinimalDisplayString(semanticModel, position, SignatureNameFormat))))
                    .Append('>');
            }
        }

        label.Append('(');
        string? documentationXml = null;
        try
        {
            documentationXml = display.OriginalDefinition.GetDocumentationCommentXml(
                preferredCulture: CultureInfo.InvariantCulture,
                expandIncludes: false,
                cancellationToken: cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // A malformed documentation payload degrades to the bare signature.
        }

        var parameters = new List<LanguageSignatureParameter>(display.Parameters.Length);
        for (var index = 0; index < display.Parameters.Length; index++)
        {
            if (index > 0)
            {
                label.Append(", ");
            }

            var parameter = display.Parameters[index];
            var parameterText = parameter.ToMinimalDisplayString(
                semanticModel,
                position,
                SignatureParameterFormat);
            parameters.Add(new LanguageSignatureParameter(
                parameterText,
                label.Length,
                ExtractParameterDocumentation(documentationXml, parameter.Name)));
            label.Append(parameterText);
        }

        label.Append(')');
        return new LanguageSignature(
            label.ToString(),
            ExtractDocumentationSummary(documentationXml),
            parameters);
    }

    // The text of `<param name="x">…</param>`, inline tags dropped and whitespace collapsed exactly
    // as the summary extraction does.
    private static string? ExtractParameterDocumentation(string? documentationXml, string parameterName)
    {
        if (string.IsNullOrEmpty(documentationXml))
        {
            return null;
        }

        var opening = "<param name=\"" + parameterName + "\">";
        var start = documentationXml!.IndexOf(opening, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        start += opening.Length;
        var end = documentationXml.IndexOf("</param>", start, StringComparison.Ordinal);
        if (end < 0)
        {
            return null;
        }

        return ExtractDocumentationSummary(
            "<summary>" + documentationXml.Substring(start, end - start) + "</summary>");
    }

    /// <summary>Maps an authored offset into the generated document: script block first, then template expressions.</summary>
    private static bool TryMapAuthoredOffset(
        LiveDocumentRequest request,
        int documentOffset,
        out int generatedPosition)
    {
        if (!request.Mapper.TryMapFileOffsetToGenerated(documentOffset, out generatedPosition) &&
            !request.Mapper.TryMapTemplateExpressionOffsetToGenerated(documentOffset, out generatedPosition))
        {
            return false;
        }

        return generatedPosition < request.Root.FullSpan.End;
    }

    /// <summary>
    /// Resolves the symbol a navigation request names, normalized to the definition every occurrence
    /// binds to: an alias to its target, a reduced extension to its declaration, a constructor to the
    /// type it constructs, and a constructed generic to its original definition.
    /// </summary>
    private static (ISymbol Symbol, LanguageRange AuthoredRange)? ResolveNavigationSymbol(
        LiveDocumentRequest request,
        int documentOffset,
        CancellationToken cancellationToken)
    {
        if (!TryMapAuthoredOffset(request, documentOffset, out var generatedPosition))
        {
            return null;
        }

        var token = request.Root.FindToken(generatedPosition);
        if (!token.Span.Contains(generatedPosition) &&
            generatedPosition > 0 &&
            request.Root.FindToken(generatedPosition - 1) is { } previous &&
            previous.Span.End == generatedPosition)
        {
            // A caret just past the last character still names the identifier it ends.
            token = previous;
        }

        if (!token.IsKind(SyntaxKind.IdentifierToken) || token.Span.Length == 0)
        {
            return null;
        }

        var symbol = ResolveHoverSymbol(request.SemanticModel, token, cancellationToken);
        if (symbol is null)
        {
            return null;
        }

        symbol = NormalizeNavigationSymbol(symbol);
        var documentText = request.Mapper.FileText;
        LanguageRange authoredRange;
        if (request.Mapper.TryMapGeneratedSpanToFile(
                token.Span.Start,
                token.Span.Length,
                out var fileStart,
                out var fileLength) ||
            request.Mapper.TryMapRenderExpressionSpanToFile(
                token.Span.Start,
                token.Span.Length,
                out fileStart,
                out fileLength))
        {
            authoredRange = new LanguageRange(
                TextCoordinateConverter.GetPosition(documentText, fileStart),
                TextCoordinateConverter.GetPosition(documentText, fileStart + fileLength));
        }
        else
        {
            return null;
        }

        return (symbol, authoredRange);
    }

    private static ISymbol NormalizeNavigationSymbol(ISymbol symbol)
    {
        if (symbol is IAliasSymbol alias)
        {
            symbol = alias.Target;
        }

        if (symbol is IMethodSymbol { ReducedFrom: { } reducedFrom })
        {
            symbol = reducedFrom;
        }

        if (symbol is IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor or MethodKind.Destructor } constructor)
        {
            symbol = constructor.ContainingType;
        }

        return symbol.OriginalDefinition;
    }

    private static IReadOnlyList<ReferenceOccurrence> FindReferences(
        LiveDocumentRequest request,
        ISymbol target,
        string documentText,
        CancellationToken cancellationToken)
    {
        var name = target.Name;
        if (name.Length == 0)
        {
            return Array.Empty<ReferenceOccurrence>();
        }

        var declarationSpans = new HashSet<(SyntaxTree Tree, int Start)>();
        foreach (var location in target.Locations)
        {
            if (location.IsInSource && location.SourceTree is not null)
            {
                declarationSpans.Add((location.SourceTree, location.SourceSpan.Start));
            }
        }

        var seen = new HashSet<(string FilePath, LanguageRange Range)>();
        var occurrences = new List<ReferenceOccurrence>();
        foreach (var tree in request.Compilation.SyntaxTrees)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryGetOccurrenceMapper(request, tree, documentText, out var mapper))
            {
                continue;
            }

            var text = tree.GetText(cancellationToken).ToString();
            if (text.IndexOf(name, StringComparison.Ordinal) < 0)
            {
                continue;
            }

            SemanticModel? semanticModel = null;
            foreach (var token in tree.GetRoot(cancellationToken).DescendantTokens())
            {
                if (!token.IsKind(SyntaxKind.IdentifierToken) ||
                    !string.Equals(token.ValueText, name, StringComparison.Ordinal))
                {
                    continue;
                }

                semanticModel ??= ReferenceEquals(tree, request.Tree)
                    ? request.SemanticModel
                    : request.Compilation.GetSemanticModel(tree);
                var candidate = ResolveHoverSymbol(semanticModel, token, cancellationToken);
                if (candidate is null ||
                    !SymbolEqualityComparer.Default.Equals(NormalizeNavigationSymbol(candidate), target))
                {
                    continue;
                }

                if (!mapper.TryMap(token.Span, out var location) ||
                    !seen.Add((location.FilePath, location.Range)))
                {
                    continue;
                }

                occurrences.Add(new ReferenceOccurrence(
                    location,
                    declarationSpans.Contains((tree, token.SpanStart))));
            }
        }

        occurrences.Sort(static (left, right) =>
        {
            var file = string.Compare(left.Location.FilePath, right.Location.FilePath, StringComparison.OrdinalIgnoreCase);
            if (file != 0)
            {
                return file;
            }

            var line = left.Location.Range.Start.Line.CompareTo(right.Location.Range.Start.Line);
            return line != 0
                ? line
                : left.Location.Range.Start.Character.CompareTo(right.Location.Range.Start.Character);
        });
        return occurrences;
    }

    // Each kind of tree carries its spans back differently: the live document and sibling components
    // through their #line maps (the script region and template expressions alike), a plain C#
    // sibling untranslated, and generator glue not at all.
    private static bool TryGetOccurrenceMapper(
        LiveDocumentRequest request,
        SyntaxTree tree,
        string documentText,
        out OccurrenceMapper mapper)
    {
        if (ReferenceEquals(tree, request.Tree))
        {
            mapper = new OccurrenceMapper(tree.FilePath, documentText, request.Mapper, null);
            return true;
        }

        if (!request.ProjectState.Trees.TryGetValue(tree.FilePath, out var sibling) ||
            !ReferenceEquals(sibling.Tree, tree))
        {
            mapper = default;
            return false;
        }

        mapper = sibling.IsComponent
            ? new OccurrenceMapper(
                tree.FilePath,
                sibling.Text,
                GeneratedScriptDocumentMapper.Create(sibling.Text, tree.ToString(), tree.FilePath),
                null)
            : new OccurrenceMapper(tree.FilePath, sibling.Text, null, tree);
        return true;
    }

    /// <summary>
    /// The reason a symbol cannot be renamed, or <see langword="null"/> when it can: it must be
    /// declared in authored project source, and every declaration must map back to text the author
    /// wrote — a component's own class is scaffold named after its file, so renaming it means
    /// renaming the file.
    /// </summary>
    private static string? GetRenameRefusal(
        LiveDocumentRequest request,
        ISymbol target,
        string documentText,
        CancellationToken cancellationToken)
    {
        if (target is INamespaceSymbol)
        {
            return "Namespaces are renamed in the project's C# files, not from a component.";
        }

        var sourceLocations = target.Locations.Where(location => location.IsInSource).ToArray();
        if (sourceLocations.Length == 0)
        {
            return $"'{target.Name}' is declared in a referenced assembly and cannot be renamed here.";
        }

        // A parent template binds a parameter or event by its name as a string (`Label="Save"`,
        // `@submitted=…`), so the compilation holds no reference to rename there. Renaming only the
        // C# occurrences would leave every parent silently passing an argument nothing declares.
        if (target.GetAttributes().Any(attribute =>
                attribute.AttributeClass is { } attributeClass &&
                attributeClass.ContainingNamespace?.ToDisplayString() == ComponentsNamespace &&
                attributeClass.Name is ParameterAttributeName or EventAttributeName))
        {
            return $"'{target.Name}' is a component parameter or event that templates bind by name; " +
                "rename it together with the attributes that pass it.";
        }

        foreach (var location in sourceLocations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryGetOccurrenceMapper(request, location.SourceTree!, documentText, out var mapper) ||
                !mapper.TryMap(location.SourceSpan, out _))
            {
                return target is INamedTypeSymbol
                    ? $"'{target.Name}' is a component class; rename its file instead."
                    : $"'{target.Name}' is declared in generated code and cannot be renamed.";
            }
        }

        return null;
    }

    private LanguageRenameResult GetRenameEditsCore(
        LanguageProjectContext context,
        string documentFilePath,
        string documentText,
        int documentOffset,
        string newName,
        CancellationToken cancellationToken)
    {
        var identifier = newName.StartsWith("@", StringComparison.Ordinal) ? newName.Substring(1) : newName;
        if (!SyntaxFacts.IsValidIdentifier(identifier) ||
            (identifier.Length == newName.Length && SyntaxFacts.GetKeywordKind(identifier) != SyntaxKind.None))
        {
            return new LanguageRenameResult(
                Array.Empty<LanguageFileEdit>(),
                $"'{newName}' is not a valid C# identifier.");
        }

        var request = CreateLiveDocumentRequest(
            context,
            documentFilePath,
            documentText,
            cancellationToken);
        var target = ResolveNavigationSymbol(request, documentOffset, cancellationToken);
        if (target is null)
        {
            return new LanguageRenameResult(
                Array.Empty<LanguageFileEdit>(),
                "Nothing renameable is at this position.");
        }

        var refusal = GetRenameRefusal(request, target.Value.Symbol, documentText, cancellationToken);
        if (refusal is not null)
        {
            return new LanguageRenameResult(Array.Empty<LanguageFileEdit>(), refusal);
        }

        var changes = FindReferences(request, target.Value.Symbol, documentText, cancellationToken)
            .GroupBy(reference => reference.Location.FilePath, StringComparer.OrdinalIgnoreCase)
            .Select(group => new LanguageFileEdit(
                group.Key,
                group
                    .Select(reference => new LanguageTextEdit(reference.Location.Range, newName))
                    .ToArray()))
            .ToArray();
        return new LanguageRenameResult(changes, null);
    }

    /// <summary>One occurrence found by a reference search.</summary>
    private readonly record struct ReferenceOccurrence(LanguageLocation Location, bool IsDeclaration);

    /// <summary>Carries a generated span in one tree back to the file the author wrote.</summary>
    private readonly struct OccurrenceMapper
    {
        private readonly string filePath;
        private readonly string fileText;
        private readonly GeneratedScriptDocumentMapper? mapper;
        private readonly SyntaxTree? plainTree;

        internal OccurrenceMapper(
            string filePath,
            string fileText,
            GeneratedScriptDocumentMapper? mapper,
            SyntaxTree? plainTree)
        {
            this.filePath = filePath;
            this.fileText = fileText;
            this.mapper = mapper;
            this.plainTree = plainTree;
        }

        internal bool TryMap(Microsoft.CodeAnalysis.Text.TextSpan span, out LanguageLocation location)
        {
            location = default;
            if (plainTree is not null)
            {
                var lineSpan = plainTree.GetLineSpan(span);
                location = new LanguageLocation(
                    filePath,
                    new LanguageRange(
                        new LanguagePosition(lineSpan.StartLinePosition.Line, lineSpan.StartLinePosition.Character),
                        new LanguagePosition(lineSpan.EndLinePosition.Line, lineSpan.EndLinePosition.Character)));
                return true;
            }

            if (mapper is null ||
                (!mapper.TryMapGeneratedSpanToFile(span.Start, span.Length, out var start, out var length) &&
                 !mapper.TryMapRenderExpressionSpanToFile(span.Start, span.Length, out start, out length)))
            {
                return false;
            }

            location = new LanguageLocation(
                filePath,
                new LanguageRange(
                    TextCoordinateConverter.GetPosition(fileText, start),
                    TextCoordinateConverter.GetPosition(fileText, start + length)));
            return true;
        }
    }
}
