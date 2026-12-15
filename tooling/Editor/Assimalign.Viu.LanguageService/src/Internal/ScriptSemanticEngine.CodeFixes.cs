using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

using Microsoft.CodeAnalysis;

namespace Assimalign.Viu.LanguageService;

/// <summary>
/// Quick fixes over the semantic diagnostics ([V01.01.12.07]): import a namespace that declares a
/// missing type, and create a handler a template event binding names but the component does not
/// declare. The fixes are found from the same live compilation the diagnostics come from, so an
/// offered fix answers exactly the error the editor is showing.
/// </summary>
internal sealed partial class ScriptSemanticEngine
{
    // How many namespaces one missing name may offer: a name declared in more is ambiguous enough
    // that a list longer than this stops helping.
    private const int MaximumUsingCandidates = 5;

    // An event binding whose whole value is the identifier — `@click="OnSave"` or
    // `v-on:click='OnSave'` — up to the identifier's first character.
    private static readonly Regex EventBindingPrefix = new(
        @"(?:@|v-on:)[\w.:-]+\s*=\s*([""'])\s*$",
        RegexOptions.CultureInvariant);

    /// <summary>Finds the fixes for the diagnostics intersecting one authored range.</summary>
    internal IReadOnlyList<ScriptCodeFix> GetCodeFixes(
        LanguageProjectContext context,
        string documentFilePath,
        string documentText,
        LanguageRange range,
        CancellationToken cancellationToken)
        => RunGated(
            () =>
            {
                var request = CreateLiveDocumentRequest(
                    context,
                    documentFilePath,
                    documentText,
                    cancellationToken);
                var fixes = new List<ScriptCodeFix>();
                foreach (var diagnostic in request.SemanticModel.GetDiagnostics(cancellationToken: cancellationToken))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (diagnostic.Id is not ("CS0246" or "CS0103" or "CS1061") ||
                        !diagnostic.Location.IsInSource ||
                        !ReferenceEquals(diagnostic.Location.SourceTree, request.Tree) ||
                        !TryMapDiagnosticRange(request, diagnostic, documentText, out var authoredRange) ||
                        !Intersects(authoredRange, range) ||
                        !TextCoordinateConverter.TryGetOffset(documentText, authoredRange.Start, out var start) ||
                        !TextCoordinateConverter.TryGetOffset(documentText, authoredRange.End, out var end))
                    {
                        continue;
                    }

                    // A generic type's diagnostic spans its type arguments; the name is what precedes them.
                    var name = documentText.Substring(start, end - start);
                    var typeArguments = name.IndexOf('<');
                    if (typeArguments > 0)
                    {
                        name = name.Substring(0, typeArguments);
                    }

                    if (!IsSimpleIdentifier(name))
                    {
                        continue;
                    }

                    var authored = new LanguageDiagnostic(
                        authoredRange,
                        LanguageDiagnosticSeverity.Error,
                        diagnostic.Id,
                        diagnostic.GetMessage(CultureInfo.InvariantCulture),
                        "csharp");
                    if (diagnostic.Id != "CS1061")
                    {
                        foreach (var namespaceName in FindNamespacesDeclaringType(request.Compilation, name, cancellationToken))
                        {
                            fixes.Add(new ScriptCodeFix(authored, ScriptCodeFixKind.AddUsing, namespaceName));
                        }
                    }

                    if (IsEventBindingValue(documentText, start, end))
                    {
                        fixes.Add(new ScriptCodeFix(authored, ScriptCodeFixKind.CreateHandler, name));
                    }
                }

                return (IReadOnlyList<ScriptCodeFix>)fixes;
            },
            Array.Empty<ScriptCodeFix>(),
            cancellationToken);

    private static bool Intersects(LanguageRange left, LanguageRange right)
        => !IsBefore(left.End, right.Start) && !IsBefore(right.End, left.Start);

    private static bool IsBefore(LanguagePosition left, LanguagePosition right)
        => left.Line < right.Line || (left.Line == right.Line && left.Character < right.Character);

    private static bool IsSimpleIdentifier(string name)
        => name.Length > 0 &&
            (char.IsLetter(name[0]) || name[0] == '_') &&
            name.All(character => char.IsLetterOrDigit(character) || character == '_');

    // The identifier is the binding's entire value: a method group the render glue adapts.
    private static bool IsEventBindingValue(string documentText, int start, int end)
    {
        var lineStart = documentText.LastIndexOf('\n', Math.Max(start - 1, 0)) + 1;
        var match = EventBindingPrefix.Match(documentText.Substring(lineStart, start - lineStart));
        if (!match.Success)
        {
            return false;
        }

        var quote = match.Groups[1].Value[0];
        var index = end;
        while (index < documentText.Length && documentText[index] is ' ' or '\t')
        {
            index++;
        }

        return index < documentText.Length && documentText[index] == quote;
    }

    // Every accessible type named `name` in the compilation and its references, by namespace — the
    // global namespace excluded, since it needs no import.
    private static IReadOnlyList<string> FindNamespacesDeclaringType(
        Compilation compilation,
        string name,
        CancellationToken cancellationToken)
    {
        var namespaces = new SortedSet<string>(StringComparer.Ordinal);
        var pending = new Stack<INamespaceSymbol>();
        pending.Push(compilation.GlobalNamespace);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = pending.Pop();
            foreach (var member in current.GetNamespaceMembers())
            {
                pending.Push(member);
            }

            if (current.IsGlobalNamespace)
            {
                continue;
            }

            foreach (var type in current.GetTypeMembers(name))
            {
                if (type.DeclaredAccessibility == Accessibility.Public ||
                    (type.DeclaredAccessibility == Accessibility.Internal &&
                     SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly)))
                {
                    namespaces.Add(current.ToDisplayString());
                    break;
                }
            }
        }

        return namespaces.Take(MaximumUsingCandidates).ToArray();
    }
}
