using System.Collections.Generic;
using System.Linq;

using Shouldly;

using Xunit;

namespace Assimalign.Viu.LanguageService.Tests;

/// <summary>
/// Pins the semantic quick fixes ([V01.01.12.07]): a missing type offers the namespaces that declare
/// it as <c>using</c> directives in the script block, and an event binding naming a handler the
/// component does not declare offers to create it. Fixes come from the live compilation, so they
/// answer the diagnostic the editor shows.
/// </summary>
public class SemanticCodeFixTests
{
    [Fact]
    public void GetCodeActions_MissingTypeInScript_AddsUsingAfterTheLastUsing()
    {
        const string source =
            "@script {\n" +
            "    using System.Collections.Generic;\n" +
            "\n" +
            "    private StringBuilder Builder { get; } = new();\n" +
            "}\n";

        var action = Fix(source, 3, "    private Str".Length)
            .Single(candidate => candidate.Title == "using System.Text;");

        action.IsPreferred.ShouldBeTrue();
        action.Diagnostics.ShouldHaveSingleItem().Code.ShouldBe("CS0246");
        Apply(source, action.Edits).ShouldBe(
            "@script {\n" +
            "    using System.Collections.Generic;\n" +
            "    using System.Text;\n" +
            "\n" +
            "    private StringBuilder Builder { get; } = new();\n" +
            "}\n");
    }

    [Fact]
    public void GetCodeActions_MissingTypeWithoutUsings_InsertsAtTheTopOfTheScript()
    {
        const string source =
            "@script {\n" +
            "    private StringBuilder Builder { get; } = new();\n" +
            "}\n";

        var action = Fix(source, 1, "    private Str".Length)
            .Single(candidate => candidate.Title == "using System.Text;");

        Apply(source, action.Edits).ShouldBe(
            "@script {\n" +
            "    using System.Text;\n" +
            "\n" +
            "    private StringBuilder Builder { get; } = new();\n" +
            "}\n");
    }

    [Fact]
    public void GetCodeActions_MissingGenericType_ResolvesTheNameBeforeTypeArguments()
    {
        const string source =
            "@script {\n" +
            "    private List<int> Items { get; } = new();\n" +
            "}\n";

        Fix(source, 1, "    private Li".Length)
            .ShouldContain(candidate => candidate.Title == "using System.Collections.Generic;");
    }

    [Fact]
    public void GetCodeActions_UndeclaredEventHandler_CreatesItAsTheLastMember()
    {
        const string source =
            "<template>\n" +
            "  <button @click=\"OnSave\">Save</button>\n" +
            "</template>\n" +
            "@script {\n" +
            "    public int Count { get; set; }\n" +
            "}\n";

        var action = Fix(source, 1, "  <button @click=\"On".Length)
            .Single(candidate => candidate.Title == "Create handler 'OnSave'");

        action.IsPreferred.ShouldBeTrue();
        var result = Apply(source, action.Edits);
        result.ShouldBe(
            "<template>\n" +
            "  <button @click=\"OnSave\">Save</button>\n" +
            "</template>\n" +
            "@script {\n" +
            "    public int Count { get; set; }\n" +
            "\n" +
            "    private void OnSave()\n" +
            "    {\n" +
            "    }\n" +
            "}\n");

        // The created handler binds: the fixed document has no diagnostics left.
        var service = Open(result);
        service.GetDiagnostics(ScriptSemanticFixture.DocumentUri).ShouldBeEmpty();
    }

    [Fact]
    public void GetCodeActions_UndeclaredNameInInterpolation_OffersNoHandler()
    {
        // `{{ Missing }}` is a value, not an event binding: creating a void method would not fix it.
        const string source =
            "<template>\n" +
            "  <p>{{ Missing }}</p>\n" +
            "</template>\n" +
            "@script {\n" +
            "    public int Count { get; set; }\n" +
            "}\n";

        Fix(source, 1, "  <p>{{ Mis".Length)
            .ShouldNotContain(candidate => candidate.Title.StartsWith("Create handler"));
    }

    [Fact]
    public void GetCodeActions_RangeAwayFromTheDiagnostic_OffersNothing()
    {
        const string source =
            "@script {\n" +
            "    public int Count { get; set; }\n" +
            "    private StringBuilder Builder { get; } = new();\n" +
            "}\n";

        Fix(source, 1, "    public int Co".Length).ShouldBeEmpty();
    }

    [Fact]
    public void GetCodeActions_WithoutAProjectContext_OffersNoSemanticFixes()
    {
        const string source =
            "@script {\n" +
            "    private StringBuilder Builder { get; } = new();\n" +
            "}\n";
        var service = LanguageServices.Create();
        service.OpenDocument(ScriptSemanticFixture.DocumentUri, source, 1);
        var position = new LanguagePosition(1, "    private Str".Length);

        service.GetCodeActions(ScriptSemanticFixture.DocumentUri, new LanguageRange(position, position))
            .ShouldBeEmpty();
    }

    private static ILanguageService Open(string source)
    {
        var service = LanguageServices.Create();
        service.ShouldBeAssignableTo<IScriptSemanticLanguageService>()
            .ConfigureProjectContext(ScriptSemanticFixture.DocumentUri, ScriptSemanticFixture.CreateContext());
        service.OpenDocument(ScriptSemanticFixture.DocumentUri, source, 1);
        return service;
    }

    private static IReadOnlyList<LanguageCodeAction> Fix(string source, int line, int character)
    {
        var position = new LanguagePosition(line, character);
        return Open(source).GetCodeActions(
            ScriptSemanticFixture.DocumentUri,
            new LanguageRange(position, position));
    }

    private static string Apply(string text, IReadOnlyList<LanguageTextEdit> edits)
    {
        var lineStarts = new List<int> { 0 };
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == '\n')
            {
                lineStarts.Add(index + 1);
            }
        }

        foreach (var edit in edits.OrderByDescending(edit => edit.Range.Start.Line)
                     .ThenByDescending(edit => edit.Range.Start.Character))
        {
            var start = lineStarts[edit.Range.Start.Line] + edit.Range.Start.Character;
            var end = lineStarts[edit.Range.End.Line] + edit.Range.End.Character;
            text = text.Substring(0, start) + edit.NewText + text.Substring(end);
        }

        return text;
    }
}
