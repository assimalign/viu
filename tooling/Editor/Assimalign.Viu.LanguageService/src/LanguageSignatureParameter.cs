namespace Assimalign.Viu.LanguageService;

/// <summary>One parameter of a <see cref="LanguageSignature"/>. [V01.01.12.07]</summary>
/// <param name="Label">The parameter's text, such as <c>int index</c>.</param>
/// <param name="LabelStart">
/// The zero-based offset of <paramref name="Label"/> inside the owning signature's label. Hosts that
/// can highlight by offset use it, because a parameter's text may occur more than once in a label.
/// </param>
/// <param name="Documentation">The parameter's documentation, or <see langword="null"/> when none is declared.</param>
public sealed record LanguageSignatureParameter(
    string Label,
    int LabelStart,
    string? Documentation);
