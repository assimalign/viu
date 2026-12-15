using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

using Assimalign.Viu.Syntax.SingleFileComponent;

namespace Assimalign.Viu.LanguageService;

/// <summary>
/// Context-aware completion inside a component style block ([V01.01.12.07]). A lexical scan of the
/// block up to the caret — skipping comments and strings, tracking brace depth — decides what the
/// author is writing, and only that vocabulary is offered:
/// <list type="bullet">
/// <item><description>a property name, at the start of a declaration inside a rule;</description></item>
/// <item><description>a value, after <c>property:</c> — the property's own keywords, the CSS-wide
/// keywords, the value functions, and inside <c>var(</c> the custom properties this component's
/// style blocks declare;</description></item>
/// <item><description>a pseudo-class or pseudo-element, after <c>:</c> or <c>::</c> in a selector, plus
/// the <c>[STY-1]</c> scoped selector functions in a <c>scoped</c> block;</description></item>
/// <item><description>an at-rule, after <c>@</c> at the start of a statement.</description></item>
/// </list>
/// A selector position with no colon offers nothing: element and class names belong to the
/// template, not to a fixed list.
/// </summary>
internal static class StyleDeclarationCompletionProvider
{
    private static readonly Regex CustomPropertyDeclaration =
        new(@"(?<![\w-])(--[A-Za-z_][\w-]*)\s*:", RegexOptions.CultureInvariant);

    /// <summary>Gets the completions for a caret inside a style block.</summary>
    /// <param name="documentText">The whole document text.</param>
    /// <param name="syntax">The document's parse, for the custom properties every style block declares.</param>
    /// <param name="style">The style block containing the caret.</param>
    /// <param name="offset">The caret's document offset.</param>
    /// <returns>The completions; empty when the position takes no CSS vocabulary.</returns>
    internal static IReadOnlyList<LanguageCompletionItem> GetCompletions(
        string documentText,
        LanguageDocumentSyntax syntax,
        SingleFileComponentStyleBlock style,
        int offset)
    {
        var contentStart = style.ContentLocation.Start.Offset;
        var content = style.Content;
        var relative = offset - contentStart;
        if (relative < 0 || relative > content.Length)
        {
            return Array.Empty<LanguageCompletionItem>();
        }

        var statementStart = FindStatementStart(content, relative, out var depth);
        if (statementStart < 0)
        {
            // Inside a string: nothing to complete.
            return Array.Empty<LanguageCompletionItem>();
        }

        var wordStart = relative;
        while (wordStart > statementStart && IsWordCharacter(content[wordStart - 1]))
        {
            wordStart--;
        }

        var editRange = new LanguageRange(
            TextCoordinateConverter.GetPosition(documentText, contentStart + wordStart),
            TextCoordinateConverter.GetPosition(documentText, offset));
        var statement = content.Substring(statementStart, wordStart - statementStart);
        var trimmed = statement.TrimStart();

        // An at-rule keyword: `@me|` at the start of a statement.
        if (trimmed == "@")
        {
            return CreateAtRuleItems(editRange);
        }

        // A pseudo-class or pseudo-element in a selector: `a:ho|`, `&::be|`.
        if (statement.EndsWith(":", StringComparison.Ordinal) &&
            (depth == 0 || IsNestedSelector(statement)))
        {
            return statement.EndsWith("::", StringComparison.Ordinal)
                ? CreatePseudoItems(CssCompletionCatalog.PseudoElements, LanguageCompletionItemKind.Keyword, "Pseudo-element", editRange)
                : CreatePseudoClassItems(style.Scoped, editRange);
        }

        if (depth == 0)
        {
            return Array.Empty<LanguageCompletionItem>();
        }

        var colon = IndexOfTopLevelColon(statement);
        if (colon < 0)
        {
            // A declaration's property name, before any colon: only whitespace precedes the word.
            return trimmed.Length == 0
                ? CreatePropertyItems(editRange)
                : Array.Empty<LanguageCompletionItem>();
        }

        var propertyName = statement.Substring(0, colon).Trim();
        if (!IsPropertyName(propertyName))
        {
            return Array.Empty<LanguageCompletionItem>();
        }

        var valueText = statement.Substring(colon + 1);
        if (IsInsideVarFunction(valueText))
        {
            return CreateCustomPropertyItems(syntax, editRange);
        }

        if (valueText.EndsWith("!", StringComparison.Ordinal))
        {
            return
            [
                new LanguageCompletionItem(
                    "important",
                    LanguageCompletionItemKind.Keyword,
                    "CSS",
                    "Gives the declaration precedence over normal declarations.",
                    "important",
                    IsSnippet: false,
                    SortText: "0",
                    EditRange: editRange),
            ];
        }

        return CreateValueItems(propertyName, editRange);
    }

