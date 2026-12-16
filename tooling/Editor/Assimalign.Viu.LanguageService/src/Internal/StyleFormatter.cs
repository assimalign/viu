using System;
using System.Collections.Generic;
using System.Linq;

using Assimalign.Viu.Syntax.SingleFileComponent;

namespace Assimalign.Viu.LanguageService;

/// <summary>
/// Formats a <c>&lt;style&gt;</c> block lexically ([V01.01.12.07]): top-level rules start at column 0,
/// as <c>dotnet new viu-app</c> writes them, and each line is indented one level per open brace; a
/// block's <c>{</c> gets exactly one space before it, and a declaration's
/// colon gets none before it and one space after it. It never splits or joins lines.
/// </summary>
/// <remarks>
/// The CSS syntax tree does not keep comments, so the block is never re-printed from it; a lexical
/// pass that skips comments, strings, and <c>url( )</c> touches only the whitespace it means to. A
/// custom property's value (<c>--name: value</c>) and an at-rule's prelude keep their spacing, and a
/// colon in a selector (<c>a:hover {</c>) is recognized by the statement ending in <c>{</c>. A block
/// whose braces do not balance is left as written.
/// </remarks>
internal static class StyleFormatter
{
    private enum State
    {
        Normal,
        Comment,
        String,
        Url,
    }

    internal static IReadOnlyList<FormattingEdit> Format(
        SingleFileComponentStyleBlock style,
        FormattingSettings settings)
    {
        var content = style.Content;
        if (content.Length == 0 ||
            (style.Lang is { } lang && !string.Equals(lang, "css", StringComparison.OrdinalIgnoreCase)))
        {
            return Array.Empty<FormattingEdit>();
        }

        var contentOffset = style.ContentLocation.Start.Offset;
        var edits = new List<FormattingEdit>();
        var state = State.Normal;
        var quote = '"';
        var depth = 0;
        var parentheses = 0;
        var statementStart = 0;
        var colon = -1;
        var position = 0;
        var lineStartHandled = 0;

        while (position <= content.Length)
        {
            // A state change that does not advance (leaving raw text at its closing tag) revisits the
            // same position; a line start is handled once.
            if (position > 0 && content[position - 1] == '\n' && position != lineStartHandled)
            {
                lineStartHandled = position;
                var indentEnd = position;
                while (indentEnd < content.Length && (content[indentEnd] == ' ' || content[indentEnd] == '\t'))
                {
                    indentEnd++;
                }

                var isBlank = indentEnd >= content.Length || content[indentEnd] == '\n' || content[indentEnd] == '\r';
                var isLastLine = content.IndexOf('\n', position) < 0;
                string? target = null;
                if (isLastLine && isBlank)
                {
                    target = string.Empty;
                }
                else if (isBlank)
                {
                    target = settings.TrimTrailingWhitespace && state == State.Normal ? string.Empty : null;
                }
                else if (state == State.Normal)
                {
                    var level = depth - (content[indentEnd] == '}' ? 1 : 0) + (parentheses > 0 ? 1 : 0);
                    target = level <= 0 ? string.Empty : string.Concat(Enumerable.Repeat(settings.IndentUnit, level));
                }

                if (target is not null && !content.AsSpan(position, indentEnd - position).SequenceEqual(target.AsSpan()))
                {
                    edits.Add(new FormattingEdit(contentOffset + position, indentEnd - position, target));
                }

                position = indentEnd;
            }

            if (position >= content.Length)
            {
                break;
            }

            var character = content[position];
            switch (state)
            {
                case State.Comment:
                    if (character == '*' && position + 1 < content.Length && content[position + 1] == '/')
                    {
                        state = State.Normal;
                        position += 2;
                        continue;
                    }

                    position++;
                    continue;

                case State.String:
                    if (character == '\\')
                    {
                        position += 2;
                        continue;
                    }

                    if (character == quote || character == '\n')
                    {
                        state = State.Normal;
                    }

                    position++;
                    continue;

                case State.Url:
                    if (character == ')')
                    {
                        state = State.Normal;
                        parentheses--;
                    }

                    position++;
                    continue;
            }

            if ((character == ' ' || character == '\t') && settings.TrimTrailingWhitespace)
            {
                var runEnd = position;
                while (runEnd < content.Length && (content[runEnd] == ' ' || content[runEnd] == '\t'))
                {
                    runEnd++;
                }

                if (runEnd < content.Length && (content[runEnd] == '\n' || content[runEnd] == '\r'))
                {
                    edits.Add(new FormattingEdit(contentOffset + position, runEnd - position, string.Empty));
                    position = runEnd;
                    continue;
                }
            }

            switch (character)
            {
                case '/' when position + 1 < content.Length && content[position + 1] == '*':
                    state = State.Comment;
                    position += 2;
                    continue;

                case '"' or '\'':
                    quote = character;
                    state = State.String;
                    break;

                case '(':
                    parentheses++;
                    if (position >= 3 && string.Compare(content, position - 3, "url", 0, 3, StringComparison.OrdinalIgnoreCase) == 0)
                    {
                        state = State.Url;
                    }

                    break;

                case ')':
                    parentheses = Math.Max(0, parentheses - 1);
                    break;

                case ':' when parentheses == 0 && colon < 0:
                    colon = position;
                    break;

                case '{' when parentheses == 0:
                    AddSpaceBeforeBrace(content, contentOffset, position, edits);
                    depth++;
                    statementStart = position + 1;
                    colon = -1;
                    break;

                case ';' when parentheses == 0:
                case '}' when parentheses == 0:
                    AddDeclarationColonEdits(content, contentOffset, statementStart, colon, position, depth, edits);
                    if (character == '}')
                    {
                        depth--;
                        if (depth < 0)
                        {
                            return Array.Empty<FormattingEdit>();
                        }
                    }

                    statementStart = position + 1;
                    colon = -1;
                    break;
            }

            position++;
        }

        if (depth != 0 || state is State.Comment or State.String)
        {
            return Array.Empty<FormattingEdit>();
        }

        edits.Sort((left, right) => left.Start.CompareTo(right.Start));
        return edits;
    }

