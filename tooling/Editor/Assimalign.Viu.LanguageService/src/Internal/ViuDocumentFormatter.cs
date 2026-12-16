using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;

using Assimalign.Viu.Syntax.SingleFileComponent;

namespace Assimalign.Viu.LanguageService;

/// <summary>
/// Formats a <c>.viu</c> document ([V01.01.12.07]): sends each block to the engine that understands
/// it, merges the whitespace edits in document order, and verifies the result before returning it.
/// </summary>
/// <remarks>
/// The container pass owns the text between blocks: no whitespace before the first block, exactly
/// one blank line between blocks, and one final line break. Text between blocks that is not
/// whitespace (a container comment) is left exactly as written. The <c>@script</c> block is formatted
/// by <see cref="ScriptFormatter"/>, the template by <see cref="TemplateFormatter"/>, and each CSS style
/// block by <see cref="StyleFormatter"/>.
/// <para>
/// Every result is verified before it is returned: applying the edits must change whitespace only, and
/// the result must parse into the same blocks with no new errors. A result that fails either check is
/// discarded and no edits are returned, so a formatter defect can cost a developer a format, never
/// their code.
/// </para>
/// </remarks>
internal static class ViuDocumentFormatter
{
    internal static IReadOnlyList<FormattingEdit> Format(
        LanguageDocument document,
        string filePath,
        FormattingSettings settings,
        CancellationToken cancellationToken)
    {
        var syntax = document.Syntax;
        if (syntax.Format != LanguageDocumentFormat.Viu || syntax.Errors.Count > 0)
        {
            return Array.Empty<FormattingEdit>();
        }

        var text = document.Text;
        var blocks = GetBlocks(syntax);
        if (blocks.Count == 0)
        {
            return Array.Empty<FormattingEdit>();
        }

        var edits = new List<FormattingEdit>();
        AddContainerEdits(text, blocks, settings, edits);

        if (syntax.Script is { } script &&
            (script.Lang is null || string.Equals(script.Lang, "csharp", StringComparison.Ordinal)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            edits.AddRange(ScriptFormatter.Format(filePath, script, settings, cancellationToken));
        }

        if (syntax.Template is { } template)
        {
            edits.AddRange(TemplateFormatter.Format(template, settings));
        }

        foreach (var style in syntax.Styles)
        {
            edits.AddRange(StyleFormatter.Format(style, settings));
        }

        edits.Sort((left, right) => left.Start.CompareTo(right.Start));
        return Verify(text, blocks.Count, edits) ? edits : Array.Empty<FormattingEdit>();
    }

    /// <summary>Applies non-overlapping edits, sorted by offset, to <paramref name="text"/>.</summary>
    internal static string Apply(string text, IReadOnlyList<FormattingEdit> edits)
    {
        var builder = new StringBuilder(text.Length);
        var position = 0;
        foreach (var edit in edits)
        {
            builder.Append(text, position, edit.Start - position);
            builder.Append(edit.NewText);
            position = edit.End;
        }

        builder.Append(text, position, text.Length - position);
        return builder.ToString();
    }

    /// <summary>Removes every whitespace character, for the whitespace-only check.</summary>
    internal static string StripWhitespace(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            if (!char.IsWhiteSpace(character))
            {
                builder.Append(character);
            }
        }

        return builder.ToString();
    }

    private static List<SingleFileComponentBlock> GetBlocks(LanguageDocumentSyntax syntax)
    {
        var blocks = new List<SingleFileComponentBlock>();
        if (syntax.Template is not null)
        {
            blocks.Add(syntax.Template);
        }

        if (syntax.Script is not null)
        {
            blocks.Add(syntax.Script);
        }

        blocks.AddRange(syntax.Styles);
        blocks.AddRange(syntax.CustomBlocks);
        blocks.Sort((left, right) => left.Location.Start.Offset.CompareTo(right.Location.Start.Offset));
        return blocks;
    }

    private static void AddContainerEdits(
        string text,
        List<SingleFileComponentBlock> blocks,
        FormattingSettings settings,
        List<FormattingEdit> edits)
    {
        ReplaceGap(text, 0, blocks[0].Location.Start.Offset, string.Empty, edits);
        for (var index = 1; index < blocks.Count; index++)
        {
            ReplaceGap(
                text,
                blocks[index - 1].Location.End.Offset,
                blocks[index].Location.Start.Offset,
                settings.NewLine + settings.NewLine,
                edits);
        }

        if (settings.InsertFinalNewline)
        {
            ReplaceGap(text, blocks[^1].Location.End.Offset, text.Length, settings.NewLine, edits);
        }
    }

    // A gap that holds anything besides whitespace (a container comment, stray text the parser
    // tolerated) is the author's and stays exactly as written.
    private static void ReplaceGap(string text, int start, int end, string replacement, List<FormattingEdit> edits)
    {
        if (end < start)
        {
            return;
        }

        var gap = text.AsSpan(start, end - start);
        if (!FormattingEdit.IsWhitespace(gap) || gap.SequenceEqual(replacement.AsSpan()))
        {
            return;
        }

        edits.Add(new FormattingEdit(start, end - start, replacement));
    }

    private static bool Verify(string text, int blockCount, List<FormattingEdit> edits)
    {
        if (edits.Count == 0)
        {
            return true;
        }

        for (var index = 0; index < edits.Count; index++)
        {
            var edit = edits[index];
            if (edit.Start < 0 ||
                edit.End > text.Length ||
                (index > 0 && edit.Start < edits[index - 1].End) ||
                !FormattingEdit.IsWhitespace(text.AsSpan(edit.Start, edit.Length)) ||
                !FormattingEdit.IsWhitespace(edit.NewText.AsSpan()))
            {
                return false;
            }
        }

        var formatted = Apply(text, edits);
        if (!string.Equals(StripWhitespace(formatted), StripWhitespace(text), StringComparison.Ordinal))
        {
            return false;
        }

        // A whitespace edit can still move a '}' to column 0 inside @script, which would end the block
        // early. Re-parsing catches that and any other change to the container's structure.
        var result = SingleFileComponentParser.Parse(formatted);
        var descriptor = result.Descriptor;
        var formattedBlockCount =
            (descriptor.Template is null ? 0 : 1) +
            (descriptor.Script is null ? 0 : 1) +
            descriptor.Styles.Count +
            descriptor.CustomBlocks.Count;
        return result.Errors.Count == 0 && formattedBlockCount == blockCount;
    }
}
