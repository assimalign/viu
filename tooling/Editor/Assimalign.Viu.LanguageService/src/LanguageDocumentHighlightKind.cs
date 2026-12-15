namespace Assimalign.Viu.LanguageService;

/// <summary>
/// How a <see cref="LanguageDocumentHighlight"/> touches its symbol. The numeric values are the
/// Language Server Protocol's <c>DocumentHighlightKind</c> values, so a host forwards them unchanged.
/// <see href="https://microsoft.github.io/language-server-protocol/specifications/lsp/3.17/specification/#documentHighlightKind">Language Server Protocol 3.17, DocumentHighlightKind</see>.
/// [V01.01.12.07]
/// </summary>
public enum LanguageDocumentHighlightKind
{
    /// <summary>A textual occurrence with no read or write meaning, such as a tag name.</summary>
    Text = 1,

    /// <summary>A use of the symbol.</summary>
    Read = 2,

    /// <summary>The symbol's declaration.</summary>
    Write = 3,
}
