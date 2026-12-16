// Loads syntaxes/viu.tmLanguage.json into the same TextMate engine Visual Studio Code runs
// (vscode-textmate over vscode-oniguruma) so the grammar can be asserted without an editor host.
// The embedded C# and CSS grammars belong to Visual Studio Code, not to this package, so they are
// stubbed as empty grammars: these tests pin the regions and scopes the Viu grammar owns, and the
// boundaries at which it hands text to source.cs and source.css.
import { readFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import path from 'node:path';

const require = createRequire(import.meta.url);
const textmate = require('vscode-textmate');
const oniguruma = require('vscode-oniguruma');

const packageDirectory = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..');

let grammarPromise;

async function loadGrammar() {
    const wasmPath = require.resolve('vscode-oniguruma/release/onig.wasm');
    const wasm = await readFile(wasmPath);
    await oniguruma.loadWASM(wasm.buffer.slice(wasm.byteOffset, wasm.byteOffset + wasm.byteLength));

    const viuGrammarText = await readFile(
        path.join(packageDirectory, 'syntaxes', 'viu.tmLanguage.json'),
        'utf8');

    const registry = new textmate.Registry({
        onigLib: Promise.resolve({
            createOnigScanner: (patterns) => new oniguruma.OnigScanner(patterns),
            createOnigString: (text) => new oniguruma.OnigString(text)
        }),
        loadGrammar: async (scopeName) => {
            if (scopeName === 'source.viu') {
                return textmate.parseRawGrammar(viuGrammarText, 'viu.tmLanguage.json');
            }

            if (scopeName === 'source.cs' || scopeName === 'source.css') {
                return { scopeName, patterns: [], repository: {} };
            }

            return null;
        }
    });

    return registry.loadGrammar('source.viu');
}

/**
 * Tokenizes a whole document and returns one entry per line: the line text and its tokens, each
 * with the token text, start column, and full scope stack.
 */
export async function tokenize(text) {
    grammarPromise ??= loadGrammar();
    const grammar = await grammarPromise;
    const lines = text.split('\n');
    let state = textmate.INITIAL;
    const result = [];
    for (const line of lines) {
        const lineResult = grammar.tokenizeLine(line, state);
        result.push({
            line,
            tokens: lineResult.tokens.map((token) => ({
                text: line.substring(token.startIndex, token.endIndex),
                startIndex: token.startIndex,
                scopes: token.scopes
            }))
        });
        state = lineResult.ruleStack;
    }

    return result;
}

/** Returns the scope stack of the first token on the given line whose text is exactly `text`. */
export function scopesOf(lines, lineIndex, text) {
    const token = lines[lineIndex].tokens.find((candidate) => candidate.text === text);
    if (!token) {
        const available = lines[lineIndex].tokens.map((candidate) => JSON.stringify(candidate.text)).join(', ');
        throw new Error(`Line ${lineIndex} (${JSON.stringify(lines[lineIndex].line)}) has no token ${JSON.stringify(text)}; tokens: ${available}`);
    }

    return token.scopes;
}

/** Returns the scope stack at column 1 of a line: the scope Visual Studio Code reads the line's language from. */
export function scopesAtLineStart(lines, lineIndex) {
    return lines[lineIndex].tokens[0].scopes;
}
