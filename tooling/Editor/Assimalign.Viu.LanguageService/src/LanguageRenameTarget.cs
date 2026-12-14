namespace Assimalign.Viu.LanguageService;

/// <summary>The authored name a rename would replace, and the text to prefill the editor with. [V01.01.12.07]</summary>
/// <param name="Range">The zero-based authored range of the name under the caret.</param>
/// <param name="Placeholder">The symbol's current name.</param>
public sealed record LanguageRenameTarget(LanguageRange Range, string Placeholder);
