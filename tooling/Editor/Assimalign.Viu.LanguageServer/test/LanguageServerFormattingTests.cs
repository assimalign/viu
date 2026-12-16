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
/// Pins the protocol shape of document and range formatting ([V01.01.12.07]). Field names follow the
/// Language Server Protocol 3.17 specification:
/// https://microsoft.github.io/language-server-protocol/specifications/lsp/3.17/specification/#textDocument_formatting.
/// </summary>
public class LanguageServerFormattingTests
{
    private const string DocumentUri = "file:///C:/workspace/App/AppShell.viu";

    [Fact]
    public async Task Initialize_DeclaresFormattingCapabilities()
    {
        var messages = await RunAsync(new FormattingLanguageService(), InitializeMessage());

        var capabilities = Find(messages, "1").GetProperty("result").GetProperty("capabilities");
        capabilities.GetProperty("documentFormattingProvider").GetBoolean().ShouldBeTrue();
        capabilities.GetProperty("documentRangeFormattingProvider").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task Formatting_ForwardsOptionsAndReturnsTextEdits()
    {
        var service = new FormattingLanguageService();
        var messages = await RunAsync(
            service,
            InitializeMessage(),
            OpenMessage(),
            Frame(
                "{\"jsonrpc\":\"2.0\",\"id\":\"format\",\"method\":\"textDocument/formatting\",\"params\":{\"textDocument\":{\"uri\":\"" +
                DocumentUri +
                "\"},\"options\":{\"tabSize\":2,\"insertSpaces\":false,\"insertFinalNewline\":false}}}"));

        service.LastOptions.ShouldBe(new LanguageFormattingOptions(2, InsertSpaces: false) { InsertFinalNewline = false });
        service.LastRange.ShouldBeNull();
        var edit = Find(messages, "format").GetProperty("result").EnumerateArray().ShouldHaveSingleItem();
        edit.GetProperty("newText").GetString().ShouldBe("    ");
        edit.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task RangeFormatting_ForwardsTheRange()
    {
        var service = new FormattingLanguageService();
        await RunAsync(
            service,
            InitializeMessage(),
            OpenMessage(),
            Frame(
                "{\"jsonrpc\":\"2.0\",\"id\":\"range\",\"method\":\"textDocument/rangeFormatting\",\"params\":{\"textDocument\":{\"uri\":\"" +
                DocumentUri +
                "\"},\"range\":{\"start\":{\"line\":1,\"character\":0},\"end\":{\"line\":2,\"character\":3}},\"options\":{\"tabSize\":4,\"insertSpaces\":true}}}"));

        service.LastRange.ShouldBe(new LanguageRange(new LanguagePosition(1, 0), new LanguagePosition(2, 3)));
        service.LastOptions!.InsertFinalNewline.ShouldBeNull();
    }

    [Fact]
    public async Task Formatting_DocumentNotOpen_ReturnsAnEmptyArray()
    {
        var messages = await RunAsync(
            new FormattingLanguageService(),
            InitializeMessage(),
            Frame(
                "{\"jsonrpc\":\"2.0\",\"id\":\"format\",\"method\":\"textDocument/formatting\",\"params\":{\"textDocument\":{\"uri\":\"" +
                DocumentUri +
                "\"},\"options\":{\"tabSize\":4,\"insertSpaces\":true}}}"));

        Find(messages, "format").GetProperty("result").GetArrayLength().ShouldBe(0);
    }

    private static string InitializeMessage()
        => Frame("""{"jsonrpc":"2.0","id":"1","method":"initialize","params":{"capabilities":{}}}""");

    private static string OpenMessage()
        => Frame(
            "{\"jsonrpc\":\"2.0\",\"method\":\"textDocument/didOpen\",\"params\":{\"textDocument\":{\"uri\":\"" +
            DocumentUri +
            "\",\"languageId\":\"viu\",\"version\":1,\"text\":\"@script {\\nprivate int count;\\n}\\n\"}}}");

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

    private sealed class FormattingLanguageService : ILanguageService
    {
        internal LanguageFormattingOptions? LastOptions { get; private set; }

        internal LanguageRange? LastRange { get; private set; }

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

        public IReadOnlyList<LanguageTextEdit> GetFormattingEdits(
            string documentUri,
            LanguageFormattingOptions options,
            LanguageRange? range = null,
            CancellationToken cancellationToken = default)
        {
            LastOptions = options;
            LastRange = range;
            return
            [
                new LanguageTextEdit(
                    new LanguageRange(new LanguagePosition(1, 0), new LanguagePosition(1, 0)),
                    "    "),
            ];
        }
    }
}
