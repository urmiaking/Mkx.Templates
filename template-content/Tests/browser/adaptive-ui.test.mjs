import test from 'node:test';
import assert from 'node:assert/strict';
import { bindCombo, printReport, scrollOption } from '../../src/Server/Mkx.Templates.Server/wwwroot/js/adaptive-ui.js';

function events(additions = {}) {
    const listeners = new Map();
    return Object.assign({
        addEventListener(type, handler) {
            if (!listeners.has(type)) listeners.set(type, new Set());
            listeners.get(type).add(handler);
        },
        removeEventListener(type, handler) { listeners.get(type)?.delete(handler); },
        emit(type, values = {}) {
            const event = { defaultPrevented: false, preventDefault() { this.defaultPrevented = true; }, ...values };
            for (const handler of listeners.get(type) ?? []) handler(event);
            return event;
        }
    }, additions);
}

test('combobox preserves typing, Tab and empty Enter, while preventing active selection from submitting a form', () => {
    const doc = events();
    const input = {};
    const host = events({ ownerDocument: doc, contains: x => x === input, dataset: { open: 'true', active: 'false' } });
    const calls = [];
    const binding = bindCombo(host, input, { invokeMethodAsync: async method => calls.push(method) });
    assert.equal(host.emit('keydown', { key: 'ArrowDown', target: input }).defaultPrevented, true);
    assert.equal(host.emit('keydown', { key: 'Tab', target: input }).defaultPrevented, false);
    assert.equal(host.emit('keydown', { key: 'ب', target: input }).defaultPrevented, false);
    assert.equal(host.emit('keydown', { key: 'Enter', target: input }).defaultPrevented, false);
    host.dataset.active = 'true';
    assert.equal(host.emit('keydown', { key: 'Enter', target: input }).defaultPrevented, true);
    doc.emit('pointerdown', { target: input });
    doc.emit('focusin', { target: {} });
    assert.deepEqual(calls, ['DismissAutocomplete']);
    binding.dispose();
    doc.emit('pointerdown', { target: {} });
    assert.equal(calls.length, 1);
});

test('scrolling a remote option scrolls its own viewport and never the page', () => {
    const panel = { scrollTop: 10, getBoundingClientRect: () => ({ top: 10, bottom: 110 }) };
    const row = { closest: () => panel, getBoundingClientRect: () => ({ top: 100, bottom: 130 }) };
    const host = { ownerDocument: { getElementById: () => row }, contains: () => true };
    scrollOption(host, 'choice');
    assert.equal(panel.scrollTop, 30);
});

test('print stylesheet is lazy; print scope is cleared after printing or a blocked browser print', async () => {
    let loads = 0, prints = 0, shouldThrow = false;
    const root = { dataset: {} };
    const view = events({ setTimeout, clearTimeout, print() {
        prints++;
        assert.equal(root.dataset.mkxPrinting, 'true');
        if (shouldThrow) throw new Error('blocked');
        view.emit('afterprint');
    } });
    const document = {
        defaultView: view, documentElement: root,
        createElement: () => events(),
        head: { appendChild: el => { loads++; queueMicrotask(() => el.emit('load')); } }
    };
    const dialog = { dataset: {} };
    const report = { ownerDocument: document, isConnected: true, closest: () => dialog, dataset: {} };
    assert.equal(loads, 0);
    assert.equal(await printReport(report), true);
    assert.deepEqual(root.dataset, {});
    assert.deepEqual(report.dataset, {});
    assert.equal(loads, 1);
    shouldThrow = true;
    await assert.rejects(printReport(report), /blocked/);
    assert.deepEqual(dialog.dataset, {});
    assert.equal(prints, 2);
    assert.equal(loads, 1);
});
