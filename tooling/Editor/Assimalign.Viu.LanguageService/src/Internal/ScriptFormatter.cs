using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Text;

using Assimalign.Viu.Compiler.SingleFileComponent;
using Assimalign.Viu.Syntax.SingleFileComponent;

namespace Assimalign.Viu.LanguageService;

/// <summary>
/// Formats the C# of an <c>@script</c> block with Roslyn's <see cref="Formatter"/> ([V01.01.12.07]).
/// </summary>
/// <remarks>
/// C# has no context where both a <c>using</c> directive and a bare member are legal, so the block is
/// split at the same line boundary the build uses (<see cref="ScriptBlockAnalyzer"/>) and each region is
/// formatted inside its own synthetic document: the usings inside <c>namespace __ViuFormat { }</c> and
/// the members inside <c>class __ViuFormat { }</c>. Both wrappers put the region exactly one level deep,
/// which is where the body of <c>@script {</c> sits. Roslyn's formatter edits trivia only, each edit
/// maps back to the <c>.viu</c> text by a fixed offset, and an edit that reaches outside its region is
/// dropped. The generated component file is deliberately not used: it interleaves render code, and its
/// <c>#line</c> mapping is exact only per expression root.
/// </remarks>
internal static class ScriptFormatter
{
    private const string WrapperName = "__ViuFormat";
    private const string VirtualDirectoryName = "__viu_format__";

    private static int warmed;

