// Grammar tests for syntaxes/viu.tmLanguage.json. Block rules follow the container format in
// libraries/Syntax/Assimalign.Viu.Syntax.SingleFileComponent/docs/FORMAT.md; section numbers below
// refer to that document.
import { test } from 'node:test';
import assert from 'node:assert/strict';

import { scopesAtLineStart, scopesOf, tokenize } from './tokenize.mjs';

function assertHasScope(scopes, expected) {
    assert.ok(
        scopes.includes(expected),
        `expected scope ${expected} in [${scopes.join(', ')}]`);
}

function assertLacksScope(scopes, unexpected) {
    assert.ok(
        !scopes.includes(unexpected),
        `did not expect scope ${unexpected} in [${scopes.join(', ')}]`);
}

test('a single-line template opening tag colors its attributes and its content', async () => {
    const lines = await tokenize([
        '<template lang="html">',
        '  <Card :title="Title" @click="OnClick">{{ Count }}</Card>',
        '</template>'
    ].join('\n'));

    assertHasScope(scopesOf(lines, 0, 'template'), 'entity.name.tag.block.viu');
    assertHasScope(scopesOf(lines, 0, '>'), 'punctuation.definition.tag.end.viu');
    assertHasScope(scopesOf(lines, 1, 'Card'), 'support.class.component.viu');
    assertHasScope(scopesOf(lines, 1, ':title'), 'entity.other.attribute-name.directive.viu');
    assertHasScope(scopesOf(lines, 1, '@click'), 'entity.other.attribute-name.directive.viu');
    assertHasScope(scopesOf(lines, 1, '{{'), 'punctuation.section.embedded.begin.viu');
    assertHasScope(scopesOf(lines, 1, ' Count '), 'meta.embedded.expression.csharp');
    assertHasScope(scopesOf(lines, 2, 'template'), 'entity.name.tag.block.viu');
});

test('a template opening tag split across lines (section 4) still opens the template block', async () => {
    const lines = await tokenize([
        '<template',
        '    lang="html"',
        '    v-if="IsVisible">',
        '  <p>{{ Message }}</p>',
        '</template>',
        '',
        '@script {',
        '}'
    ].join('\n'));

    assertHasScope(scopesOf(lines, 0, 'template'), 'entity.name.tag.block.viu');
    assertHasScope(scopesOf(lines, 1, 'lang'), 'meta.block.template.viu');
    assertHasScope(scopesOf(lines, 2, 'v-if'), 'entity.other.attribute-name.directive.viu');
    assertHasScope(scopesOf(lines, 2, '>'), 'punctuation.definition.tag.end.viu');
    assertHasScope(scopesOf(lines, 3, 'p'), 'entity.name.tag.viu');
    assertHasScope(scopesOf(lines, 3, ' Message '), 'meta.embedded.expression.csharp');
    assertHasScope(scopesOf(lines, 4, 'template'), 'entity.name.tag.block.viu');
    assertHasScope(scopesOf(lines, 6, '@script'), 'keyword.control.block.script.viu');
    assertLacksScope(scopesOf(lines, 6, '@script'), 'meta.block.template.viu');
});

test('a style opening tag split across lines (section 4) delegates its body to CSS', async () => {
    const lines = await tokenize([
        '<style',
        '    scoped',
        '    lang="css">',
        '.card { color: red; }',
        '</style>'
    ].join('\n'));

    assertHasScope(scopesOf(lines, 0, 'style'), 'entity.name.tag.block.viu');
    assertHasScope(scopesOf(lines, 2, '>'), 'punctuation.definition.tag.end.viu');
    assertLacksScope(scopesOf(lines, 2, '>'), 'meta.embedded.block.css');
    assertHasScope(scopesAtLineStart(lines, 3), 'meta.embedded.block.css');
    assertHasScope(scopesOf(lines, 4, 'style'), 'entity.name.tag.block.viu');
    assertLacksScope(scopesOf(lines, 4, 'style'), 'meta.embedded.block.css');
});

test('a single-line style block keeps its CSS region on the same line as the tag', async () => {
    const lines = await tokenize('<style scoped>.a { color: red; }</style>');

    assertHasScope(scopesOf(lines, 0, 'scoped'), 'meta.block.style.viu');
    assertHasScope(scopesOf(lines, 0, '.a { color: red; }'), 'meta.embedded.block.css');
    assertLacksScope(scopesOf(lines, 0, '.a { color: red; }'), 'entity.other.attribute-name.viu');
});

