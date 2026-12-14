using System.Collections.Generic;

namespace Assimalign.Viu.LanguageService;

/// <summary>The outcome of a rename request: the edits to apply, or why none can be. [V01.01.12.07]</summary>
/// <param name="Changes">The per-file edits, empty when <paramref name="FailureReason"/> is set.</param>
/// <param name="FailureReason">
/// A sentence the editor can show the author when the rename is refused — an invalid identifier, a
/// symbol declared outside the project's source — or <see langword="null"/> when it succeeded.
/// </param>
public sealed record LanguageRenameResult(
    IReadOnlyList<LanguageFileEdit> Changes,
    string? FailureReason);
