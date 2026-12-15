using System;
using System.Collections.Generic;

namespace Assimalign.Viu.LanguageService;

/// <summary>
/// Pairs an element's opening and closing tag names inside template content, for linked tag editing
/// and tag-name highlights ([V01.01.12.07]). The scan is lexical and recovers the way an author's
/// half-typed markup needs: comments and quoted attribute values are skipped (so
/// <c>v-if="a &gt; b"</c> never ends a tag), self-closing and void elements open nothing, raw-text
/// elements are skipped to their closing tag, and a closing tag with no matching opener is ignored
/// rather than unwinding unrelated elements. Names compare ordinally, because the authored spelling
/// of a tag is meaningful in a Viu template (<c>[CMP-6]</c>).
/// </summary>
internal static class TemplateTagPairScanner
{
    private static readonly HashSet<string> VoidElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "source", "track", "wbr",
    };

    private static readonly HashSet<string> RawTextElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "style", "textarea", "title",
    };

    /// <summary>
    /// Finds the opening and closing name spans of the element whose tag name contains
    /// <paramref name="relativeOffset"/>.
    /// </summary>
    /// <param name="content">The template content.</param>
    /// <param name="relativeOffset">The zero-based offset within <paramref name="content"/>; the end of a name counts as inside it.</param>
    /// <param name="openingStart">The opening tag name's start offset.</param>
    /// <param name="closingStart">The closing tag name's start offset.</param>
    /// <param name="nameLength">The shared name length.</param>
    /// <returns>Whether the offset is on the name of an element with both tags.</returns>
    internal static bool TryFindPair(
        string content,
        int relativeOffset,
        out int openingStart,
        out int closingStart,
        out int nameLength)
    {
        openingStart = 0;
        closingStart = 0;
        nameLength = 0;
        if (relativeOffset < 0 || relativeOffset > content.Length)
        {
            return false;
        }

        var stack = new List<(string Name, int Start)>();
        var index = 0;
        while (index < content.Length)
        {
            var less = content.IndexOf('<', index);
            if (less < 0)
            {
                break;
            }

            if (string.CompareOrdinal(content, less, "<!--", 0, 4) == 0)
            {
                var commentEnd = content.IndexOf("-->", less + 4, StringComparison.Ordinal);
                index = commentEnd < 0 ? content.Length : commentEnd + 3;
                continue;
            }

            var isClosing = less + 1 < content.Length && content[less + 1] == '/';
            var nameStart = less + (isClosing ? 2 : 1);
            var nameEnd = nameStart;
            while (nameEnd < content.Length && IsNameCharacter(content[nameEnd]))
            {
                nameEnd++;
            }

            if (nameEnd == nameStart || !char.IsLetter(content[nameStart]))
            {
                index = less + 1;
                continue;
            }

            var name = content.Substring(nameStart, nameEnd - nameStart);
            var tagEnd = FindTagEnd(content, nameEnd, out var selfClosing);
            if (isClosing)
            {
                var match = stack.FindLastIndex(entry => string.Equals(entry.Name, name, StringComparison.Ordinal));
                if (match >= 0)
                {
                    var opener = stack[match];
                    stack.RemoveRange(match, stack.Count - match);
                    if (Contains(opener.Start, name.Length, relativeOffset) ||
                        Contains(nameStart, name.Length, relativeOffset))
                    {
                        openingStart = opener.Start;
                        closingStart = nameStart;
                        nameLength = name.Length;
                        return true;
                    }
                }
            }
            else if (!selfClosing && !VoidElements.Contains(name))
            {
                if (RawTextElements.Contains(name))
                {
                    var rawClose = content.IndexOf("</" + name, tagEnd, StringComparison.Ordinal);
                    if (rawClose >= 0)
                    {
                        stack.Add((name, nameStart));
                        index = rawClose;
                        continue;
                    }
                }

                stack.Add((name, nameStart));
            }

            index = tagEnd;
        }

        return false;
    }

    private static bool Contains(int start, int length, int offset)
        => offset >= start && offset <= start + length;

    // Tag and component names: letters, digits, '-', '_', ':', and '.' for dotted component names.
    private static bool IsNameCharacter(char character)
        => char.IsLetterOrDigit(character) || character is '-' or '_' or ':' or '.';

    // The offset just past the tag's '>', skipping quoted attribute values; the content end when the
    // author has not closed the tag yet.
    private static int FindTagEnd(string content, int index, out bool selfClosing)
    {
        selfClosing = false;
        var quote = '\0';
        for (; index < content.Length; index++)
        {
            var character = content[index];
            if (quote != '\0')
            {
                if (character == quote)
                {
                    quote = '\0';
                }

                continue;
            }

            if (character is '"' or '\'')
            {
                quote = character;
            }
            else if (character == '<')
            {
                // An unterminated tag: the next tag begins here.
                return index;
            }
            else if (character == '>')
            {
                selfClosing = index > 0 && content[index - 1] == '/';
                return index + 1;
            }
        }

        return content.Length;
    }
}
