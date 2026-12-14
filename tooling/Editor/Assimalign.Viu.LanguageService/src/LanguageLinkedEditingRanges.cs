using System.Collections.Generic;

namespace Assimalign.Viu.LanguageService;

/// <summary>
/// Ranges that always hold the same text, so editing one edits them all — an element's opening and
/// closing tag names. [V01.01.12.07]
/// </summary>
/// <param name="Ranges">The linked zero-based ranges, in document order; at least two.</param>
/// <param name="WordPattern">
/// A regular expression the new text must match for the linkage to hold, or <see langword="null"/> to
/// let the editor use its default.
/// </param>
public sealed record LanguageLinkedEditingRanges(
    IReadOnlyList<LanguageRange> Ranges,
    string? WordPattern);
