namespace Assimalign.Viu.LanguageService;

/// <summary>
/// One fix the semantic engine found for a compiler diagnostic, before it is turned into edits
/// ([V01.01.12.07]). The engine knows what is wrong; the language service knows the container's
/// layout, so it decides where the edit lands.
/// </summary>
/// <param name="Diagnostic">The authored diagnostic the fix resolves.</param>
/// <param name="Kind">Which fix this is.</param>
/// <param name="Name">The namespace to import, or the handler method to create.</param>
internal sealed record ScriptCodeFix(LanguageDiagnostic Diagnostic, ScriptCodeFixKind Kind, string Name);
