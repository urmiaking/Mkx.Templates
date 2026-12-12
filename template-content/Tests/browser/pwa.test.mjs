import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import vm from 'node:vm';
const source = readFileSync(new URL('../../src/Server/Mkx.Templates.Server/wwwroot/service-worker.template.js', import.meta.url), 'utf8').replace('__BUILD_ID__', 'test-build');
function worker() {
    const handlers = new Map(), stores = new Map();
    let skipped = 0, offline = false, failPrecache = false;
    const progress = [];
    const key = request => typeof request === 'string' ? new URL(request, 'https://example.test').href : request.url;
    const cache = name => {
        if (!stores.has(name)) stores.set(name, new Map());
        const data = stores.get(name);
        return { addAll: async urls => { if (failPrecache && urls.includes('/icon-512.png')) throw new Error('download failed'); urls.forEach(url => data.set(key(url), new Response('offline-page'))); },
            match: async request => data.get(key(request))?.clone(), put: async (request,response) => data.set(key(request), response) };
    };
    const self = { location: { origin: 'https://example.test' }, clients: { claim: async () => {}, matchAll: async () => [{ postMessage: data => progress.push(data) }] },
        addEventListener: (name,handler) => handlers.set(name, handler), skipWaiting: async () => { skipped++; } };
    vm.runInNewContext(source, { self, URL, Response, caches: { open: async name => cache(name), keys: async () => [...stores.keys()], delete: async name => stores.delete(name) },
        fetch: async request => { if (offline) throw new TypeError('offline'); const response = new Response('network', { headers: { 'Content-Type': request.url.endsWith('.html') ? 'text/html' : 'application/octet-stream', 'Cache-Control': request.private ? 'private' : 'public' } }); Object.defineProperty(response,'type',{value:'basic'}); return response; } });
    async function dispatch(name, properties = {}) {
        let response;
        const pending = [];
        handlers.get(name)({ ...properties, waitUntil: promise => pending.push(promise), respondWith: promise => { response = promise; } });
        await Promise.all(pending);
        return response ? await response : undefined;
    }
    return { stores, cache, dispatch, progress, failPrecache: () => { failPrecache = true; }, get skipped() { return skipped; }, goOffline: () => { offline = true; } };
}
const request = (path, extra = {}) => ({ method: 'GET', mode: 'cors', url: new URL(path, 'https://example.test').href, ...extra });
test('worker activates when the page sends the safe activation message', async () => { const app = worker(); await app.dispatch('install'); assert.equal(app.skipped,0); await app.dispatch('message',{data:{action:'ignored'}}); assert.equal(app.skipped,0); await app.dispatch('message',{data:{action:'activateUpdate'}}); assert.equal(app.skipped,1); });
test('activation deletes only obsolete application caches', async () => { const app = worker(); app.cache('unrelated-app'); app.cache('Mkx.Templates-static-old'); await app.dispatch('install'); await app.dispatch('activate'); assert.equal(app.stores.has('unrelated-app'),true); assert.equal(app.stores.has('Mkx.Templates-static-old'),false); assert.equal(app.stores.has('Mkx.Templates-static-test-build'),true); });
test('API, account, writes, logs and cross-origin requests bypass caching', async () => {
    const app = worker();
    for (const value of [request('/api/sample-items'),request('/api/Account/auth-state'),request('/Account/Login'),request('/logs'),request('/_framework/app.wasm',{method:'POST'}),request('https://elsewhere.test/app.wasm')]) assert.equal(await app.dispatch('fetch',{request:value}),undefined);
    assert.equal(app.stores.size,0);
});
test('only public non-HTML static responses are cached and writes are awaited', async () => {
    const app = worker(); await app.dispatch('fetch',{request:request('/_framework/app.wasm')});
    const stored = app.stores.get('Mkx.Templates-static-test-build'); assert.equal(stored.size,1);
    await app.dispatch('fetch',{request:request('/assets/private.json',{private:true})});
    await app.dispatch('fetch',{request:request('/assets/user.html')});
    assert.equal(stored.size,1);
    assert.equal(await app.dispatch('fetch',{request:request('/assets/file.js?token=secret')}),undefined);
});
test('offline navigation uses public fallback and never a saved authenticated shell', async () => {
    const app = worker(); await app.dispatch('install'); await app.dispatch('fetch',{request:request('/users',{mode:'navigate'})});
    assert.equal(app.stores.get('Mkx.Templates-static-test-build').has('https://example.test/users'),false);
    app.goOffline(); const response = await app.dispatch('fetch',{request:request('/users',{mode:'navigate'})}); assert.equal(await response.text(),'offline-page');
});
test('worker reports real completed downloads and replays latest progress', async () => {
    const app = worker();
    await app.dispatch('install');
    assert.deepEqual(app.progress.map(x => x.completed), [0, 1, 2, 3, 4]);
    assert.ok(app.progress.every(x => x.total === 4));
    let snapshot;
    await app.dispatch('message', { data: { action: 'getUpdateProgress' }, source: { postMessage: data => { snapshot = data; } } });
    assert.equal(snapshot.completed, 4);
});
test('failed precache never activates and removes the incomplete cache', async () => {
    const app = worker();
    app.cache('Mkx.Templates-static-old');
    app.failPrecache();
    await assert.rejects(app.dispatch('install'), /download failed/);
    assert.equal(app.stores.has('Mkx.Templates-static-test-build'), false);
    assert.equal(app.stores.has('Mkx.Templates-static-old'), true);
    assert.equal(app.skipped, 0);
    assert.equal(Math.max(...app.progress.map(x => x.completed)), 3);
});
function page({ dirty = false, firstInstall = false, waiting = true } = {}) {
    const helper = readFileSync(new URL('../../src/Server/Mkx.Templates.Server/wwwroot/js/pwa-helper.js', import.meta.url), 'utf8');
    const handlers = new Map(), docHandlers = new Map(), loadHandlers = [], messages = [], timers = new Map();
    const intervals = [], panels = [];
    let reloads = 0, timerId = 0, checks = 0, now = 1000000;
    const nextWorker = { state: 'installed', postMessage: message => messages.push(message), addEventListener: (name, handler) => handlers.set('worker-' + name, handler) };
    const registration = { waiting: waiting ? nextWorker : null, installing: null, addEventListener: (name, handler) => handlers.set(name, handler),
        update: async () => { checks++; } };
    const serviceWorker = { controller: firstInstall ? null : {}, addEventListener: (name, action) => handlers.set(name, action), register: async () => registration };
    const document = { readyState: 'loading', addEventListener: (name, action) => docHandlers.set(name, action), querySelector: () => dirty ? {} : null,
        getElementById: () => null, body: { append(panel) { panels.push(panel); } },
        createElement: tag => ({ tag, children: [], textContent: '', setAttribute() {}, removeAttribute(name) { delete this[name]; }, append(...children) { this.children.push(...children); }, remove() { this.removed = true; } }) };
    const context = { document, navigator: { userAgent: 'test', serviceWorker },
        window: { addEventListener: (name, action) => { if (name === 'load') loadHandlers.push(action); } },
        location: { reload: () => reloads++ }, sessionStorage: { getItem: () => null, setItem() {} },
        matchMedia: () => ({ matches: false }), Date: { now: () => now },
        setTimeout: callback => { const id = ++timerId; timers.set(id, callback); return id; },
        clearTimeout: id => timers.delete(id), setInterval: callback => intervals.push(callback) };
    vm.runInNewContext(helper, context);
    return {
        messages, panels, registration, nextWorker, docHandlers, handlers,
        start: () => loadHandlers[0](),
        rerun: () => vm.runInNewContext(helper, context),
        get loadCount() { return loadHandlers.length; },
        setDirty: value => { dirty = value; },
        claim: (worker, notify = true) => { serviceWorker.controller = worker; if (notify) handlers.get('controllerchange')(); },
        reconcile: () => intervals[1](),
        retry: () => { for (const [id, callback] of [...timers]) { timers.delete(id); callback(); } },
        poll: async () => { now += 300000; await intervals[0](); },
        get reloads() { return reloads; }, get checks() { return checks; }
    };
}
test('helper shows update feedback, activates automatically and reloads only once', async () => {
    const app = page();
    await app.start();
    assert.equal(app.messages.length, 1);
    assert.equal(app.messages[0].action, 'activateUpdate');
    assert.equal(app.panels.length, 1);
    assert.equal(app.panels[0].children[1].value, 100);
    assert.equal(app.reloads, 0);
    app.claim(app.nextWorker);
    app.claim(app.nextWorker);
    app.retry();
    assert.equal(app.reloads, 1);
});
test('helper defers activation and reload while edits or dialogs are active', async () => {
    const app = page({ dirty: true });
    await app.start();
    assert.equal(app.messages.length, 0);
    app.retry();
    assert.equal(app.messages.length, 0);
    app.setDirty(false);
    app.retry();
    assert.equal(app.messages.length, 1);
    app.setDirty(true);
    app.claim(app.nextWorker);
    assert.equal(app.reloads, 0);
    app.setDirty(false);
    app.retry();
    app.retry();
    assert.equal(app.reloads, 1);
});
test('helper protects dirty native forms and handles activation from another tab', async () => {
    const app = page({ waiting: false });
    await app.start();
    const form = { isConnected: true };
    app.docHandlers.get('input')({ target: { closest: () => form } });
    app.claim(app.nextWorker);
    app.retry();
    assert.equal(app.reloads, 0);
    form.isConnected = false;
    app.retry();
    app.retry();
    assert.equal(app.reloads, 1);
});
test('initial service worker claim does not reload; periodic checks discover later releases', async () => {
    const app = page({ firstInstall: true, waiting: false });
    await app.start();
    app.claim({});
    assert.equal(app.reloads, 0);
    app.registration.waiting = app.nextWorker;
    await app.poll();
    await app.poll();
    assert.equal(app.checks, 2);
    assert.equal(app.messages.length, 1);
    app.claim(app.nextWorker);
    app.retry();
    assert.equal(app.reloads, 1);
});