    // Walks the content up to the caret, returning where the current statement starts (just past the
    // last top-level `{`, `}`, or `;`) and the brace depth there; -1 when the caret is in a string.
    // Comments are skipped, so a brace or semicolon inside one never ends a statement.
    private static int FindStatementStart(string content, int end, out int depth)
    {
        depth = 0;
        var statementStart = 0;
        var parentheses = 0;
        for (var index = 0; index < end; index++)
        {
            var character = content[index];
            if (character == '/' && index + 1 < end && content[index + 1] == '*')
            {
                var close = content.IndexOf("*/", index + 2, StringComparison.Ordinal);
                if (close < 0 || close + 2 > end)
                {
                    return -1;
                }

                index = close + 1;
                continue;
            }

            if (character is '"' or '\'')
            {
                var closing = index + 1;
                while (closing < end && content[closing] != character)
                {
                    closing += content[closing] == '\\' ? 2 : 1;
                }

                if (closing >= end)
                {
                    return -1;
                }

                index = closing;
                continue;
            }

            switch (character)
            {
                case '(':
                    parentheses++;
                    break;
                case ')':
                    parentheses = Math.Max(0, parentheses - 1);
                    break;
                case '{':
                    depth++;
                    parentheses = 0;
                    statementStart = index + 1;
                    break;
                case '}':
                    depth = Math.Max(0, depth - 1);
                    parentheses = 0;
                    statementStart = index + 1;
                    break;
                case ';' when parentheses == 0:
                    statementStart = index + 1;
                    break;
            }
        }

        return statementStart;
    }

    // A nested rule's selector inside a declaration block starts with a combinator or `&`, which a
    // property name never does: `&:hover`, `> a:hover`, `.item:focus`.
    private static bool IsNestedSelector(string statement)
    {
        var trimmed = statement.TrimStart();
        return trimmed.Length > 0 && trimmed[0] is '&' or '.' or '#' or '>' or '+' or '~' or '[' or ':';
    }

    private static int IndexOfTopLevelColon(string statement)
    {
        var parentheses = 0;
        for (var index = 0; index < statement.Length; index++)
        {
            switch (statement[index])
            {
                case '(':
                    parentheses++;
                    break;
                case ')':
                    parentheses--;
                    break;
                case ':' when parentheses == 0:
                    return index;
            }
        }

        return -1;
    }

    private static bool IsPropertyName(string name)
    {
        if (name.Length == 0)
        {
            return false;
        }

        foreach (var character in name)
        {
            if (!IsWordCharacter(character))
            {
                return false;
            }
        }

        return true;
    }

    // Inside an unclosed `var(` with only the custom-property name typed so far.
    private static bool IsInsideVarFunction(string valueText)
    {
        var open = valueText.LastIndexOf("var(", StringComparison.OrdinalIgnoreCase);
        if (open < 0)
        {
            return false;
        }

        var afterOpen = valueText.Substring(open + 4);
        return afterOpen.IndexOf(')') < 0 &&
            afterOpen.IndexOf(',') < 0 &&
            afterOpen.Trim().Length == 0;
    }

    private static bool IsWordCharacter(char character)
        => char.IsLetterOrDigit(character) || character is '-' or '_';

    private static IReadOnlyList<LanguageCompletionItem> CreatePropertyItems(LanguageRange editRange)
    {
        var items = new List<LanguageCompletionItem>(CssCompletionCatalog.Properties.Count);
        foreach (var property in CssCompletionCatalog.Properties)
        {
            items.Add(new LanguageCompletionItem(
                property.Name,
                LanguageCompletionItemKind.Property,
                "CSS property",
                property.Description,
                property.Name + ": $1;",
                IsSnippet: true,
                SortText: property.Name,
                EditRange: editRange,
                FilterText: property.Name));
        }

        return items;
    }

