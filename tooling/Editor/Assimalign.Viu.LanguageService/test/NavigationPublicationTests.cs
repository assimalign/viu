using System;
using System.Collections.Generic;
using System.Linq;

using Shouldly;

using Xunit;

namespace Assimalign.Viu.LanguageService.Tests;

/// <summary>
/// Pins signature help, find references, document highlights, rename, and linked tag editing
/// ([V01.01.12.07]). Every reported range is an authored one, carried back through the same
/// <c>#line</c> map definition uses; an occurrence that lives only in generated scaffold is omitted.
/// </summary>
public class NavigationPublicationTests
{
    private const string SiblingFilePath = "C:/workspace/App/Capability.cs";

    private const string SiblingSource =
        "namespace Test.App;\n" +
        "\n" +
        "public sealed class Capability\n" +
        "{\n" +
        "    public string Label { get; set; } = \"\";\n" +
        "}\n";

    private const string ButtonFilePath = "C:/workspace/App/Button.viu";

    private const string ButtonComponentSource =
        "<template>\n" +
        "  <button>{{ Label }}</button>\n" +
        "</template>\n" +
        "@script {\n" +
        "    using Assimalign.Viu.Components;\n" +
        "\n" +
        "    [Parameter(IsRequired = true)]\n" +
        "    public string Label { get; set; } = string.Empty;\n" +
        "}\n";

    [Fact]
    public void GetSignatureHelp_InsideScriptInvocation_ReportsOverloadsAndActiveParameter()
    {
        const string source =
            "@script {\n" +
            "    /// <summary>Moves the selection.</summary>\n" +
            "    /// <param name=\"index\">The row to select.</param>\n" +
            "    /// <param name=\"focus\">Whether to focus it.</param>\n" +
            "    public void Select(int index, bool focus) { }\n" +
            "    public void Select(int index) { }\n" +
            "    public void Run() { Select(1, ); }\n" +
            "}\n";

        var help = Open(source).GetSignatureHelp(
            ScriptSemanticFixture.DocumentUri,
            new LanguagePosition(6, "    public void Run() { Select(1, ".Length));

        help.ShouldNotBeNull();
        help.Signatures.Count.ShouldBe(2);
        help.ActiveParameter.ShouldBe(1);
        var active = help.Signatures[help.ActiveSignature];
        active.Label.ShouldBe("void Select(int index, bool focus)");
        active.Documentation.ShouldBe("Moves the selection.");
        active.Parameters[1].Label.ShouldBe("bool focus");
        active.Parameters[1].Documentation.ShouldBe("Whether to focus it.");
        active.Label.Substring(active.Parameters[1].LabelStart, active.Parameters[1].Label.Length)
            .ShouldBe("bool focus");
    }

    [Fact]
    public void GetSignatureHelp_InsideTemplateExpressionCall_BindsInTheRenderBody()
    {
        const string source =
            "<template>\n" +
            "  <p>{{ Format(Count) }}</p>\n" +
            "</template>\n" +
            "@script {\n" +
            "    public int Count { get; set; }\n" +
            "    public string Format(int value) => value.ToString();\n" +
            "}\n";

        var help = Open(source).GetSignatureHelp(
            ScriptSemanticFixture.DocumentUri,
            new LanguagePosition(1, "  <p>{{ Format(Co".Length));

        help.ShouldNotBeNull();
        help.Signatures.ShouldHaveSingleItem().Label.ShouldBe("string Format(int value)");
        help.ActiveParameter.ShouldBe(0);
    }

    [Fact]
    public void GetSignatureHelp_LaterArgumentOfTemplateCall_CountsAuthoredCommas()
    {
        // `Count` is rewritten to a component access in the render body, so the caret on the second
        // argument has no direct image; the active parameter still comes from the authored commas.
        const string source =
            "<template>\n" +
            "  <p>{{ Pair(Count, Name) }}</p>\n" +
            "</template>\n" +
            "@script {\n" +
            "    public int Count { get; set; }\n" +
            "    public string Name { get; set; } = \"\";\n" +
            "    public string Pair(int number, string text) => text;\n" +
            "}\n";

        var help = Open(source).GetSignatureHelp(
            ScriptSemanticFixture.DocumentUri,
            new LanguagePosition(1, "  <p>{{ Pair(Count, Na".Length));

        help.ShouldNotBeNull();
        help.ActiveParameter.ShouldBe(1);
    }

    [Fact]
    public void GetSignatureHelp_OutsideAnyArgumentList_ReportsNothing()
    {
        const string source =
            "@script {\n" +
            "    public int Count { get; set; }\n" +
            "}\n";

        Open(source).GetSignatureHelp(
                ScriptSemanticFixture.DocumentUri,
                new LanguagePosition(1, "    public int Co".Length))
            .ShouldBeNull();
    }

