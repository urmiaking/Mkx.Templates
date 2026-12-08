import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

const source = readFileSync(new URL('../../src/Server/Mkx.Templates.Server/wwwroot/js/developer-signature.js', import.meta.url), 'utf8');
const host = readFileSync(new URL('../../src/Server/Mkx.Templates.Server/Components/App.razor', import.meta.url), 'utf8');

test('prints the styled developer signature once per document, preserving Mkx', () => {
    const logs = [];
    const existing = () => {};
    const context = vm.createContext({
        window: { Mkx: { existing } },
        console: { log: (...args) => logs.push(args) }
    });
    vm.runInContext(source, context);
    vm.runInContext(source, context);
    assert.equal(logs.length, 2);
    assert.match(logs[0][0], /^%c\+---/);
    const lines = logs[0][0].slice(2).split('\n');
    assert.ok(lines.every(line => line.length === lines[0].length));
    assert.match(logs[1][0], /Masoud Khodadadi/);
    assert.ok(logs.every(([message, style]) => message.startsWith('%c') && style.includes('color:')));
    assert.equal(context.window.Mkx.existing, existing);
    assert.equal((host.match(/js\/developer-signature\.js/g) || []).length, 1);
});

test('prints again for a fresh document without a preexisting Mkx object', () => {
    for (let i = 0; i < 2; i++) {
        const logs = [];
        vm.runInNewContext(source, { window: {}, console: { log: (...args) => logs.push(args) } });
        assert.equal(logs.length, 2);
    }
});