test('installing update shows progress immediately, ignores other workers and keeps one panel', async () => {
    const app = page({ waiting: false });
    await app.start();
    app.nextWorker.state = 'installing';
    app.registration.installing = app.nextWorker;
    app.handlers.get('updatefound')();
    assert.equal(app.panels.length, 1);
    assert.equal(app.panels[0].children[1].value, undefined);
    const message = (source, completed) => app.handlers.get('message')({ source, data: { type: 'pwa-update-progress', completed, total: 4 } });
    message({}, 3);
    assert.equal(app.panels[0].children[1].value, undefined);
    message(app.nextWorker, 1);
    assert.equal(app.panels[0].children[1].value, 25);
    message(app.nextWorker, 3);
    message(app.nextWorker, 2);
    assert.equal(app.panels[0].children[1].value, 75);
    assert.equal(app.panels.length, 1);
    app.nextWorker.state = 'installed';
    app.handlers.get('worker-statechange')();
    assert.equal(app.panels[0].children[1].value, 100);
    assert.equal(app.messages.at(-1).action, 'activateUpdate');
});
test('first installation remains silent, failed update does not activate', async () => {
    const first = page({ waiting: false, firstInstall: true });
    await first.start();
    first.nextWorker.state = 'installing';
    first.registration.installing = first.nextWorker;
    first.handlers.get('updatefound')();
    assert.equal(first.panels.length, 0);
    const app = page({ waiting: false });
    await app.start();
    app.nextWorker.state = 'installing';
    app.registration.installing = app.nextWorker;
    app.handlers.get('updatefound')();
    app.nextWorker.state = 'redundant';
    app.handlers.get('worker-statechange')();
    assert.equal(app.messages.some(x => x.action === 'activateUpdate'), false);
    app.retry();
    assert.equal(app.panels[0].removed, true);
});
test('reconciles a missed installed event at 100 percent and a missed controllerchange', async () => {
    const app = page({ waiting: false });
    await app.start();
    app.nextWorker.state = 'installing';
    app.registration.installing = app.nextWorker;
    app.handlers.get('updatefound')();
    const message = () => app.handlers.get('message')({ source: app.nextWorker, data: { type: 'pwa-update-progress', completed: 4, total: 4 } });
    message();
    assert.equal(app.panels[0].children[1].value, 100);
    assert.match(app.panels[0].children[0].children[1].children[1].textContent, /آماده‌سازی/);
    app.nextWorker.state = 'installed';
    app.registration.installing = null;
    app.registration.waiting = app.nextWorker;
    app.reconcile();
    assert.equal(app.messages.at(-1).action, 'activateUpdate');
    const applying = app.panels[0].children[0].children[1].children[1].textContent;
    message();
    assert.equal(app.panels[0].children[0].children[1].children[1].textContent, applying);
    app.nextWorker.state = 'activated';
    app.registration.waiting = null;
    app.claim(app.nextWorker, false);
    app.reconcile();
    app.retry();
    app.reconcile();
    assert.equal(app.reloads, 1);
});
test('first controller claim ignores late progress and does not show an update or reload', async () => {
    const app = page({ firstInstall: true, waiting: false });
    await app.start();
    app.nextWorker.state = 'installing';
    app.registration.installing = app.nextWorker;
    app.handlers.get('updatefound')();
    app.nextWorker.state = 'activated';
    app.registration.installing = null;
    app.claim(app.nextWorker);
    app.handlers.get('message')({ source: app.nextWorker, data: { type: 'pwa-update-progress', completed: 4, total: 4 } });
    app.reconcile();
    assert.equal(app.panels.length, 0);
    assert.equal(app.reloads, 0);
});
test('activation by another tab during install cannot leave a stale download banner', async () => {
    const app = page({ waiting: false });
    await app.start();
    app.nextWorker.state = 'installing';
    app.registration.installing = app.nextWorker;
    app.handlers.get('updatefound')();
    app.nextWorker.state = 'activating';
    app.registration.installing = null;
    app.reconcile();
    assert.match(app.panels[0].children[0].children[1].children[1].textContent, /اعمال/);
    app.nextWorker.state = 'activated';
    app.claim(app.nextWorker);
    app.retry();
    assert.equal(app.reloads, 1);
});
test('enhanced navigation does not initialize a second update lifecycle', async () => {
    const app = page({ waiting: false });
    await app.start();
    const count = app.loadCount;
    app.rerun();
    assert.equal(app.loadCount, count);
});
