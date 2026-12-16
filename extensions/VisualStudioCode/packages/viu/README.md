# Viu for Visual Studio Code

A Visual Studio Code extension for Viu single-file components: a `.viu` language contribution with a
container grammar, and a client that starts the standalone Viu language server over stdio.

## Status

**Release status.** The package compiles, packages, and starts the same language server the Visual
Studio extension ships. Release automation targets the Visual Studio Code Marketplace through the
protected owner setup in [`docs/RELEASING.md`](../../../../docs/RELEASING.md). Open VSX publication
and a gallery banner remain deferred; the source `version` stays a placeholder
because release packaging injects the numeric central version without modifying the manifest.

What is deliberately deferred:

- Open VSX publication.
- Semantic tokens. The container grammar is lexical; project-aware template classification,
  component resolution, and `@script` semantic colorization belong to the language server and
  arrive as semantic tokens rather than as TextMate guesses.
- Extension bundling. The client is compiled with `tsc` and ships its `node_modules` production
  dependency; there is no esbuild/webpack step yet.

## Comment toggling and multi-line tags

<kbd>Ctrl</kbd>+<kbd>/</kbd> reads its comment syntax from the language of column 1 of each line.
`package.json` maps the grammar's embedded scopes to the built-in `csharp` and `css` languages, so
a line comments with `//` inside `@script`, with `/* */` inside `<style>`, and with `<!-- -->` in the
template and at the top level. No language-service contribution is involved.

A `<template …>` or `<style …>` opening tag may span lines, as the container parser allows
([FORMAT.md §4](../../../../libraries/Syntax/Assimalign.Viu.Syntax.SingleFileComponent/docs/FORMAT.md)).
The block rule opens on the tag name and a nested rule owns the attributes up to `>` or `/>`, so
the attributes, the template content, and the CSS body are colored however the tag is wrapped.

## Tests

| Command | What it checks | Needs |
| --- | --- | --- |
| `npm run test:grammar` | `syntaxes/viu.tmLanguage.json` in vscode-textmate, the engine Visual Studio Code runs: block regions, multi-line opening tags, template expressions and directives, and the column-1 scope that Ctrl+/ reads | Node only |
| `npm run test:extension` | A real Visual Studio Code opens a `dotnet new viu-app` project and asserts TextMate scopes, per-block comment toggling, a script completion answered by the language server, and Format Document on the script block | A staged `server/<rid>/` payload, `VIU_SMOKE_WORKSPACE` set to the generated project, and a display (`xvfb-run -a` on Linux) |

