using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Shouldly;

using Xunit;

using Assimalign.Viu.LanguageService;

namespace Assimalign.Viu.LanguageServer.Tests;

/// <summary>
/// Pins the protocol shape of signature help, references, document highlights, rename, and linked
/// editing ranges ([V01.01.12.07]). Field names and numeric values follow the Language Server
/// Protocol 3.17 specification:
/// https://microsoft.github.io/language-server-protocol/specifications/lsp/3.17/specification/.
/// </summary>
public class LanguageServerNavigationTests
{
    private const string DocumentUri = "file:///C:/workspace/App/AppShell.viu";

    [Fact]
    public async Task Initialize_DeclaresNavigationCapabilities()
    {
        var messages = await RunAsync(
            new NavigationLanguageService(),
            InitializeMessage("{}"));

        var capabilities = Find(messages, "1").GetProperty("result").GetProperty("capabilities");
        capabilities.GetProperty("referencesProvider").GetBoolean().ShouldBeTrue();
        capabilities.GetProperty("documentHighlightProvider").GetBoolean().ShouldBeTrue();
        capabilities.GetProperty("linkedEditingRangeProvider").GetBoolean().ShouldBeTrue();
        capabilities.GetProperty("signatureHelpProvider")
            .GetProperty("triggerCharacters")
            .EnumerateArray()
            .Select(character => character.GetString())
            .ShouldBe(["(", ","]);

        // Without prepareSupport the protocol allows only the boolean form.
        capabilities.GetProperty("renameProvider").ValueKind.ShouldBe(JsonValueKind.True);
    }

    [Fact]
    public async Task Initialize_ClientWithPrepareSupport_AdvertisesThePrepareProvider()
    {
        var messages = await RunAsync(
            new NavigationLanguageService(),
            InitializeMessage("""{"textDocument":{"rename":{"prepareSupport":true}}}"""));

        Find(messages, "1").GetProperty("result").GetProperty("capabilities")
            .GetProperty("renameProvider")
            .GetProperty("prepareProvider")
            .GetBoolean()
            .ShouldBeTrue();
    }

    [Fact]
    public async Task SignatureHelp_LabelOffsetClient_ReceivesOffsetPairs()
    {
        var messages = await RunAsync(
            new NavigationLanguageService(),
            InitializeMessage(
                """{"textDocument":{"signatureHelp":{"signatureInformation":{"documentationFormat":["markdown"],"parameterInformation":{"labelOffsetSupport":true}}}}}"""),
            OpenMessage(),
            PositionRequest("help", "textDocument/signatureHelp"));

        var result = Find(messages, "help").GetProperty("result");
        result.GetProperty("activeParameter").GetInt32().ShouldBe(1);
        var signature = result.GetProperty("signatures")[0];
        signature.GetProperty("label").GetString().ShouldBe("void Select(int index, bool focus)");
        signature.GetProperty("documentation").GetProperty("kind").GetString().ShouldBe("markdown");
        var label = signature.GetProperty("parameters")[1].GetProperty("label");
        label.EnumerateArray().Select(offset => offset.GetInt32()).ShouldBe([23, 33]);
    }

    [Fact]
    public async Task SignatureHelp_PlainClient_ReceivesSubstringLabels()
    {
        var messages = await RunAsync(
            new NavigationLanguageService(),
            InitializeMessage("{}"),
            OpenMessage(),
            PositionRequest("help", "textDocument/signatureHelp"));

        var signature = Find(messages, "help").GetProperty("result").GetProperty("signatures")[0];
        signature.GetProperty("parameters")[1].GetProperty("label").GetString().ShouldBe("bool focus");
        signature.GetProperty("documentation").GetProperty("kind").GetString().ShouldBe("plaintext");
    }

    [Fact]
    public async Task References_ForwardsIncludeDeclarationAndReturnsLocations()
    {
        var service = new NavigationLanguageService();
        var messages = await RunAsync(
            service,
            InitializeMessage("{}"),
            OpenMessage(),
            Frame(
                "{\"jsonrpc\":\"2.0\",\"id\":\"references\",\"method\":\"textDocument/references\",\"params\":{\"textDocument\":{\"uri\":\"" +
            DocumentUri +
            "\"},\"position\":{\"line\":1,\"character\":4},\"context\":{\"includeDeclaration\":true}}}"));

        service.LastIncludeDeclaration.ShouldBeTrue();
        var location = Find(messages, "references").GetProperty("result").EnumerateArray().ShouldHaveSingleItem();
        location.GetProperty("uri").GetString().ShouldBe(DocumentUri);
        location.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32().ShouldBe(4);
    }

    [Fact]
    public async Task DocumentHighlight_SerializesProtocolKinds()
    {
        var messages = await RunAsync(
            new NavigationLanguageService(),
            InitializeMessage("{}"),
            OpenMessage(),
            PositionRequest("highlight", "textDocument/documentHighlight"));

        Find(messages, "highlight").GetProperty("result").EnumerateArray()
            .Select(highlight => highlight.GetProperty("kind").GetInt32())
            .ShouldBe([3, 2]);
    }