    [Fact]
    public void GetReferences_ScriptMember_FindsScriptAndTemplateUses()
    {
        const string source =
            "<template>\n" +
            "  <p>{{ Count }}</p>\n" +
            "</template>\n" +
            "@script {\n" +
            "    public int Count { get; set; }\n" +
            "    public void Increment() => Count++;\n" +
            "}\n";

        var references = Open(source).GetReferences(
            ScriptSemanticFixture.DocumentUri,
            new LanguagePosition(4, "    public int Co".Length),
            includeDeclaration: true);

        references.Select(reference => reference.Range.Start).ShouldBe(
        [
            new LanguagePosition(1, "  <p>{{ ".Length),
            new LanguagePosition(4, "    public int ".Length),
            new LanguagePosition(5, "    public void Increment() => ".Length),
        ]);
        references.ShouldAllBe(reference =>
            reference.FilePath == ScriptSemanticFixture.DocumentFilePath);
    }

    [Fact]
    public void GetReferences_WithoutDeclaration_OmitsTheDeclaringName()
    {
        const string source =
            "@script {\n" +
            "    public int Count { get; set; }\n" +
            "    public int Read() => Count;\n" +
            "}\n";

        var reference = Open(source).GetReferences(
                ScriptSemanticFixture.DocumentUri,
                new LanguagePosition(1, "    public int Co".Length),
                includeDeclaration: false)
            .ShouldHaveSingleItem();

        reference.Range.Start.ShouldBe(new LanguagePosition(2, "    public int Read() => ".Length));
    }

    [Fact]
    public void GetReferences_TypeFromPlainSibling_ReportsTheSiblingDeclarationUntranslated()
    {
        const string source =
            "@script {\n" +
            "    public Capability Item { get; set; } = new();\n" +
            "}\n";

        var references = Open(
                source,
                new LanguageProjectSourceDocument(SiblingFilePath, SiblingSource, IsComponent: false))
            .GetReferences(
                ScriptSemanticFixture.DocumentUri,
                new LanguagePosition(1, "    public Cap".Length),
                includeDeclaration: true);

        references.ShouldContain(reference =>
            reference.FilePath == SiblingFilePath &&
            reference.Range.Start == new LanguagePosition(2, "public sealed class ".Length));
        references.ShouldContain(reference =>
            reference.FilePath == ScriptSemanticFixture.DocumentFilePath &&
            reference.Range.Start == new LanguagePosition(1, "    public ".Length));
    }

    [Fact]
    public void GetDocumentHighlights_ScriptMember_MarksTheDeclarationAsWrite()
    {
        const string source =
            "@script {\n" +
            "    public int Count { get; set; }\n" +
            "    public int Read() => Count;\n" +
            "}\n";

        var highlights = Open(source).GetDocumentHighlights(
            ScriptSemanticFixture.DocumentUri,
            new LanguagePosition(2, "    public int Read() => Co".Length));

        highlights.Count.ShouldBe(2);
        highlights[0].Kind.ShouldBe(LanguageDocumentHighlightKind.Write);
        highlights[1].Kind.ShouldBe(LanguageDocumentHighlightKind.Read);
    }

    [Fact]
    public void GetDocumentHighlights_TemplateTagName_HighlightsBothTagsWithoutSemantics()
    {
        const string source =
            "<template>\n" +
            "  <section><p>x</p></section>\n" +
            "</template>\n";
        var service = LanguageServices.Create();
        service.OpenDocument(ScriptSemanticFixture.DocumentUri, source, 1);

        var highlights = service.GetDocumentHighlights(
            ScriptSemanticFixture.DocumentUri,
            new LanguagePosition(1, "  <sec".Length));

        highlights.Select(highlight => highlight.Range.Start.Character).ShouldBe(
            ["  <".Length, "  <section><p>x</p></".Length]);
        highlights.ShouldAllBe(highlight => highlight.Kind == LanguageDocumentHighlightKind.Text);
    }

    [Fact]
    public void PrepareRename_ScriptMember_ReportsTheAuthoredName()
    {
        const string source =
            "@script {\n" +
            "    public int Count { get; set; }\n" +
            "}\n";

        var target = Open(source).PrepareRename(
            ScriptSemanticFixture.DocumentUri,
            new LanguagePosition(1, "    public int Co".Length));

        target.ShouldNotBeNull();
        target.Placeholder.ShouldBe("Count");
        target.Range.ShouldBe(new LanguageRange(
            new LanguagePosition(1, "    public int ".Length),
            new LanguagePosition(1, "    public int Count".Length)));
    }

