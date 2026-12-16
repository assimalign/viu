using System;
using System.Collections.Generic;
using System.Linq;

using Assimalign.Viu.Syntax.SingleFileComponent;
using Assimalign.Viu.Syntax.Templates;

namespace Assimalign.Viu.LanguageService;

/// <summary>
/// Re-indents a <c>&lt;template&gt;</c> block ([V01.01.12.07]). It never reflows: each line keeps its
/// content and only its leading whitespace changes, to one level for the block plus one per open
/// element. A line that continues a wrapped opening tag gets one level more than the tag's line, and a
/// line that starts with a closing tag lines up with its opening tag.
/// </summary>
/// <remarks>
/// The template parser condenses whitespace in text (<see cref="WhitespaceStrategy.Condense"/>, the
/// only strategy a component can use), so the indentation of a text line does not change what
/// renders: the line break stays, and the run it starts condenses the same way. Lines that start
/// inside text where whitespace is kept are never touched: the body of <c>&lt;pre&gt;</c>,
/// <c>&lt;textarea&gt;</c>, <c>&lt;script&gt;</c>, and <c>&lt;style&gt;</c> elements, a comment, a
/// quoted attribute value, and a <c>{{ }}</c> interpolation. Markup the parser reports errors for, or
/// whose tags do not pair, is left as written.
/// </remarks>
internal static class TemplateFormatter
{
    private static readonly HashSet<string> VoidElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr",
    };

    private static readonly HashSet<string> RawTextElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "pre", "textarea", "script", "style",
    };

    private enum State
    {
        Text,
        Tag,
        Quote,
        Comment,
        Interpolation,
        RawText,
    }

    internal static IReadOnlyList<FormattingEdit> Format(
        SingleFileComponentTemplateBlock template,
        FormattingSettings settings)
    {
        var content = template.Content;
        if (content.Length == 0 || HasParseErrors(content))
        {
            return Array.Empty<FormattingEdit>();
        }

        var contentOffset = template.ContentLocation.Start.Offset;
        var edits = new List<FormattingEdit>();
        var open = new Stack<string>();
        var state = State.Text;
        var quote = '"';
        var tagName = string.Empty;
        var tagIsClosing = false;
        var tagLineLevel = 1;
        var lineLevel = 1;
        var rawTextName = string.Empty;
        var position = 0;
        var lineStartHandled = 0;

        while (position <= content.Length)
        {
            // Line start (every line after the one the block's open tag sits on).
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

                var isLastLine = content.IndexOf('\n', position) < 0;
                var isBlank = indentEnd >= content.Length || content[indentEnd] == '\n' || content[indentEnd] == '\r';
                string? target = null;
                if (isLastLine && isBlank)
                {
                    // The block's closing tag sits at column 0.
                    target = string.Empty;
                    lineLevel = 0;
                }
                else if (isBlank)
                {
                    target = settings.TrimTrailingWhitespace && state is State.Text or State.Tag ? string.Empty : null;
                }
                else if (state == State.Text)
                {
                    var closes = string.CompareOrdinal(content, indentEnd, "</", 0, 2) == 0;
                    lineLevel = 1 + Math.Max(0, open.Count - (closes ? 1 : 0));
                    target = Indent(settings, lineLevel);
                }
                else if (state == State.Tag)
                {
                    var endsTag = content[indentEnd] == '>' || string.CompareOrdinal(content, indentEnd, "/>", 0, 2) == 0;
                    lineLevel = tagLineLevel + (endsTag ? 0 : 1);
                    target = Indent(settings, lineLevel);
                }

                if (target is not null &&
                    !content.AsSpan(position, indentEnd - position).SequenceEqual(target.AsSpan()))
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

            // Trailing whitespace, where whitespace is not kept.
            if ((character == ' ' || character == '\t') && state is State.Text or State.Tag && settings.TrimTrailingWhitespace)
            {
                var runEnd = position;
                while (runEnd < content.Length && (content[runEnd] == ' ' || content[runEnd] == '\t'))
                {
                    runEnd++;
                }

                if (runEnd < content.Length && (content[runEnd] == '\n' || content[runEnd] == '\r'))
                {
                    edits.Add(new FormattingEdit(contentOffset + position, runEnd - position, string.Empty));
                }

                position = runEnd;
                continue;
            }

            switch (state)
            {
                case State.Text:
                    if (StartsWith(content, position, "<!--"))
                    {
                        state = State.Comment;
                        position += 4;
                        continue;
                    }

                    if (StartsWith(content, position, "{{"))
                    {
                        state = State.Interpolation;
                        position += 2;
                        continue;
                    }

                    if (character == '<' && position + 1 < content.Length)
                    {
                        var closing = content[position + 1] == '/';
                        var nameStart = position + (closing ? 2 : 1);
                        var nameEnd = nameStart;
                        while (nameEnd < content.Length && IsNameCharacter(content[nameEnd]))
                        {
                            nameEnd++;
                        }

                        if (nameEnd > nameStart && char.IsLetter(content[nameStart]))
                        {
                            tagName = content.Substring(nameStart, nameEnd - nameStart);
                            tagIsClosing = closing;
                            tagLineLevel = lineLevel;
                            if (closing)
                            {
                                if (open.Count == 0 || !string.Equals(open.Peek(), tagName, StringComparison.OrdinalIgnoreCase))
                                {
                                    return Array.Empty<FormattingEdit>();
                                }

                                open.Pop();
                            }

                            state = State.Tag;
                            position = nameEnd;
                            continue;
                        }
                    }

                    position++;
                    continue;

                case State.Tag:
                    if (character == '"' || character == '\'')
                    {
                        quote = character;
                        state = State.Quote;
                    }
                    else if (character == '>')
                    {
                        var selfClosing = content[position - 1] == '/';
                        state = State.Text;
                        if (!tagIsClosing && !selfClosing && !VoidElements.Contains(tagName))
                        {
                            open.Push(tagName);
                            if (RawTextElements.Contains(tagName))
                            {
                                rawTextName = tagName;
                                state = State.RawText;
                            }
                        }
                    }

                    position++;
                    continue;

                case State.Quote:
                    if (character == quote)
                    {
                        state = State.Tag;
                    }

                    position++;
                    continue;

                case State.Comment:
                    if (StartsWith(content, position, "-->"))
                    {
                        state = State.Text;
                        position += 3;
                        continue;
                    }

                    position++;
                    continue;

                case State.Interpolation:
                    if (StartsWith(content, position, "}}"))
                    {
                        state = State.Text;
                        position += 2;
                        continue;
                    }

                    position++;
                    continue;

                default:
                    if (character == '<' &&
                        StartsWith(content, position, "</") &&
                        string.Compare(content, position + 2, rawTextName, 0, rawTextName.Length, StringComparison.OrdinalIgnoreCase) == 0)
                    {
                        // Back to markup at the raw-text element's own closing tag.
                        state = State.Text;
                        continue;
                    }

                    position++;
                    continue;
            }
        }

        return open.Count == 0 && state == State.Text ? edits : Array.Empty<FormattingEdit>();
    }

    private static string Indent(FormattingSettings settings, int level)
    {
        var unit = settings.IndentUnit;
        return level <= 0 ? string.Empty : string.Concat(Enumerable.Repeat(unit, level));
    }

    private static bool StartsWith(string text, int position, string value)
        => string.CompareOrdinal(text, position, value, 0, value.Length) == 0;

    private static bool IsNameCharacter(char character)
        => char.IsLetterOrDigit(character) || character is '-' or '_' or '.' or ':';

    private static bool HasParseErrors(string content)
    {
        var hasErrors = false;
        var options = ParserOptions.CreateHtml();
        options.OnError = _ => hasErrors = true;
        TemplateParser.Parse(content, options);
        return hasErrors;
    }
}