    [Fact]
    public async Task Rename_Success_ReturnsWorkspaceEditKeyedByUri()
    {
        var messages = await RunAsync(
            new NavigationLanguageService(),
            InitializeMessage("{}"),
            OpenMessage(),
            RenameRequest("Total"));

        var edits = Find(messages, "rename").GetProperty("result").GetProperty("changes")
            .GetProperty(DocumentUri);
        edits.GetArrayLength().ShouldBe(1);
        edits[0].GetProperty("newText").GetString().ShouldBe("Total");
    }

    [Fact]
    public async Task Rename_Refused_IsARequestFailedErrorCarryingTheReason()
    {
        var messages = await RunAsync(
            new NavigationLanguageService(),
            InitializeMessage("{}"),
            OpenMessage(),
            RenameRequest("class"));

        var error = Find(messages, "rename").GetProperty("error");
        error.GetProperty("code").GetInt32().ShouldBe(-32803);
        error.GetProperty("message").GetString().ShouldBe("'class' is not a valid C# identifier.");
    }

    [Fact]
    public async Task PrepareRename_ReturnsRangeAndPlaceholder()
    {
        var messages = await RunAsync(
            new NavigationLanguageService(),
            InitializeMessage("""{"textDocument":{"rename":{"prepareSupport":true}}}"""),
            OpenMessage(),
            PositionRequest("prepare", "textDocument/prepareRename"));

        var result = Find(messages, "prepare").GetProperty("result");
        result.GetProperty("placeholder").GetString().ShouldBe("Count");
        result.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32().ShouldBe(4);
    }

    [Fact]
    public async Task LinkedEditingRange_ReturnsRangesAndWordPattern()
    {
        var messages = await RunAsync(
            new NavigationLanguageService(),
            InitializeMessage("{}"),
            OpenMessage(),
            PositionRequest("linked", "textDocument/linkedEditingRange"));

        var result = Find(messages, "linked").GetProperty("result");
        result.GetProperty("ranges").GetArrayLength().ShouldBe(2);
        result.GetProperty("wordPattern").GetString().ShouldBe("[a-z]+");
    }

    [Fact]
    public async Task NavigationRequests_ForAClosedDocument_AnswerEmptyOrFail()
    {
        var messages = await RunAsync(
            new NavigationLanguageService(),
            InitializeMessage("{}"),
            PositionRequest("references", "textDocument/references"),
            PositionRequest("help", "textDocument/signatureHelp"),
            RenameRequest("Total"));

        Find(messages, "references").GetProperty("result").GetArrayLength().ShouldBe(0);
        Find(messages, "help").GetProperty("result").ValueKind.ShouldBe(JsonValueKind.Null);
        Find(messages, "rename").GetProperty("error").GetProperty("code").GetInt32().ShouldBe(-32803);
    }

    private static string InitializeMessage(string textDocumentCapabilities)
        => Frame(
            "{\"jsonrpc\":\"2.0\",\"id\":\"1\",\"method\":\"initialize\",\"params\":{\"capabilities\":" +
            textDocumentCapabilities +
            "}}");

    private static string OpenMessage()
        => Frame(
            "{\"jsonrpc\":\"2.0\",\"method\":\"textDocument/didOpen\",\"params\":{\"textDocument\":{\"uri\":\"" +
            DocumentUri +
            "\",\"languageId\":\"viu\",\"version\":1,\"text\":\"@script {\\n}\\n\"}}}");

    private static string PositionRequest(string identifier, string method)
        => Frame(
            "{\"jsonrpc\":\"2.0\",\"id\":\"" +
            identifier +
            "\",\"method\":\"" +
            method +
            "\",\"params\":{\"textDocument\":{\"uri\":\"" +
            DocumentUri +
            "\"},\"position\":{\"line\":1,\"character\":4},\"context\":{\"includeDeclaration\":false}}}");

    private static string RenameRequest(string newName)
        => Frame(
            "{\"jsonrpc\":\"2.0\",\"id\":\"rename\",\"method\":\"textDocument/rename\",\"params\":{\"textDocument\":{\"uri\":\"" +
            DocumentUri +
            "\"},\"position\":{\"line\":1,\"character\":4},\"newName\":\"" +
            newName +
            "\"}}");

    private static async Task<List<JsonDocument>> RunAsync(ILanguageService service, params string[] frames)
    {
        var inputBytes = Encoding.UTF8.GetBytes(
            string.Concat(frames) +
            Frame("""{"jsonrpc":"2.0","id":"shutdown","method":"shutdown"}""") +
            Frame("""{"jsonrpc":"2.0","method":"exit"}"""));
        await using var input = new MemoryStream(inputBytes);
        await using var output = new MemoryStream();
        var host = new LanguageServerHost(service, _ => Task.Delay(Timeout.Infinite, _));

        await host.RunAsync(input, output);

        output.Position = 0;
        var reader = new LanguageServerProtocolMessageReader(output);
        var messages = new List<JsonDocument>();
        while (await reader.ReadAsync() is { } message)
        {
            messages.Add(message);
        }

        return messages;
    }