    private static IReadOnlyList<LanguageCompletionItem> CreateValueItems(
        string propertyName,
        LanguageRange editRange)
    {
        var items = new List<LanguageCompletionItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (CssCompletionCatalog.TryGetProperty(propertyName, out var property))
        {
            foreach (var keyword in property.Keywords)
            {
                if (seen.Add(keyword))
                {
                    items.Add(Value(keyword, $"`{property.Name}` value", "0:" + items.Count.ToString("D3", System.Globalization.CultureInfo.InvariantCulture), editRange));
                }
            }
        }

        foreach (var keyword in CssCompletionCatalog.WideKeywords)
        {
            if (seen.Add(keyword))
            {
                items.Add(Value(keyword, "CSS-wide keyword: accepted by every property.", "2:" + keyword, editRange));
            }
        }

        foreach (var function in CssCompletionCatalog.Functions)
        {
            items.Add(new LanguageCompletionItem(
                function.Name + "()",
                LanguageCompletionItemKind.Function,
                "CSS function",
                function.Description,
                function.Name + "($1)",
                IsSnippet: true,
                SortText: "1:" + function.Name,
                EditRange: editRange,
                FilterText: function.Name));
        }

        return items;
    }

    private static LanguageCompletionItem Value(
        string keyword,
        string documentation,
        string sortText,
        LanguageRange editRange)
        => new(
            keyword,
            LanguageCompletionItemKind.Value,
            "CSS value",
            documentation,
            keyword,
            IsSnippet: false,
            SortText: sortText,
            EditRange: editRange);

    // The custom properties declared anywhere in this component's style blocks, in first-declared
    // order — the `--name` theme tokens a `var(` most often reaches for.
    private static IReadOnlyList<LanguageCompletionItem> CreateCustomPropertyItems(
        LanguageDocumentSyntax syntax,
        LanguageRange editRange)
    {
        var items = new List<LanguageCompletionItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var block in syntax.Styles)
        {
            foreach (Match match in CustomPropertyDeclaration.Matches(block.Content))
            {
                var name = match.Groups[1].Value;
                if (seen.Add(name))
                {
                    items.Add(new LanguageCompletionItem(
                        name,
                        LanguageCompletionItemKind.Variable,
                        "Custom property",
                        $"**`{name}`** is declared in this component's style block.",
                        name,
                        IsSnippet: false,
                        SortText: items.Count.ToString("D4", System.Globalization.CultureInfo.InvariantCulture),
                        EditRange: editRange));
                }
            }
        }

        return items;
    }

    private static IReadOnlyList<LanguageCompletionItem> CreatePseudoClassItems(
        bool scoped,
        LanguageRange editRange)
    {
        var items = new List<LanguageCompletionItem>();
        if (scoped)
        {
            items.AddRange(CreatePseudoItems(
                CssCompletionCatalog.ScopedSelectorFunctions,
                LanguageCompletionItemKind.Function,
                "Viu scoped selector",
                editRange,
                sortPrefix: "0:"));
        }

        items.AddRange(CreatePseudoItems(
            CssCompletionCatalog.PseudoClasses,
            LanguageCompletionItemKind.Keyword,
            "Pseudo-class",
            editRange));
        return items;
    }

    private static IReadOnlyList<LanguageCompletionItem> CreatePseudoItems(
        IReadOnlyList<CssCompletionCatalog.CssEntry> entries,
        LanguageCompletionItemKind kind,
        string detail,
        LanguageRange editRange,
        string sortPrefix = "1:")
    {
        var items = new List<LanguageCompletionItem>(entries.Count);
        foreach (var entry in entries)
        {
            var isFunction = entry.Name.EndsWith("()", StringComparison.Ordinal);
            var name = isFunction ? entry.Name.Substring(0, entry.Name.Length - 2) : entry.Name;
            items.Add(new LanguageCompletionItem(
                entry.Name,
                kind,
                detail,
                entry.Description,
                isFunction ? name + "($1)" : name,
                IsSnippet: isFunction,
                SortText: sortPrefix + name,
                EditRange: editRange,
                FilterText: name));
        }

        return items;
    }

    private static IReadOnlyList<LanguageCompletionItem> CreateAtRuleItems(LanguageRange editRange)
    {
        var items = new List<LanguageCompletionItem>(CssCompletionCatalog.AtRules.Count);
        foreach (var rule in CssCompletionCatalog.AtRules)
        {
            items.Add(new LanguageCompletionItem(
                "@" + rule.Name,
                LanguageCompletionItemKind.Keyword,
                "CSS at-rule",
                rule.Description,
                rule.Name,
                IsSnippet: false,
                SortText: rule.Name,
                EditRange: editRange,
                FilterText: rule.Name));
        }

        return items;
    }
}
