namespace Assimalign.Viu.LanguageService;

/// <summary>One occurrence of the symbol under the caret within the same document. [V01.01.12.07]</summary>
/// <param name="Range">The zero-based authored range of the occurrence.</param>
/// <param name="Kind">Whether the occurrence declares the symbol or reads it.</param>
public readonly record struct LanguageDocumentHighlight(
    LanguageRange Range,
    LanguageDocumentHighlightKind Kind);