    private static string Frame(string payload)
        => $"Content-Length: {Encoding.UTF8.GetByteCount(payload)}\r\n\r\n{payload}";

    private static JsonElement Find(List<JsonDocument> messages, string identifier)
        => messages.Single(
                message =>
                    message.RootElement.TryGetProperty("id", out var responseIdentifier) &&
                    responseIdentifier.ValueKind == JsonValueKind.String &&
                    responseIdentifier.GetString() == identifier)
            .RootElement;

    private sealed class NavigationLanguageService : ILanguageService
    {
        private static readonly LanguageRange CountRange =
            new(new LanguagePosition(1, 4), new LanguagePosition(1, 9));

        internal bool LastIncludeDeclaration { get; private set; }

        public void OpenDocument(string documentUri, string text, int? version)
        {
        }

        public bool ChangeDocument(string documentUri, int? version, IReadOnlyList<LanguageDocumentChange> changes)
            => true;

        public bool CloseDocument(string documentUri) => true;

        public IReadOnlyList<LanguageDiagnostic> GetDiagnostics(
            string documentUri,
            CancellationToken cancellationToken = default)
            => Array.Empty<LanguageDiagnostic>();

        public IReadOnlyList<LanguageCompletionItem> GetCompletions(
            string documentUri,
            LanguagePosition position,
            CancellationToken cancellationToken = default)
            => Array.Empty<LanguageCompletionItem>();

        public LanguageHover? GetHover(
            string documentUri,
            LanguagePosition position,
            CancellationToken cancellationToken = default)
            => null;

        public string? ResolveCompletionDocumentation(
            string documentUri,
            string completionLabel,
            CancellationToken cancellationToken = default)
            => null;

        public IReadOnlyList<LanguageDocumentSymbol> GetDocumentSymbols(
            string documentUri,
            CancellationToken cancellationToken = default)
            => Array.Empty<LanguageDocumentSymbol>();

        public IReadOnlyList<LanguageFoldingRange> GetFoldingRanges(
            string documentUri,
            CancellationToken cancellationToken = default)
            => Array.Empty<LanguageFoldingRange>();

        public IReadOnlyList<LanguageCodeAction> GetCodeActions(
            string documentUri,
            LanguageRange range,
            CancellationToken cancellationToken = default)
            => Array.Empty<LanguageCodeAction>();

        public LanguageSignatureHelp? GetSignatureHelp(
            string documentUri,
            LanguagePosition position,
            CancellationToken cancellationToken = default)
            => new(
                [
                    new LanguageSignature(
                        "void Select(int index, bool focus)",
                        "Moves the selection.",
                        [
                            new LanguageSignatureParameter("int index", 12, null),
                            new LanguageSignatureParameter("bool focus", 23, "Whether to focus it."),
                        ]),
                ],
                ActiveSignature: 0,
                ActiveParameter: 1);

        public IReadOnlyList<LanguageLocation> GetReferences(
            string documentUri,
            LanguagePosition position,
            bool includeDeclaration,
            CancellationToken cancellationToken = default)
        {
            LastIncludeDeclaration = includeDeclaration;
            return
            [
                new LanguageLocation(
                    "C:/workspace/App/AppShell.viu",
                    new LanguageRange(new LanguagePosition(4, 2), new LanguagePosition(4, 7))),
            ];
        }

        public IReadOnlyList<LanguageDocumentHighlight> GetDocumentHighlights(
            string documentUri,
            LanguagePosition position,
            CancellationToken cancellationToken = default)
            =>
            [
                new LanguageDocumentHighlight(CountRange, LanguageDocumentHighlightKind.Write),
                new LanguageDocumentHighlight(CountRange, LanguageDocumentHighlightKind.Read),
            ];

        public LanguageRenameTarget? PrepareRename(
            string documentUri,
            LanguagePosition position,
            CancellationToken cancellationToken = default)
            => new(CountRange, "Count");

        public LanguageRenameResult GetRenameEdits(
            string documentUri,
            LanguagePosition position,
            string newName,
            CancellationToken cancellationToken = default)
            => newName == "class"
                ? new LanguageRenameResult(
                    Array.Empty<LanguageFileEdit>(),
                    "'class' is not a valid C# identifier.")
                : new LanguageRenameResult(
                    [
                        new LanguageFileEdit(
                            "C:/workspace/App/AppShell.viu",
                            [new LanguageTextEdit(CountRange, newName)]),
                    ],
                    null);

        public LanguageLinkedEditingRanges? GetLinkedEditingRanges(
            string documentUri,
            LanguagePosition position,
            CancellationToken cancellationToken = default)
            => new([CountRange, CountRange], "[a-z]+");
    }
}
