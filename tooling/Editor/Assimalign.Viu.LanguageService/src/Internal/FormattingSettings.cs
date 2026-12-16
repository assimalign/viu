using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;

using Microsoft.CodeAnalysis;

namespace Assimalign.Viu.LanguageService;

/// <summary>
/// The formatting settings in force for one document: the editor's request overridden by every
/// <c>.editorconfig</c> setting that applies to the <c>.viu</c> path, plus the <c>.editorconfig</c>
/// files themselves so the C# formatter can read its own <c>csharp_*</c> rules from them.
/// </summary>
internal sealed class FormattingSettings
{
    private FormattingSettings(
        int indentSize,
        bool insertSpaces,
        bool insertFinalNewline,
        bool trimTrailingWhitespace,
        string newLine,
        IReadOnlyList<KeyValuePair<string, string>> editorConfigFiles)
    {
        IndentSize = indentSize;
        InsertSpaces = insertSpaces;
        InsertFinalNewline = insertFinalNewline;
        TrimTrailingWhitespace = trimTrailingWhitespace;
        NewLine = newLine;
        EditorConfigFiles = editorConfigFiles;
    }

    /// <summary>The columns one indentation level occupies.</summary>
    internal int IndentSize { get; }

    /// <summary>Whether indentation uses spaces rather than tab characters.</summary>
    internal bool InsertSpaces { get; }

    /// <summary>Whether the document ends with exactly one line break.</summary>
    internal bool InsertFinalNewline { get; }

    /// <summary>Whether whitespace at the end of a line is removed.</summary>
    internal bool TrimTrailingWhitespace { get; }

    /// <summary>The line break the formatter writes: the document's own, unless <c>end_of_line</c> says otherwise.</summary>
    internal string NewLine { get; }

    /// <summary>The <c>.editorconfig</c> files that apply, as path and text, nearest last.</summary>
    internal IReadOnlyList<KeyValuePair<string, string>> EditorConfigFiles { get; }

    /// <summary>One level of indentation as text.</summary>
    internal string IndentUnit => InsertSpaces ? new string(' ', IndentSize) : "\t";

    /// <summary>
    /// Resolves the settings for <paramref name="filePath"/>. A path that is not on disk (an untitled
    /// document) uses the editor's request alone.
    /// </summary>
    internal static FormattingSettings Resolve(
        string? filePath,
        string documentText,
        LanguageFormattingOptions options)
    {
        var indentSize = options.IndentSize > 0 ? options.IndentSize : 4;
        var insertSpaces = options.InsertSpaces;
        var insertFinalNewline = options.InsertFinalNewline ?? true;
        var trimTrailingWhitespace = options.TrimTrailingWhitespace ?? true;
        var newLine = documentText.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var files = new List<KeyValuePair<string, string>>();

        if (filePath is not null && Path.IsPathRooted(filePath))
        {
            CollectEditorConfigFiles(filePath, files);
            if (files.Count > 0)
            {
                var configs = new List<AnalyzerConfig>(files.Count);
                foreach (var file in files)
                {
                    configs.Add(AnalyzerConfig.Parse(file.Value, file.Key));
                }

                var values = AnalyzerConfigSet.Create(configs)
                    .GetOptionsForSourcePath(filePath)
                    .AnalyzerOptions;
                insertSpaces = Read(values, "indent_style") switch
                {
                    "space" => true,
                    "tab" => false,
                    _ => insertSpaces,
                };
                if (int.TryParse(Read(values, "indent_size"), out var configuredIndent) && configuredIndent > 0)
                {
                    indentSize = configuredIndent;
                }
                else if (Read(values, "indent_size") == "tab" &&
                         int.TryParse(Read(values, "tab_width"), out var tabWidth) && tabWidth > 0)
                {
                    indentSize = tabWidth;
                }

                insertFinalNewline = ReadBoolean(values, "insert_final_newline") ?? insertFinalNewline;
                trimTrailingWhitespace = ReadBoolean(values, "trim_trailing_whitespace") ?? trimTrailingWhitespace;
                newLine = Read(values, "end_of_line") switch
                {
                    "lf" => "\n",
                    "crlf" => "\r\n",
                    _ => newLine,
                };
            }
        }

        return new FormattingSettings(
            indentSize,
            insertSpaces,
            insertFinalNewline,
            trimTrailingWhitespace,
            newLine,
            files);
    }

    // .editorconfig discovery: every directory from the document's up to the file system root, stopping
    // after the first file that declares root = true. Unreadable files are skipped rather than failing
    // the format request, because formatting never depends on a configuration file existing.
    private static void CollectEditorConfigFiles(string filePath, List<KeyValuePair<string, string>> files)
    {
        var directory = Path.GetDirectoryName(filePath);
        while (!string.IsNullOrEmpty(directory))
        {
            var candidate = Path.Combine(directory, ".editorconfig");
            try
            {
                if (File.Exists(candidate))
                {
                    var text = File.ReadAllText(candidate);
                    files.Insert(0, new KeyValuePair<string, string>(candidate, text));
                    if (DeclaresRoot(text))
                    {
                        return;
                    }
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            directory = Path.GetDirectoryName(directory);
        }
    }

    // root = true is only meaningful in the preamble, before the first [section] header.
    private static bool DeclaresRoot(string text)
    {
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.StartsWith('['))
            {
                return false;
            }

            var separator = line.IndexOf('=');
            if (separator > 0 &&
                string.Equals(line.Substring(0, separator).Trim(), "root", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(line.Substring(separator + 1).Trim(), "true", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string? Read(ImmutableDictionary<string, string> values, string key)
        => values.TryGetValue(key, out var value) ? value.Trim().ToLowerInvariant() : null;

    private static bool? ReadBoolean(ImmutableDictionary<string, string> values, string key)
        => Read(values, key) switch
        {
            "true" => true,
            "false" => false,
            _ => null,
        };
}
