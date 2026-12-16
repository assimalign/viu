using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using Shouldly;

using Xunit;

namespace Assimalign.Viu.LanguageService.Tests;

/// <summary>
/// Pins <c>.viu</c> document formatting ([V01.01.12.07]): the edits change whitespace only, formatting
/// is idempotent, <c>@script</c> C# follows Roslyn's formatter one level inside the block, the template
/// and CSS style blocks are re-indented without reflowing, and the container keeps exactly one blank
/// line between blocks and one final line break.
/// </summary>
public class DocumentFormattingTests
{
    private const string DocumentUri = "file:///C:/workspace/App/Card.viu";

    private static readonly LanguageFormattingOptions FourSpaces = new(4, InsertSpaces: true);

    public static IEnumerable<object[]> Fixtures()
    {
        yield return ["<template>\n  <p>{{ Count }}</p>\n</template>\n\n@script {\nprivate   int Count;\n}\n"];
        yield return ["@script {\n  using   System;\nusing System.Linq;\n\n        public int[] Values = new[]{1,2,3};\n    public int Total()=>Values.Sum( );\n}\n\n\n\n<style>\n.a { color: red; }\n</style>   \n\n"];
        yield return ["\n\n<template>\n<div>\n        <span>x</span>\n</div>\n</template>\n<!-- kept -->\n@script {\n    private void OnClick()\n    {\n    if (true){\n    }\n    }\n}"];
        yield return ["@script {\n    private string text = @\"a\n      b\";\n    private string raw = \"\"\"\n        keep   this\n        \"\"\";\n}\n"];
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void GetFormattingEdits_AnyDocument_ChangesWhitespaceOnly(string source)
    {
        var formatted = Format(source);

        Strip(formatted).ShouldBe(Strip(source));
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void GetFormattingEdits_FormattedDocument_ReturnsNoEdits(string source)
    {
        var once = Format(source);

        Edits(once).ShouldBeEmpty();
    }

    [Fact]
    public void GetFormattingEdits_ScriptMembers_FollowRoslynOneLevelInsideTheBlock()
    {
        var formatted = Format("@script {\nprivate   int count;\nvoid Increment( ){count++;}\n}\n");

        formatted.ShouldBe("@script {\n    private int count;\n    void Increment() { count++; }\n}\n");
    }

    [Fact]
    public void GetFormattingEdits_ScriptUsings_IndentOneLevelAndKeepTheirLine()
    {
        var formatted = Format("@script {\nusing   System;\n        using System.Linq;\n\nprivate int[] values = [];\n}\n");

        formatted.ShouldBe("@script {\n    using System;\n    using System.Linq;\n\n    private int[] values = [];\n}\n");
    }

    [Fact]
    public void GetFormattingEdits_MultiLineMembers_IndentBodiesByBraceDepth()
    {
        // A brace at column 0 would end the @script block (FORMAT.md section 3.2), so the input indents
        // its braces by one space; everything else starts at column 0.
        var formatted = Format("@script {\nprivate void OnClick()\n {\nif (enabled)\n {\ncount++;\n }\n }\n}\n");

        formatted.ShouldBe(
            "@script {\n    private void OnClick()\n    {\n        if (enabled)\n        {\n            count++;\n        }\n    }\n}\n");
    }

    [Fact]
    public void GetFormattingEdits_StringLiterals_AreNeverChanged()
    {
        const string source = "@script {\nprivate string text = @\"a\n      b\";\n}\n";

        var formatted = Format(source);

        formatted.ShouldBe("@script {\n    private string text = @\"a\n      b\";\n}\n");
    }

    [Fact]
    public void GetFormattingEdits_Container_KeepsOneBlankLineBetweenBlocksAndOneFinalLineBreak()
    {
        var formatted = Format("\n\n<template>\n    <p>a</p>\n</template>   \n\n\n\n@script {\n    private int count;\n}\n\n\n<style>\n.a { color: red; }\n</style>");

        formatted.ShouldBe("<template>\n    <p>a</p>\n</template>\n\n@script {\n    private int count;\n}\n\n<style>\n    .a { color: red; }\n</style>\n");
    }

    [Fact]
    public void GetFormattingEdits_ContainerComment_IsKeptExactly()
    {
        const string source = "<template>\n    <p>a</p>\n</template>\n<!-- keep   this -->\n\n\n@script {\n    private int count;\n}\n";

        Format(source).ShouldBe(source);
    }

    [Fact]
    public void GetFormattingEdits_Template_IndentsByElementDepth()
    {
        var formatted = Format("<template>\n<div>\n<span>x</span>\n  </div>\n</template>\n");

        formatted.ShouldBe("<template>\n    <div>\n        <span>x</span>\n    </div>\n</template>\n");
    }

    [Fact]
    public void GetFormattingEdits_TemplateWrappedAttributes_IndentOneLevelPastTheirTag()
    {
        var formatted = Format(
            "<template>\n<button\ntype=\"button\"\n      @click=\"Increment\">\nGo\n</button>\n<Card\n:title=\"Title\"\n/>\n</template>\n");

        formatted.ShouldBe(
            "<template>\n    <button\n        type=\"button\"\n        @click=\"Increment\">\n        Go\n    </button>\n    <Card\n        :title=\"Title\"\n    />\n</template>\n");
    }

    [Fact]
    public void GetFormattingEdits_TemplateVoidAndSelfClosingElements_OpenNoLevel()
    {
        var formatted = Format("<template>\n<div>\n<img src=\"a.png\">\n<br>\n<Card />\n<p>x</p>\n</div>\n</template>\n");

        formatted.ShouldBe(
            "<template>\n    <div>\n        <img src=\"a.png\">\n        <br>\n        <Card />\n        <p>x</p>\n    </div>\n</template>\n");
    }

    [Fact]
    public void GetFormattingEdits_TemplatePreformattedText_IsNeverReindented()
    {
        var formatted = Format("<template>\n<div>\n<pre>\n  keep\n     this\n</pre>\n</div>\n</template>\n");

        formatted.ShouldBe("<template>\n    <div>\n        <pre>\n  keep\n     this\n</pre>\n    </div>\n</template>\n");
    }

    [Fact]
    public void GetFormattingEdits_TemplateCommentsExpressionsAndQuotedValues_KeepTheirInnerLines()
    {
        const string source =
            "<template>\n<div>\n<!-- a\n      b -->\n<p>{{ First +\n  Second }}</p>\n<p :class=\"{\n  active: IsActive }\">x</p>\n</div>\n</template>\n";

        var formatted = Format(source);

        formatted.ShouldBe(
            "<template>\n    <div>\n        <!-- a\n      b -->\n        <p>{{ First +\n  Second }}</p>\n        <p :class=\"{\n  active: IsActive }\">x</p>\n    </div>\n</template>\n");
    }

    [Fact]
    public void GetFormattingEdits_TemplateWithUnclosedElement_IsLeftAsWritten()
    {
        const string source = "<template>\n<div>\n<span>\n</div>\n</template>\n";

        Format(source).ShouldBe(source);
    }

    [Fact]
    public void GetFormattingEdits_TemplateTrailingWhitespace_IsRemoved()
    {
        Format("<template>\n    <p>a</p>   \n</template>\n").ShouldBe("<template>\n    <p>a</p>\n</template>\n");
    }

    [Fact]
    public void GetFormattingEdits_Style_IndentsByBraceDepthAndSpacesBracesAndColons()
    {
        var formatted = Format(
            "<style>\n.a{\ncolor:red;\n      }\n@media (min-width: 10px) {\n.b   {\nmargin : 0;\n}\n}\n</style>\n");

        formatted.ShouldBe(
            "<style>\n    .a {\n        color: red;\n    }\n    @media (min-width: 10px) {\n        .b {\n            margin: 0;\n        }\n    }\n</style>\n");
    }

    [Fact]
    public void GetFormattingEdits_Style_KeepsSelectorsCustomPropertiesStringsUrlsAndComments()
    {
        var formatted = Format(
            "<style>\n.a:hover{\n--gap:   4px;\nbackground: url(a   b.png);\ncontent:\"a  :  b\";\n/* keep   :  this */\n}\n</style>\n");

        formatted.ShouldBe(
            "<style>\n    .a:hover {\n        --gap:   4px;\n        background: url(a   b.png);\n        content: \"a  :  b\";\n        /* keep   :  this */\n    }\n</style>\n");
    }

    [Fact]
    public void GetFormattingEdits_StyleInAnotherLanguage_IsLeftAsWritten()
    {
        const string source = "<style lang=\"scss\">\n.a{\ncolor:red;\n}\n</style>\n";

        Format(source).ShouldBe(source);
    }

    [Fact]
    public void GetFormattingEdits_UseTabs_IndentsScriptWithTabs()
    {
        var formatted = Format("@script {\n    private int count;\n}\n", new LanguageFormattingOptions(4, InsertSpaces: false));

        formatted.ShouldBe("@script {\n\tprivate int count;\n}\n");
    }

    [Fact]
    public void GetFormattingEdits_CarriageReturnLineFeed_KeepsTheDocumentsLineBreaks()
    {
        var formatted = Format("<template>\r\n    <p>a</p>\r\n</template>\r\n@script {\r\nprivate int count;\r\n}");

        formatted.ShouldBe("<template>\r\n    <p>a</p>\r\n</template>\r\n\r\n@script {\r\n    private int count;\r\n}\r\n");
    }

    [Fact]
    public void GetFormattingEdits_FinalNewlineDisabled_LeavesTheDocumentEnd()
    {
        var formatted = Format(
            "@script {\n    private int count;\n}",
            FourSpaces with { InsertFinalNewline = false });

        formatted.ShouldBe("@script {\n    private int count;\n}");
    }

    [Fact]
    public void GetFormattingEdits_ScriptInAnotherLanguage_IsLeftAsWritten()
    {
        const string source = "@script lang=\"fsharp\" {\nlet   x = 1\n}\n";

        Format(source).ShouldBe(source);
    }

    [Fact]
    public void GetFormattingEdits_ColumnZeroBraceInsideScript_EndsTheBlockSoNothingIsFormatted()
    {
        // FORMAT.md section 3.2: the first '}' at column 0 closes @script. The method's own closing
        // brace therefore ends the block, the rest is a container error, and formatting declines.
        const string source = "@script {\nprivate void OnClick()\n{\ncount++;\n}\n}\n";

        Format(source).ShouldBe(source);
    }

    [Fact]
    public void GetFormattingEdits_DocumentWithContainerErrors_ReturnsNoEdits()
    {
        var service = Open("<template>\n<p>a</p>\n@script {\nprivate   int count;\n}\n");

        service.GetFormattingEdits(DocumentUri, FourSpaces).ShouldBeEmpty();
    }

    [Fact]
    public void GetFormattingEdits_VueDocument_ReturnsNoEdits()
    {
        const string uri = "file:///C:/workspace/App/Card.vue";
        var service = LanguageServices.Create();
        service.OpenDocument(uri, "<template>\n<p>a</p>\n</template>\n\n\n<script lang=\"csharp\">\nprivate   int count;\n</script>\n", 1);

        service.GetFormattingEdits(uri, FourSpaces).ShouldBeEmpty();
    }

    [Fact]
    public void GetFormattingEdits_RangeInTemplate_NeverTouchesTheScript()
    {
        const string source = "<template>\n<p>a</p>\n</template>\n@script {\nprivate   int count;\n}\n";
        var service = Open(source);

        var edits = service.GetFormattingEdits(
            DocumentUri,
            FourSpaces,
            new LanguageRange(new LanguagePosition(0, 0), new LanguagePosition(1, 3)));

        Apply(source, edits).ShouldBe("<template>\n    <p>a</p>\n</template>\n@script {\nprivate   int count;\n}\n");
    }

    [Fact]
    public void GetFormattingEdits_RangeOnOneScriptLine_FormatsOnlyThatLine()
    {
        const string source = "@script {\nprivate   int count;\nprivate   int total;\n}\n";
        var service = Open(source);

        var edits = service.GetFormattingEdits(
            DocumentUri,
            FourSpaces,
            new LanguageRange(new LanguagePosition(2, 0), new LanguagePosition(2, 5)));

        Apply(source, edits).ShouldBe("@script {\nprivate   int count;\n    private int total;\n}\n");
    }

    [Fact]
    public void GetFormattingEdits_EditorConfig_OverridesTheEditorAndFeedsCSharpRules()
    {
        var directory = Path.Combine(Path.GetTempPath(), "viu-format-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(
                Path.Combine(directory, ".editorconfig"),
                "root = true\n\n[*.viu]\nindent_style = space\nindent_size = 2\n\n[*.cs]\ncsharp_new_line_before_open_brace = none\n");
            var uri = new Uri(Path.Combine(directory, "Card.viu")).AbsoluteUri;
            const string source = "@script {\nprivate void OnClick()\n {\ncount++;\n }\n}\n";
            var service = LanguageServices.Create();
            service.OpenDocument(uri, source, 1);

            var formatted = Apply(source, service.GetFormattingEdits(uri, FourSpaces));

            formatted.ShouldBe("@script {\n  private void OnClick() {\n    count++;\n  }\n}\n");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("extensions/dotnet/Assimalign.Viu.Templates/content/viu-app/Counter.viu")]
    [InlineData("extensions/dotnet/Assimalign.Viu.Templates/content/viu-app/Components/Counter.viu")]
    public void GetFormattingEdits_ProjectTemplateOutput_IsAlreadyFormatted(string relativePath)
    {
        // What `dotnet new viu-app` produces is the house style, so formatting it must change nothing.
        var source = File.ReadAllText(FindRepositoryFile(relativePath)).Replace("\r\n", "\n");

        Edits(source).ShouldBeEmpty();
    }

    private static string Format(string source, LanguageFormattingOptions? options = null)
        => Apply(source, Open(source).GetFormattingEdits(DocumentUri, options ?? FourSpaces));

    private static IReadOnlyList<LanguageTextEdit> Edits(string source)
        => Open(source).GetFormattingEdits(DocumentUri, FourSpaces);

    private static ILanguageService Open(string source)
    {
        var service = LanguageServices.Create();
        service.OpenDocument(DocumentUri, source, 1);
        return service;
    }

    private static string FindRepositoryFile(string relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, relativePath);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException("The repository file was not found above the test output.", relativePath);
    }

    private static string Strip(string text)
        => new(text.Where(character => !char.IsWhiteSpace(character)).ToArray());

    private static string Apply(string source, IReadOnlyList<LanguageTextEdit> edits)
    {
        var lineStarts = new List<int> { 0 };
        for (var index = 0; index < source.Length; index++)
        {
            if (source[index] == '\n')
            {
                lineStarts.Add(index + 1);
            }
        }

        int Offset(LanguagePosition position) => lineStarts[position.Line] + position.Character;

        var builder = new StringBuilder(source);
        foreach (var edit in edits.OrderByDescending(edit => Offset(edit.Range.Start)))
        {
            var start = Offset(edit.Range.Start);
            builder.Remove(start, Offset(edit.Range.End) - start);
            builder.Insert(start, edit.NewText);
        }

        return builder.ToString();
    }
}
