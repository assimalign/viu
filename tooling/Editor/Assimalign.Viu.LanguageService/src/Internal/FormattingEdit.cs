using System;

namespace Assimalign.Viu.LanguageService;

/// <summary>
/// One whitespace edit as a character offset, length, and replacement into the document text. The
/// formatter works in offsets and converts to editor positions once, at the end.
/// </summary>
internal readonly record struct FormattingEdit(int Start, int Length, string NewText)
{
    /// <summary>The offset just past the replaced text.</summary>
    internal int End => Start + Length;

    /// <summary>Whether <paramref name="text"/> is empty or contains only whitespace characters.</summary>
    internal static bool IsWhitespace(ReadOnlySpan<char> text)
    {
        foreach (var character in text)
        {
            if (!char.IsWhiteSpace(character))
            {
                return false;
            }
        }

        return true;
    }
}