test('a self-closing block tag split across lines opens no content region', async () => {
    const lines = await tokenize([
        '<style',
        '    scoped',
        '/>',
        '@script {',
        '    private int count;',
        '}'
    ].join('\n'));

    assertHasScope(scopesOf(lines, 2, '/>'), 'punctuation.definition.tag.end.viu');
    assertHasScope(scopesOf(lines, 3, '@script'), 'keyword.control.block.script.viu');
    assertLacksScope(scopesOf(lines, 3, '@script'), 'meta.block.style.viu');
    assertHasScope(scopesAtLineStart(lines, 4), 'meta.embedded.block.csharp');
});

test('a nested template slot fragment closes at its own tag, not the outer block (section 4.1)', async () => {
    const lines = await tokenize([
        '<template>',
        '  <Panel>',
        '    <template',
        '        #header>',
        '      <h1>{{ Title }}</h1>',
        '    </template>',
        '    <p>{{ Body }}</p>',
        '  </Panel>',
        '</template>'
    ].join('\n'));

    assertHasScope(scopesOf(lines, 3, '#header'), 'entity.other.attribute-name.directive.viu');
    assertHasScope(scopesOf(lines, 4, ' Title '), 'meta.embedded.expression.csharp');
    assertHasScope(scopesOf(lines, 6, ' Body '), 'meta.embedded.expression.csharp');
    assertHasScope(scopesOf(lines, 6, ' Body '), 'meta.block.template.viu');
    assertHasScope(scopesOf(lines, 7, 'Panel'), 'support.class.component.viu');
});

test('the script block is C# from its first body line to the first column-zero closing brace (section 3.2)', async () => {
    const lines = await tokenize([
        '@script {',
        '    private void OnClick()',
        '    {',
        '    }',
        '',
        '}',
        '<template></template>'
    ].join('\n'));

    assertHasScope(scopesOf(lines, 0, '@script'), 'keyword.control.block.script.viu');
    assertHasScope(scopesOf(lines, 3, '    }'), 'meta.embedded.block.csharp');
    assertHasScope(scopesOf(lines, 5, '}'), 'punctuation.section.block.end.viu');
    assertHasScope(scopesOf(lines, 6, 'template'), 'entity.name.tag.block.viu');
});

// Ctrl+/ (editor.action.commentLine) reads the comment syntax from the language of the token at
// column 1 of the line, and package.json maps the embedded scopes to the csharp and css languages.
// So a line comments with '//' inside '@script', with '/* */' inside <style>, and with '<!-- -->'
// in the template, as long as column 1 of each body line lies inside the embedded scope.
test('column 1 of every block body line carries the scope Ctrl+/ reads its comment syntax from', async () => {
    const lines = await tokenize([
        '<template>',
        '  <p>Hello</p>',
        '</template>',
        '',
        '@script {',
        'private int count;',
        '',
        '    private string name = "";',
        '}',
        '',
        '<style scoped>',
        '.a { color: red; }',
        '',
        '  .b { color: blue; }',
        '</style>'
    ].join('\n'));

    assertLacksScope(scopesAtLineStart(lines, 1), 'meta.embedded.block.csharp');
    assertLacksScope(scopesAtLineStart(lines, 1), 'meta.embedded.block.css');
    for (const lineIndex of [5, 6, 7]) {
        assertHasScope(scopesAtLineStart(lines, lineIndex), 'meta.embedded.block.csharp');
    }

    for (const lineIndex of [11, 12, 13]) {
        assertHasScope(scopesAtLineStart(lines, lineIndex), 'meta.embedded.block.css');
    }

    assertLacksScope(scopesAtLineStart(lines, 4), 'meta.embedded.block.csharp');
    assertLacksScope(scopesAtLineStart(lines, 10), 'meta.embedded.block.css');
});

test('a top-level script tag is scoped invalid (section 6.2)', async () => {
    const lines = await tokenize('<script>var x = 1;</script>');

    assertHasScope(scopesOf(lines, 0, 'script'), 'invalid.illegal.script-tag.viu');
});
