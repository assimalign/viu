using System.Collections.Generic;

namespace Assimalign.Viu.LanguageService;

/// <summary>
/// The callable signatures that apply at a position inside an argument list, with the one and the
/// parameter the caret is on. [V01.01.12.07]
/// </summary>
/// <param name="Signatures">
/// Every overload the call could bind to, in declaration order. Never empty: a position with no
/// applicable signature reports no help at all rather than an empty one.
/// </param>
/// <param name="ActiveSignature">
/// The zero-based index into <paramref name="Signatures"/> of the overload the compiler chose, or the
/// first overload with enough parameters for the arguments written so far when none was chosen.
/// </param>
/// <param name="ActiveParameter">
/// The zero-based index of the argument the caret is in — the number of top-level commas before it.
/// It may exceed the active signature's parameter count while the author is still typing.
/// </param>
public sealed record LanguageSignatureHelp(
    IReadOnlyList<LanguageSignature> Signatures,
    int ActiveSignature,
    int ActiveParameter);