The `visual-studio-code.yml` lane runs both, and uploads the linux-x64 VSIX the smoke tests ran
against as the `viu-linux-x64-vsix` artifact ([V01.01.12.07.17], #369). Locally:

```powershell
.\extensions\VisualStudioCode\Build.ps1 -Configuration Release -PackageName viu -RuntimeIdentifier linux-x64
dotnet new install .\extensions\dotnet\Assimalign.Viu.Templates\content\viu-app
dotnet new viu-app --name SmokeApplication --output $env:TEMP\viu-smoke
$env:VIU_SMOKE_WORKSPACE = "$env:TEMP\viu-smoke"
npm --prefix extensions/VisualStudioCode/packages/viu run test:extension
```

## What it contributes

| Contribution | Value |
| --- | --- |
| Language id | `viu`, bound to the `.viu` extension |
| Grammar | `source.viu` (`syntaxes/viu.tmLanguage.json`) |
| Language configuration | `language-configuration.json` |
| Activation | `onLanguage:viu` |
| Client | `src/extension.ts` → `out/extension.js`, `vscode-languageclient` 8.x over stdio |
| Server payload | `server/<runtime identifier>/Assimalign.Viu.LanguageServer[.exe]` |

The server provides completion, hover, go-to-definition, find all references, rename, signature
help, symbol highlights, linked opening/closing tag editing, context-aware CSS completion in style
blocks (properties, values, `var(--…)` custom properties, pseudo-classes, at-rules), quick fixes
(add a missing `using`, create an undeclared event handler), diagnostics, document outline,
folding, semantic tokens, and Format Document / Format Selection. The extension turns on `editor.linkedEditing` for `[viu]` by default so that
renaming an opening tag renames its closing tag; set it to `false` in your settings to opt out.
Rename refuses a component parameter or event, because parent templates pass those by name as
attribute strings rather than as C# references ([V01.01.12.07](https://github.com/assimalign/viu/issues/96)).

Formatting changes whitespace only. `@script` C# is formatted the way Visual Studio formats a `.cs`
file. Template and CSS style bodies are re-indented one level per nesting depth. Template content
starts one level deep; top-level style rules start at column 0. Attributes are never re-wrapped, and preformatted text, comments, and quoted
values keep their whitespace. There is exactly one blank line between blocks and one final line
break. Indentation follows your editor settings unless `.editorconfig`
overrides them, and `csharp_*` rules in its `[*.cs]` sections apply to `@script`. Format on save is
off, as it is for every language in Visual Studio Code. To turn it on, add
`"[viu]": { "editor.formatOnSave": true }` to your settings.

Settings: `viu.languageServer.enabled`, `viu.languageServer.path` (point at a server you built
yourself), and `viu.trace.server`.

## The `.vue` decision

**This extension does not claim the `.vue` file extension or contribute a `.vue` language.** Viu
compiles tag-based `.vue` containers as a shipping compatibility feature
([V01.01.06.09](https://github.com/assimalign/viu/issues/250)), and in Visual Studio that feature is
represented by the language server's `viu-vue` protocol document type. The current Visual Studio
host does not claim or reach `.vue` buffers because Web Tools owns that extension. Visual Studio's
language-server contract still requires a declared document type and cannot express an
owning-project condition in that filter. Visual Studio Code has no such constraint, and the calculus
there is different: `.vue` already has a mature ecosystem whose tooling owns that language id. A
second extension declaring `contributes.languages` for `.vue` would fight it for grammar and
language-configuration ownership, for every user, in every workspace.

So the split is:

- The **`viu` language id and the grammar bind to `.viu` only.**
- The **LSP client's document selector additionally carries `{ pattern: '**/*.vue' }`.** A document
  selector is not a language claim: it changes nothing about how Visual Studio Code colors, folds,
  or comments a `.vue` file, and it adds no `.vue` activation event. Because the extension activates
  on `onLanguage:viu`, that pattern can only ever apply inside a session where a `.viu` document was
  already opened — which means a Viu project.
- The **server decides.** It performs a per-document owning-project check and declines any `.vue`
  file whose nearest owning project uses neither `Assimalign.Viu.Sdk` nor
  `Assimalign.Viu.Sdk.Browser` and does not set `ViuVisualStudioLanguageServiceEnabled` to `true`;
  an explicit `false` wins even in a Viu SDK project. Non-Viu `.vue` files in a mixed workspace are
  functionally untouched.

## The grammar approach

Visual Studio Code resolves TextMate scopes freely, so the grammar contributes **real Viu scopes**
rather than mapping Viu constructs onto a fixed set of built-in categories (which is what the
Visual Studio classifier must do — see
[the Visual Studio extension's DESIGN.md](../../../VisualStudio/Assimalign.Viu.VisualStudio/docs/DESIGN.md)).
Two consequences:

1. **Block bodies delegate to embedded languages** instead of re-implementing token rules. `@script`
   bodies embed `source.cs`, `<style>` bodies embed `source.css`, and both interpolation interiors
   and directive attribute values embed `source.cs`. `contributes.grammars.embeddedLanguages` maps
   `meta.embedded.block.csharp`, `meta.embedded.expression.csharp`, and `meta.embedded.block.css` so
   bracket matching and word-based suggestions follow the embedded language.
2. **Viu-specific constructs get their own scopes.** PascalCase and dotted component tags are
   `support.class.component.viu` rather than `entity.name.tag`; `v-*`, `:bind`, `@event`, and
   `#slot` attributes are `entity.other.attribute-name.directive.viu`; interpolation delimiters are
   `punctuation.section.embedded.*.viu`.

The block-slicing rules come from
[`FORMAT.md`](../../../../libraries/Syntax/Assimalign.Viu.Syntax.SingleFileComponent/docs/FORMAT.md), not from a
generic HTML grammar. In particular `@script` ends at the **first later line whose first column is
`}`** (§3.2) — the grammar anchors on `^\}` rather than balancing braces, because that is the
container's actual termination rule. A top-level `<script>` tag is scoped `invalid.illegal`, matching
the parser's error 1017 (§6.2), and the legacy `@template`/`@style` blocks keep coverage for the
duration of their migration window (§6.1).

The `template` region is hand-written with HTML-shaped scopes rather than including
`text.html.basic`: the HTML grammar's own tag rules would claim directive attributes and component
tags before the Viu rules could.

## Build

The language server is a plain stdio LSP executable with no editor coupling. It is published
self-contained and single-file per runtime identifier by
[`build/Targets/Build.LanguageServer.targets`](../../../../build/Targets/Build.LanguageServer.targets) —
the same shared target the Visual Studio extension uses.

```powershell
powershell -ExecutionPolicy Bypass -File .\extensions\VisualStudioCode\Build.ps1
```

This package's `Build.ps1`:

1. publishes the server for every packaged runtime identifier, into
   `_out/extensions/VisualStudioCode/viu/<configuration>/LanguageServer/<rid>/`;
2. stages each payload into `extensions/VisualStudioCode/packages/viu/server/<rid>/`;
3. runs `npm install` and `npm run compile`.

The root orchestrator invokes that package build once per requested runtime identifier and then
creates the corresponding platform-specific VSIX. With no runtime filter it produces the complete
set under `_out/extensions/VisualStudioCode/<configuration>/Vsix/`.

Useful switches:

- `-Configuration Release` — release publish (no symbols in the single file).
- `-RuntimeIdentifier linux-x64` — publish and stage a subset. This is the normal preparation for a
  platform-specific package, because `vsce` has no per-target payload filtering of its own.
- `-SkipNodeBuild` — publish and stage only; skip `npm`.
- `-SkipVsix` — root-orchestrator switch that runs the package builds without invoking `vsce`.

Or run the pieces by hand:

```powershell
npm install
npm run compile      # or: npm run check   (type-check without emitting)
```

### Runtime identifiers

The full set lives in one place — `ViuLanguageServerAllRuntimeIdentifiers` in the shared target —
and `Build.ps1` reads it back rather than restating it. The Visual Studio VSIX deliberately stays at
`win-x64;win-arm64`: it embeds every payload found in its publish directory, and at roughly 18 MB
apiece a five-runtime VSIX would exceed the Marketplace size gate. Each host publishes to its own
`ViuLanguageServerPublishRoot`, and `ViuValidateLanguageServerPayloadRuntimeIdentifiers` fails the
build if a payload the host did not ask for is sitting in its publish directory.

Only Windows runtimes carry an `.exe` suffix; a Linux or macOS payload is
`Assimalign.Viu.LanguageServer` with no extension. The targets, `Build.ps1`, and
`src/extension.ts` all resolve the name from the runtime identifier for that reason.

### Packaging

The root orchestrator packages one VSIX per platform, staging only that platform's payload first,
so a user downloads one server rather than five:

```powershell
powershell -ExecutionPolicy Bypass -File .\extensions\VisualStudioCode\Build.ps1 `
    -Configuration Release `
    -RuntimeIdentifier linux-x64
```

| `vsce --target` | Runtime identifier |
| --- | --- |
| `win32-x64` | `win-x64` |
| `win32-arm64` | `win-arm64` |
| `linux-x64` | `linux-x64` |
| `darwin-x64` | `osx-x64` |
| `darwin-arm64` | `osx-arm64` |

A VSIX built on Windows carries no POSIX file mode, so the staged Linux and macOS payloads arrive
without the executable bit. The client restores it (`chmod 0755`) before spawning the server.

The package-local `Build.ps1` intentionally stops after payload staging and client compilation;
the root `Build.ps1` owns `vsce` invocation for both Visual Studio Code packages.
