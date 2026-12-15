namespace Assimalign.Viu.LanguageService;

/// <summary>The kinds of <see cref="ScriptCodeFix"/>. [V01.01.12.07]</summary>
internal enum ScriptCodeFixKind
{
    /// <summary>Add a <c>using</c> directive for a namespace that declares the missing type.</summary>
    AddUsing,

    /// <summary>Create a parameterless <c>void</c> handler method that a template event binding names.</summary>
    CreateHandler,
}
