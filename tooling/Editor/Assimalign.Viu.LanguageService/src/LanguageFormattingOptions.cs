namespace Assimalign.Viu.LanguageService;

/// <summary>
/// The editor's formatting preferences for one document-formatting request ([V01.01.12.07]). The
/// values are the editor's defaults: an <c>.editorconfig</c> setting that applies to the document
/// overrides each of them, so a repository's checked-in style wins over a single developer's editor.
/// </summary>
/// <param name="IndentSize">The number of columns one indentation level occupies. Must be positive.</param>
/// <param name="InsertSpaces">
/// <see langword="true"/> to indent with spaces; <see langword="false"/> to indent with tab
/// characters, each covering <paramref name="IndentSize"/> columns.
/// </param>
public sealed record LanguageFormattingOptions(int IndentSize, bool InsertSpaces)
{
    /// <summary>
    /// Whether the document should end with exactly one line break. <see langword="null"/> when the
    /// editor did not say, in which case the formatter ends the document with one line break.
    /// </summary>
    public bool? InsertFinalNewline { get; init; }

    /// <summary>
    /// Whether whitespace at the end of a line is removed. <see langword="null"/> when the editor did
    /// not say, in which case the formatter removes it.
    /// </summary>
    public bool? TrimTrailingWhitespace { get; init; }
}
