import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';

const src = await readFile(new URL('../../src/Server/Mkx.Templates.Server/wwwroot/js/ui-picker.js', import.meta.url), 'utf8');
const { bind } = await import('data:text/javascript;base64,' + Buffer.from(src).toString('base64'));

function fixture({ native = true, rect = { left: 12, top: 40, width: 200, bottom: 84 } } = {}) {
    const listeners = new Map(), classes = new Set(), calls = [];
    const eventTarget = { addEventListener: (n, f) => listeners.set(n, f), removeEventListener: (n, f) => { if (listeners.get(n) === f) listeners.delete(n); } };
    const search = { matches: s => s === '[data-picker-search]' || s === 'input' };
    const trigger = { getBoundingClientRect: () => rect, contains: t => t === search };
    let open = false;
    const panel = {
        style: {}, offsetHeight: 100,
        matches: () => open,
        contains: t => t === search,
        classList: { add: n => classes.add(n), remove: n => classes.delete(n), toggle: (n, b) => b ? classes.add(n) : classes.delete(n) },
        querySelector: () => null,
        ...(native ? { showPopover: () => { open = true; }, hidePopover: () => { open = false; } } : {})
    };
    const anchor = { querySelector: () => trigger, contains: t => t === trigger || t === search || t === panel };
    globalThis.document = { ...eventTarget, getElementById: () => null };
    globalThis.window = { ...eventTarget, innerWidth: 320, innerHeight: 600 };
    globalThis.requestAnimationFrame = f => { f(); return 1; };
    globalThis.cancelAnimationFrame = () => {};
    const receiver = { invokeMethodAsync: async (...args) => { calls.push(args); } };
    const event = (key, target = search) => ({ key, target, prevented: false, stopped: false,
        preventDefault() { this.prevented = true; }, stopPropagation() { this.stopped = true; } });
    return { anchor, panel, receiver, calls, classes, listeners, event, isOpen: () => open };
}

test('positions a native popover inside a narrow visual viewport', () => {
    const f = fixture({ rect: { left: 245, top: 450, bottom: 494, width: 70 } });
    const b = bind(f.anchor, f.panel, f.receiver, { minWidth: 320, maxHeight: 300 });
    b.sync(true, null);
    assert.equal(f.isOpen(), true);
    assert.equal(f.panel.style.width, '304px');
    assert.equal(f.panel.style.left, '8px');
    assert.equal(f.panel.style.top, '344px');
    assert.equal(f.panel.style.maxHeight, '300px');
    b.dispose();
    assert.equal(f.isOpen(), false);
    assert.equal(f.listeners.size, 0);
});

test('Escape isolates parent dialog; outside pointer dismisses without focus restoration', () => {
    const f = fixture(), b = bind(f.anchor, f.panel, f.receiver);
    b.sync(true, null);
    const enter = f.event('Enter'); f.listeners.get('keydown')(enter);
    assert.equal(enter.prevented, true); assert.equal(enter.stopped, false);
    const esc = f.event('Escape'); f.listeners.get('keydown')(esc);
    assert.equal(esc.prevented, true); assert.equal(esc.stopped, true);
    assert.deepEqual(f.calls, [['DismissPickerAsync', true]]);
    b.sync(true, null);
    f.listeners.get('pointerdown')({ target: {} });
    assert.deepEqual(f.calls.at(-1), ['DismissPickerAsync', false]);
    b.dispose();
});

test('fallback displays inline without viewport-fixed coordinates', () => {
    const f = fixture({ native: false }), b = bind(f.anchor, f.panel, f.receiver);
    b.sync(true, null);
    assert.equal(f.classes.has('ui-picker-inline'), true);
    assert.equal(f.classes.has('ui-picker-visible'), true);
    assert.equal(f.panel.style.left, undefined);
    b.sync(false, null); assert.equal(f.classes.has('ui-picker-visible'), false);
    b.dispose();
});

test('calendar trigger prevents implicit form submission from Enter', () => {
    const f = fixture(), b = bind(f.anchor, f.panel, f.receiver, { calendar: true });
    const enter = f.event('Enter');
    f.listeners.get('keydown')(enter);
    assert.equal(enter.prevented, true);
    b.dispose();
});