    /// <summary>
    /// Loads the formatter's composition parts on a background thread, once, so the first format a
    /// developer asks for does not pay the one-time load (about 800 ms on a cold server).
    /// </summary>
    internal static void WarmInBackground()
    {
        if (Interlocked.Exchange(ref warmed, 1) == 0)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    FormatRegion(
                        "    private int value;\n",
                        "class " + WrapperName + "\n{\n",
                        "}",
                        filePath: null,
                        FormattingSettings.Resolve(null, string.Empty, new LanguageFormattingOptions(4, true)),
                        CancellationToken.None);
                }
                catch (Exception)
                {
                    // Warming is an optimization only; the real request reports its own failures.
                }
            });
        }
    }

    /// <summary>
    /// Computes the whitespace edits for <paramref name="script"/>, as offsets into the whole
    /// document text. Returns no edits when Roslyn proposes any change that is not whitespace.
    /// </summary>
    internal static IReadOnlyList<FormattingEdit> Format(
        string filePath,
        SingleFileComponentScriptBlock script,
        FormattingSettings settings,
        CancellationToken cancellationToken)
    {
        var content = script.Content;
        var contentOffset = script.ContentLocation.Start.Offset;
        var analysis = ScriptBlockAnalyzer.Analyze(filePath, script, new List<DiagnosticInfo>());
        var splitOffset = analysis.Regions.UsingRegion?.Length ?? 0;
        var edits = new List<FormattingEdit>();

        if (splitOffset > 0)
        {
            var usings = content.Substring(0, splitOffset);
            var regionEdits = FormatRegion(
                usings,
                "namespace " + WrapperName + settings.NewLine + "{" + settings.NewLine,
                "}",
                filePath,
                settings,
                cancellationToken);
            if (regionEdits is null)
            {
                return Array.Empty<FormattingEdit>();
            }

            Offset(regionEdits, contentOffset, edits);
        }

        var members = content.Substring(splitOffset);
        if (!string.IsNullOrWhiteSpace(members))
        {
            // Both regions begin at the start of a line (the block content starts on the line after
            // '@script {'), and the wrapper's '{' line reproduces that.
            var prefix = "class " + WrapperName + settings.NewLine + "{" + settings.NewLine;
            var regionEdits = FormatRegion(members, prefix, "}", filePath, settings, cancellationToken);
            if (regionEdits is null)
            {
                return Array.Empty<FormattingEdit>();
            }

            Offset(regionEdits, contentOffset + splitOffset, edits);
        }

        return edits;
    }

    private static void Offset(List<FormattingEdit> regionEdits, int offset, List<FormattingEdit> edits)
    {
        foreach (var edit in regionEdits)
        {
            edits.Add(new FormattingEdit(edit.Start + offset, edit.Length, edit.NewText));
        }
    }

    // Returns region-relative edits, or null when Roslyn proposed a change that is not whitespace.
    private static List<FormattingEdit>? FormatRegion(
        string region,
        string prefix,
        string suffix,
        string? filePath,
        FormattingSettings settings,
        CancellationToken cancellationToken)
    {
        var text = prefix + region + suffix;
        var directory = filePath is not null && Path.IsPathRooted(filePath)
            ? Path.GetDirectoryName(filePath)!
            : Path.GetTempPath();
        var virtualDirectory = Path.Combine(directory, VirtualDirectoryName);

        using var workspace = new AdhocWorkspace();
        var projectId = ProjectId.CreateNewId();
        var solution = workspace.CurrentSolution.AddProject(
            ProjectInfo.Create(
                projectId,
                VersionStamp.Default,
                WrapperName,
                WrapperName,
                LanguageNames.CSharp,
                filePath: Path.Combine(virtualDirectory, WrapperName + ".csproj"),
                parseOptions: new CSharpParseOptions(LanguageVersion.Preview)));

        foreach (var file in settings.EditorConfigFiles)
        {
            solution = solution.AddAnalyzerConfigDocument(
                DocumentId.CreateNewId(projectId),
                ".editorconfig",
                SourceText.From(file.Value),
                filePath: file.Key);
        }

        // The nearest configuration wins, so this one fixes the indentation unit and line break the
        // whole .viu file uses, while every csharp_* rule still comes from the repository's files.
        solution = solution.AddAnalyzerConfigDocument(
            DocumentId.CreateNewId(projectId),
            ".editorconfig",
            SourceText.From(
                "[*.cs]\n" +
                "indent_style = " + (settings.InsertSpaces ? "space" : "tab") + "\n" +
                "indent_size = " + settings.IndentSize + "\n" +
                "tab_width = " + settings.IndentSize + "\n" +
                "end_of_line = " + (settings.NewLine == "\r\n" ? "crlf" : "lf") + "\n"),
            filePath: Path.Combine(virtualDirectory, ".editorconfig"));

        var documentId = DocumentId.CreateNewId(projectId);
        solution = solution.AddDocument(
            documentId,
            WrapperName + ".cs",
            SourceText.From(text),
            filePath: Path.Combine(virtualDirectory, WrapperName + ".cs"));

        var document = solution.GetDocument(documentId)!;
        // Roslyn formats the whitespace in front of a token only when the span reaches back past it,
        // so the span starts at the wrapper's '{'. Edits outside the region are clipped away below.
        var spanStart = prefix.LastIndexOf('{');
        var span = TextSpan.FromBounds(spanStart, prefix.Length + region.Length);
        var formatted = Formatter.FormatAsync(document, span, options: null, cancellationToken)
            .GetAwaiter()
            .GetResult();
        var originalRoot = document.GetSyntaxRootAsync(cancellationToken).GetAwaiter().GetResult()!;
        var formattedRoot = formatted.GetSyntaxRootAsync(cancellationToken).GetAwaiter().GetResult()!;
        var formattedText = formattedRoot.ToFullString();

        var edits = new List<FormattingEdit>();
        var originalTokens = originalRoot.DescendantTokens().GetEnumerator();
        var formattedTokens = formattedRoot.DescendantTokens().GetEnumerator();
        var originalPrevious = 0;
        var formattedPrevious = 0;
        while (true)
        {
            var hasOriginal = originalTokens.MoveNext();
            var hasFormatted = formattedTokens.MoveNext();
            if (hasOriginal != hasFormatted)
            {
                return null;
            }

            if (!hasOriginal)
            {
                break;
            }

            var originalToken = originalTokens.Current;
            var formattedToken = formattedTokens.Current;
            if (!string.Equals(originalToken.Text, formattedToken.Text, StringComparison.Ordinal) ||
                !AddGapEdits(
                    text,
                    originalPrevious,
                    originalToken.SpanStart,
                    formattedText,
                    formattedPrevious,
                    formattedToken.SpanStart,
                    prefix.Length,
                    prefix.Length + region.Length,
                    edits))
            {
                return null;
            }

            originalPrevious = originalToken.Span.End;
            formattedPrevious = formattedToken.Span.End;
        }

        return edits;
    }

    // Roslyn's formatter rewrites trivia only, so the token sequences of the two trees are identical
    // and every difference lies in a gap between two tokens. A gap can hold comments and directives as
    // well as whitespace, so it is compared run by run: the runs that are not whitespace must match
    // exactly, and each whitespace run that differs becomes one edit. A text diff of the two documents
    // is not used because it can merge a whitespace change with the token next to it.
    private static bool AddGapEdits(
        string originalText,
        int originalStart,
        int originalEnd,
        string formattedText,
        int formattedStart,
        int formattedEnd,
        int regionStart,
        int regionEnd,
        List<FormattingEdit> edits)
    {
        var originalRuns = SplitRuns(originalText, originalStart, originalEnd);
        var formattedRuns = SplitRuns(formattedText, formattedStart, formattedEnd);
        if (originalRuns.Count != formattedRuns.Count)
        {
            return false;
        }

        for (var index = 0; index < originalRuns.Count; index++)
        {
            var (start, length) = originalRuns[index];
            var (newStart, newLength) = formattedRuns[index];
            var original = originalText.AsSpan(start, length);
            var replacement = formattedText.AsSpan(newStart, newLength);
            if (original.SequenceEqual(replacement))
            {
                continue;
            }

            // Odd runs are the non-whitespace ones; they never change.
            if (index % 2 == 1)
            {
                return false;
            }

            // A run can straddle a wrapper boundary: the line break after the wrapper's '{' and the
            // indentation of the region's first line are one run. The wrapper's part must survive
            // unchanged at the edge of the replacement; only the region's part becomes the edit.
            var end = start + length;
            var clippedStart = Math.Max(start, regionStart);
            var clippedEnd = Math.Min(end, regionEnd);
            if (clippedStart > clippedEnd)
            {
                continue;
            }

            var before = originalText.AsSpan(start, clippedStart - start);
            var after = originalText.AsSpan(clippedEnd, end - clippedEnd);
            if (!replacement.StartsWith(before) ||
                !replacement.EndsWith(after) ||
                replacement.Length < before.Length + after.Length)
            {
                continue;
            }

            // Trim what the two sides share so an edit covers only what changes: re-indenting a line
            // inserts after its line break instead of replacing the break, which keeps the edit on the
            // line it changes (range formatting selects edits by line).
            var regionReplacement = replacement.Slice(before.Length, replacement.Length - before.Length - after.Length);
            var regionOriginal = originalText.AsSpan(clippedStart, clippedEnd - clippedStart);
            var common = regionOriginal.CommonPrefixLength(regionReplacement);
            regionOriginal = regionOriginal.Slice(common);
            regionReplacement = regionReplacement.Slice(common);
            var commonEnd = 0;
            while (commonEnd < regionOriginal.Length &&
                   commonEnd < regionReplacement.Length &&
                   regionOriginal[regionOriginal.Length - 1 - commonEnd] == regionReplacement[regionReplacement.Length - 1 - commonEnd])
            {
                commonEnd++;
            }

            if (regionOriginal.Length != commonEnd || regionReplacement.Length != commonEnd)
            {
                edits.Add(new FormattingEdit(
                    clippedStart + common - regionStart,
                    regionOriginal.Length - commonEnd,
                    regionReplacement.Slice(0, regionReplacement.Length - commonEnd).ToString()));
            }
        }

        return true;
    }

    // Splits [start, end) into alternating runs, whitespace first and last, so a gap with N comments
    // always yields 2N + 1 runs; an empty whitespace run stands where there was none.
    private static List<(int Start, int Length)> SplitRuns(string text, int start, int end)
    {
        var runs = new List<(int Start, int Length)>();
        var position = start;
        while (true)
        {
            var whitespaceStart = position;
            while (position < end && char.IsWhiteSpace(text[position]))
            {
                position++;
            }

            runs.Add((whitespaceStart, position - whitespaceStart));
            if (position >= end)
            {
                return runs;
            }

            var otherStart = position;
            while (position < end && !char.IsWhiteSpace(text[position]))
            {
                position++;
            }

            runs.Add((otherStart, position - otherStart));
        }
    }
}