    [Fact]
    public void PrepareRename_SymbolFromMetadata_IsRefused()
    {
        const string source =
            "@script {\n" +
            "    public string Text { get; set; } = \"\";\n" +
            "}\n";

        Open(source).PrepareRename(
                ScriptSemanticFixture.DocumentUri,
                new LanguagePosition(1, "    public str".Length))
            .ShouldBeNull();
    }

    [Fact]
    public void GetRenameEdits_ScriptMember_EditsScriptAndTemplateTogether()
    {
        const string source =
            "<template>\n" +
            "  <p>{{ Count }}</p>\n" +
            "</template>\n" +
            "@script {\n" +
            "    public int Count { get; set; }\n" +
            "    public void Increment() => Count++;\n" +
            "}\n";

        var result = Open(source).GetRenameEdits(
            ScriptSemanticFixture.DocumentUri,
            new LanguagePosition(4, "    public int Co".Length),
            "Total");

        result.FailureReason.ShouldBeNull();
        var file = result.Changes.ShouldHaveSingleItem();
        file.FilePath.ShouldBe(ScriptSemanticFixture.DocumentFilePath);
        Apply(source, file.Edits).ShouldBe(source.Replace("Count", "Total", StringComparison.Ordinal));
    }

    [Fact]
    public void GetRenameEdits_SiblingTypeMember_EditsTheSiblingFileAndTheTemplate()
    {
        const string source =
            "<template>\n" +
            "  <article v-for=\"item in Items\">{{ item.Label }}</article>\n" +
            "</template>\n" +
            "@script {\n" +
            "using System.Collections.Generic;\n" +
            "\n" +
            "public IReadOnlyList<Capability> Items { get; } = new List<Capability>();\n" +
            "}\n";

        var result = Open(
                source,
                new LanguageProjectSourceDocument(SiblingFilePath, SiblingSource, IsComponent: false))
            .GetRenameEdits(
                ScriptSemanticFixture.DocumentUri,
                new LanguagePosition(1, "  <article v-for=\"item in Items\">{{ item.La".Length),
                "Title");

        result.FailureReason.ShouldBeNull();
        result.Changes.Count.ShouldBe(2);
        var live = result.Changes.Single(change => change.FilePath == ScriptSemanticFixture.DocumentFilePath);
        Apply(source, live.Edits).ShouldContain("{{ item.Title }}");
        var sibling = result.Changes.Single(change => change.FilePath == SiblingFilePath);
        Apply(SiblingSource, sibling.Edits).ShouldContain("public string Title { get; set; }");
    }

    [Fact]
    public void GetRenameEdits_InvalidIdentifier_IsRefusedWithAReason()
    {
        const string source =
            "@script {\n" +
            "    public int Count { get; set; }\n" +
            "}\n";

        var result = Open(source).GetRenameEdits(
            ScriptSemanticFixture.DocumentUri,
            new LanguagePosition(1, "    public int Co".Length),
            "class");

        result.Changes.ShouldBeEmpty();
        result.FailureReason.ShouldNotBeNull();
    }

    [Fact]
    public void GetRenameEdits_ComponentClass_IsRefusedBecauseTheFileNamesIt()
    {
        const string source =
            "@script {\n" +
            "    public Button Card { get; set; } = new();\n" +
            "}\n";

        var result = Open(
                source,
                new LanguageProjectSourceDocument(ButtonFilePath, ButtonComponentSource, IsComponent: true))
            .GetRenameEdits(
                ScriptSemanticFixture.DocumentUri,
                new LanguagePosition(1, "    public Bu".Length),
                "Pill");

        result.Changes.ShouldBeEmpty();
        result.FailureReason.ShouldNotBeNull();
        result.FailureReason.ShouldContain("file");
    }

    [Fact]
    public void GetRenameEdits_ComponentParameter_IsRefusedBecauseTemplatesBindItByName()
    {
        // A parent passes a parameter as `Label="Save"`, which the render body carries as a string
        // key rather than a symbol reference; renaming only the C# would silently break every parent.
        const string source =
            "@script {\n" +
            "    using Assimalign.Viu.Components;\n" +
            "\n" +
            "    [Parameter]\n" +
            "    public string Caption { get; set; } = string.Empty;\n" +
            "}\n";

        var service = Open(source);
        var position = new LanguagePosition(4, "    public string Cap".Length);

        service.PrepareRename(ScriptSemanticFixture.DocumentUri, position).ShouldBeNull();
        var result = service.GetRenameEdits(ScriptSemanticFixture.DocumentUri, position, "Title");
        result.Changes.ShouldBeEmpty();
        result.FailureReason!.ShouldContain("parameter");
    }

