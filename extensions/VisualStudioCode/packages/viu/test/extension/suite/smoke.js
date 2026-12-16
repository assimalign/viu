// Extension-host smoke tests ([V01.01.12.07.17], #369). They open the viu-app template output and
// assert what a developer sees: TextMate scopes from syntaxes/viu.tmLanguage.json, per-block
// comment toggling, and a completion answered by the Viu language server over LSP.
'use strict';

const assert = require('node:assert/strict');
const vscode = require('vscode');

const extensionId = 'assimalign.viu';

async function openCounter() {
    const [uri] = await vscode.workspace.findFiles('**/Counter.viu', '**/{bin,obj}/**', 1);
    assert.ok(uri, 'the viu-app template output contains Counter.viu');
    const document = await vscode.workspace.openTextDocument(uri);
    const editor = await vscode.window.showTextDocument(document);
    return { uri, document, editor };
}

function findLine(document, predicate, description) {
    for (let index = 0; index < document.lineCount; index++) {
        if (predicate(document.lineAt(index).text)) {
            return index;
        }
    }

    throw new Error(`Counter.viu has no line ${description}`);
}

async function revertActiveEditor() {
    await vscode.commands.executeCommand('workbench.action.files.revert');
}

function assertToken(tokens, text, scope) {
    const match = tokens.find((token) => token.c.trim() === text && token.t.split(' ').includes(scope));
    if (!match) {
        const candidates = tokens
            .filter((token) => token.c.trim() === text)
            .map((token) => token.t)
            .join(' | ');
        assert.fail(`expected a ${JSON.stringify(text)} token scoped ${scope}; found: ${candidates || 'no such token'}`);
    }
}

function labelOf(item) {
    return typeof item.label === 'string' ? item.label : item.label.label;
}

module.exports = [
    ['the extension activates for a .viu document and starts the language server', async () => {
        const { document } = await openCounter();
        assert.equal(document.languageId, 'viu');

        const extension = vscode.extensions.getExtension(extensionId);
        assert.ok(extension, `${extensionId} is loaded under development`);
        // activate() resolves only after the language client has started the server.
        await extension.activate();
        assert.equal(extension.isActive, true);
    }],

    ['the grammar scopes block headers, template expressions and directives, and embedded blocks', async () => {
        const { uri } = await openCounter();
        const tokens = await vscode.commands.executeCommand('_workbench.captureSyntaxTokens', uri);
        assert.ok(Array.isArray(tokens) && tokens.length > 0, 'the workbench returned tokens for Counter.viu');

        assertToken(tokens, 'template', 'entity.name.tag.block.viu');
        assertToken(tokens, '{{', 'punctuation.section.embedded.begin.viu');
        assertToken(tokens, '@click', 'entity.other.attribute-name.directive.viu');
        assertToken(tokens, '@script', 'keyword.control.block.script.viu');
        assertToken(tokens, 'style', 'entity.name.tag.block.viu');

        const scriptToken = tokens.find((token) => token.c.includes('Increment') && token.t.includes('meta.embedded.block.csharp'));
        assert.ok(scriptToken, 'the @script body is scoped meta.embedded.block.csharp');
        const styleToken = tokens.find((token) => token.c.includes('color-scheme') && token.t.includes('meta.embedded.block.css'));
        assert.ok(styleToken, 'the <style> body is scoped meta.embedded.block.css');
    }],

    ['Ctrl+/ comments each block with its own language syntax', async () => {
        const { document, editor } = await openCounter();
        const cases = [
            { line: findLine(document, (text) => text.includes('private void Increment'), 'declaring Increment'), prefix: '//' },
            { line: findLine(document, (text) => text.trim() === 'margin: 0;', 'reading margin: 0;'), prefix: '/*' },
            { line: findLine(document, (text) => text.includes('<h1 id="counter-heading">'), 'with the heading'), prefix: '<!--' }
        ];

        try {
            for (const testCase of cases) {
                const position = new vscode.Position(testCase.line, document.lineAt(testCase.line).firstNonWhitespaceCharacterIndex);
                editor.selection = new vscode.Selection(position, position);
                await vscode.commands.executeCommand('editor.action.commentLine');
                const commented = document.lineAt(testCase.line).text.trimStart();
                assert.ok(
                    commented.startsWith(testCase.prefix),
                    `line ${testCase.line + 1} should start with ${testCase.prefix} but reads ${JSON.stringify(commented)}`);
                await vscode.commands.executeCommand('undo');
            }
        } finally {
            await revertActiveEditor();
        }
    }],

    ['completion inside the script block is answered by the language server', async () => {
        const { uri, document, editor } = await openCounter();
        const closingBrace = findLine(
            document,
            (text) => text === '}',
            'closing the @script block at column 0');
        const probe = '    private void Probe() => Incr';
        try {
            await editor.edit((builder) => builder.insert(new vscode.Position(closingBrace, 0), `${probe}\n`));
            const position = new vscode.Position(closingBrace, probe.length);

            // The server may still be loading the project when the first request arrives; it then
            // answers from the syntax-only path, which also knows the component's declared members.
            let labels = [];
            const deadline = Date.now() + 60000;
            while (Date.now() < deadline) {
                const list = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', uri, position);
                labels = (list?.items ?? []).map(labelOf);
                if (labels.includes('Increment')) {
                    return;
                }

                await new Promise((resolve) => setTimeout(resolve, 1000));
            }

            assert.fail(`completion after 'Incr' did not offer Increment; got ${JSON.stringify(labels.slice(0, 20))}`);
        } finally {
            await revertActiveEditor();
        }
    }],

    ['Format Document formats the script block through the language server', async () => {
        const { uri, document, editor } = await openCounter();
        const closingBrace = findLine(
            document,
            (text) => text === '}',
            'closing the @script block at column 0');
        try {
            await editor.edit((builder) => builder.insert(new vscode.Position(closingBrace, 0), 'private   int    probe;\n'));
            const edits = await vscode.commands.executeCommand(
                'vscode.executeFormatDocumentProvider',
                uri,
                { tabSize: 4, insertSpaces: true });
            assert.ok(Array.isArray(edits) && edits.length > 0, 'the server returned formatting edits');

            const workspaceEdit = new vscode.WorkspaceEdit();
            workspaceEdit.set(uri, edits);
            await vscode.workspace.applyEdit(workspaceEdit);
            assert.equal(document.lineAt(closingBrace).text, '    private int probe;');
        } finally {
            await revertActiveEditor();
        }
    }]
];
