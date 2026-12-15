using System.Collections.Generic;

namespace Assimalign.Viu.LanguageService;

/// <summary>One callable signature offered by signature help. [V01.01.12.07]</summary>
/// <param name="Label">The signature as the author would read it, such as <c>void Select(int index, bool focus)</c>.</param>
/// <param name="Documentation">The Markdown documentation summary, or <see langword="null"/> when the symbol documents nothing.</param>
/// <param name="Parameters">The signature's parameters in declaration order.</param>
public sealed record LanguageSignature(
    string Label,
    string? Documentation,
    IReadOnlyList<LanguageSignatureParameter> Parameters);