    [Theory]
    [InlineData("  <sec")]
    [InlineData("  <section><p>x</p></sec")]
    public void GetLinkedEditingRanges_OnEitherTagName_LinksOpeningAndClosingNames(string prefix)
    {
        const string source =
            "<template>\n" +
            "  <section><p>x</p></section>\n" +
            "</template>\n";
        var service = LanguageServices.Create();
        service.OpenDocument(ScriptSemanticFixture.DocumentUri, source, 1);

        var ranges = service.GetLinkedEditingRanges(
            ScriptSemanticFixture.DocumentUri,
            new LanguagePosition(1, prefix.Length));

        ranges.ShouldNotBeNull();
        ranges.Ranges.ShouldBe(
        [
            new LanguageRange(new LanguagePosition(1, 3), new LanguagePosition(1, 3 + "section".Length)),
            new LanguageRange(
                new LanguagePosition(1, "  <section><p>x</p></".Length),
                new LanguagePosition(1, "  <section><p>x</p></section".Length)),
        ]);
    }

    [Fact]
    public void GetLinkedEditingRanges_QuotedGreaterThanAndNestedSameName_PairsTheRightTags()
    {
        // A '>' inside a quoted directive value never ends a tag, and a nested element of the same
        // name pairs with its own closing tag rather than the outer one.
        const string source =
            "<template>\n" +
            "  <div v-if=\"Count > 1\"><div></div></div>\n" +
            "</template>\n";
        var service = LanguageServices.Create();
        service.OpenDocument(ScriptSemanticFixture.DocumentUri, source, 1);

        var ranges = service.GetLinkedEditingRanges(
            ScriptSemanticFixture.DocumentUri,
            new LanguagePosition(1, "  <d".Length));

        ranges.ShouldNotBeNull();
        ranges.Ranges[1].Start.Character.ShouldBe("  <div v-if=\"Count > 1\"><div></div></".Length);
    }

    [Theory]
    [InlineData("<template>\n  <br><img src=\"a\" />\n</template>\n", "  <b")]
    [InlineData("<template>\n  <Card />\n</template>\n", "  <Ca")]
    [InlineData("<template>\n  <!-- <p> --></p>\n</template>\n", "  <!-- <p")]
    public void GetLinkedEditingRanges_VoidSelfClosingOrCommentedTags_ReportNothing(string source, string prefix)
    {
        var service = LanguageServices.Create();
        service.OpenDocument(ScriptSemanticFixture.DocumentUri, source, 1);

        service.GetLinkedEditingRanges(
                ScriptSemanticFixture.DocumentUri,
                new LanguagePosition(1, prefix.Length))
            .ShouldBeNull();
    }

    [Fact]
    public void NavigationFeatures_WithoutAProjectContext_ReportNothing()
    {
        const string source =
            "@script {\n" +
            "    public int Count { get; set; }\n" +
            "    public int Read() => Count;\n" +
            "}\n";
        var service = LanguageServices.Create();
        service.OpenDocument(ScriptSemanticFixture.DocumentUri, source, 1);
        var position = new LanguagePosition(2, "    public int Read() => Co".Length);

        service.GetReferences(ScriptSemanticFixture.DocumentUri, position, includeDeclaration: true)
            .ShouldBeEmpty();
        service.PrepareRename(ScriptSemanticFixture.DocumentUri, position).ShouldBeNull();
        service.GetRenameEdits(ScriptSemanticFixture.DocumentUri, position, "Total")
            .FailureReason.ShouldNotBeNull();
    }

    private static ILanguageService Open(string source, params LanguageProjectSourceDocument[] siblings)
    {
        var service = LanguageServices.Create();
        service.ShouldBeAssignableTo<IScriptSemanticLanguageService>()
            .ConfigureProjectContext(
                ScriptSemanticFixture.DocumentUri,
                ScriptSemanticFixture.CreateContext(siblings));
        service.OpenDocument(ScriptSemanticFixture.DocumentUri, source, 1);
        return service;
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

        foreach (var edit in edits
                     .OrderByDescending(edit => edit.Range.Start.Line)
                     .ThenByDescending(edit => edit.Range.Start.Character))
        {
            var start = lineStarts[edit.Range.Start.Line] + edit.Range.Start.Character;
            var end = lineStarts[edit.Range.End.Line] + edit.Range.End.Character;
            text = text.Substring(0, start) + edit.NewText + text.Substring(end);
        }

        return text;
    }
}
