using System.Collections.Generic;
using System.Linq;

using Shouldly;

using Xunit;

namespace Assimalign.Viu.LanguageService.Tests;

/// <summary>
/// Pins context-aware style-block completion ([V01.01.12.07]): what the author is writing — a
/// property, a value, a pseudo-class, an at-rule — decides the vocabulary, and positions that take
/// none answer with nothing rather than a fixed property list. CSS vocabulary follows the W3C CSS
/// specifications (https://www.w3.org/Style/CSS/specs.en.html); the scoped selector functions are
/// specified by [STY-1].
/// </summary>
public class StyleDeclarationCompletionTests
{
    private const string DocumentUri = "file:///C:/workspace/App/Card.viu";

    [Fact]
    public void GetCompletions_DeclarationStart_OffersPropertiesAsSnippets()
    {
        var completions = CompleteAt(".card {\n  dis|\n}");

        var display = completions.Single(item => item.Label == "display");
        display.Kind.ShouldBe(LanguageCompletionItemKind.Property);
        display.InsertText.ShouldBe("display: $1;");
        display.IsSnippet.ShouldBeTrue();
        display.EditRange!.Value.Start.Character.ShouldBe(2);
        completions.ShouldNotContain(item => item.Kind == LanguageCompletionItemKind.Value);
    }

    [Fact]
    public void GetCompletions_AfterPropertyColon_OffersThatPropertysKeywordsFirst()
    {
        var completions = CompleteAt(".card {\n  display: fl|\n}");

        completions.ShouldContain(item => item.Label == "flex" && item.Kind == LanguageCompletionItemKind.Value);
        completions.ShouldContain(item => item.Label == "inherit");
        completions.ShouldContain(item => item.Label == "calc()" && item.Kind == LanguageCompletionItemKind.Function);
        completions.ShouldNotContain(item => item.Kind == LanguageCompletionItemKind.Property);
        completions.Single(item => item.Label == "flex").SortText
            .ShouldBeLessThan(completions.Single(item => item.Label == "inherit").SortText);
    }

    [Fact]
    public void GetCompletions_SecondDeclarationOnOneLine_StartsAFreshPropertyName()
    {
        var completions = CompleteAt(".card { color: red; pad| }");

        completions.ShouldContain(item => item.Label == "padding");
    }

    [Fact]
    public void GetCompletions_UnknownProperty_StillOffersWideKeywordsAndFunctions()
    {
        var completions = CompleteAt(".card {\n  --accent: |\n}");

        completions.ShouldContain(item => item.Label == "unset");
        completions.ShouldContain(item => item.Label == "var()");
    }

    [Fact]
    public void GetCompletions_InsideVar_OffersTheComponentsCustomProperties()
    {
        var completions = CompleteAt(
            ":root { --accent: teal; --surface-raised: white; }\n.card {\n  color: var(|\n}");

        completions.Select(item => item.Label).ShouldBe(["--accent", "--surface-raised"]);
        completions.ShouldAllBe(item => item.Kind == LanguageCompletionItemKind.Variable);
    }

    [Fact]
    public void GetCompletions_PseudoClassInScopedBlock_OffersScopedSelectorFunctions()
    {
        var completions = CompleteAt(".card:|{ }", scoped: true);

        completions.ShouldContain(item => item.Label == "hover");
        var deep = completions.Single(item => item.Label == "deep()");
        deep.InsertText.ShouldBe("deep($1)");
        deep.SortText.ShouldBeLessThan(completions.Single(item => item.Label == "hover").SortText);
    }

    [Fact]
    public void GetCompletions_PseudoClassInGlobalBlock_OmitsScopedSelectorFunctions()
    {
        var completions = CompleteAt(".card:|{ }", scoped: false);

        completions.ShouldContain(item => item.Label == "hover");
        completions.ShouldNotContain(item => item.Label == "deep()");
    }

    [Fact]
    public void GetCompletions_DoubleColon_OffersPseudoElements()
    {
        var completions = CompleteAt(".card::|{ }");

        completions.ShouldContain(item => item.Label == "before");
        completions.ShouldNotContain(item => item.Label == "hover");
    }

    [Fact]
    public void GetCompletions_NestedSelectorPseudoClass_IsASelectorNotAValue()
    {
        var completions = CompleteAt(".card {\n  &:ho|\n}");

        completions.ShouldContain(item => item.Label == "hover");
    }

    [Fact]
    public void GetCompletions_AtSign_OffersAtRules()
    {
        var completions = CompleteAt("@|");

        completions.ShouldContain(item => item.Label == "@media" && item.InsertText == "media");
    }

    [Fact]
    public void GetCompletions_AfterBang_OffersImportant()
    {
        CompleteAt(".card { color: red !| }")
            .ShouldHaveSingleItem().Label.ShouldBe("important");
    }

    [Theory]
    [InlineData(".ca|")]
    [InlineData(".card { content: \"a {| b\"; }")]
    [InlineData(".card { /* dis| */ }")]
    public void GetCompletions_SelectorStringOrComment_OffersNothing(string style)
    {
        CompleteAt(style).ShouldBeEmpty();
    }

    [Fact]
    public void GetCompletions_SemicolonInsideUrl_DoesNotEndTheDeclaration()
    {
        var completions = CompleteAt(".card { background: url(data:a;b) no-|; }");

        completions.ShouldContain(item => item.Label == "none");
        completions.ShouldNotContain(item => item.Kind == LanguageCompletionItemKind.Property);
    }

    private static IReadOnlyList<LanguageCompletionItem> CompleteAt(string style, bool scoped = false)
    {
        var caret = style.IndexOf('|');
        var header = scoped ? "<style scoped>\n" : "<style>\n";
        var source = header + style.Remove(caret, 1) + "\n</style>\n";
        var service = LanguageServices.Create();
        service.OpenDocument(DocumentUri, source, 1);

        var prefix = style.Substring(0, caret);
        var line = 1 + prefix.Count(character => character == '\n');
        var character = caret - (prefix.LastIndexOf('\n') + 1);
        return service.GetCompletions(DocumentUri, new LanguagePosition(line, character));
    }
}
