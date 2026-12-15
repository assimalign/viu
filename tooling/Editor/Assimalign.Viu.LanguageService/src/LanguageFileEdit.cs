using System.Collections.Generic;

namespace Assimalign.Viu.LanguageService;

/// <summary>The text edits one operation applies to one file. [V01.01.12.07]</summary>
/// <param name="FilePath">The absolute path of the file the edits apply to.</param>
/// <param name="Edits">
/// Non-overlapping edits in authored coordinates, ordered by position. Every range addresses text the
/// author wrote; generated scaffold is never edited.
/// </param>
public sealed record LanguageFileEdit(string FilePath, IReadOnlyList<LanguageTextEdit> Edits);