    // `a{` and `a   {` become `a {`; a '{' that starts its line keeps the line's indentation.
    private static void AddSpaceBeforeBrace(string content, int contentOffset, int brace, List<FormattingEdit> edits)
    {
        var runStart = brace;
        while (runStart > 0 && (content[runStart - 1] == ' ' || content[runStart - 1] == '\t'))
        {
            runStart--;
        }

        if (runStart == 0 || content[runStart - 1] == '\n' || content[runStart - 1] == '/')
        {
            return;
        }

        if (brace - runStart != 1 || content[runStart] != ' ')
        {
            edits.Add(new FormattingEdit(contentOffset + runStart, brace - runStart, " "));
        }
    }

    // A statement that ends in ';' or '}' inside a block is a declaration; its first top-level colon
    // separates the property from the value. Custom properties and at-rules keep their own spacing.
    private static void AddDeclarationColonEdits(
        string content,
        int contentOffset,
        int statementStart,
        int colon,
        int statementEnd,
        int depth,
        List<FormattingEdit> edits)
    {
        if (depth == 0 || colon < 0)
        {
            return;
        }

        var propertyStart = statementStart;
        while (propertyStart < colon && char.IsWhiteSpace(content[propertyStart]))
        {
            propertyStart++;
        }

        if (propertyStart >= colon ||
            content[propertyStart] == '@' ||
            string.CompareOrdinal(content, propertyStart, "--", 0, 2) == 0 ||
            content.AsSpan(propertyStart, colon - propertyStart).IndexOfAny("/{}\n") >= 0)
        {
            return;
        }

        var beforeStart = colon;
        while (beforeStart > propertyStart && (content[beforeStart - 1] == ' ' || content[beforeStart - 1] == '\t'))
        {
            beforeStart--;
        }

        if (beforeStart < colon)
        {
            edits.Add(new FormattingEdit(contentOffset + beforeStart, colon - beforeStart, string.Empty));
        }

        var afterEnd = colon + 1;
        while (afterEnd < statementEnd && (content[afterEnd] == ' ' || content[afterEnd] == '\t'))
        {
            afterEnd++;
        }

        if (afterEnd < statementEnd && content[afterEnd] != '\n' && content[afterEnd] != '\r' &&
            (afterEnd - colon - 1 != 1 || content[colon + 1] != ' '))
        {
            edits.Add(new FormattingEdit(contentOffset + colon + 1, afterEnd - colon - 1, " "));
        }
    }
}
