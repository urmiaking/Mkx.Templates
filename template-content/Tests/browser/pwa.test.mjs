import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import vm from 'node:vm';
const source = readFileSync(new URL('../../src/Server/Mkx.Templates.Server/wwwroot/service-worker.template.js', import.meta.url), 'utf8').replace('__OFFLINE_MODE__', JSON.stringify('ReadOnly')).replace('__BUILD_ID__', 'test-build').replace('__PRECACHE_ASSETS__', JSON.stringify({'/_framework/app.wasm':'/_framework/app.hash.wasm','/_framework/app.hash.wasm':'/_framework/app.hash.wasm','/_framework/app.pdb':'/_framework/app.hash.pdb','/_framework/app.hash.pdb':'/_framework/app.hash.pdb'}));
function worker(mode = "ReadOnly") {
    const handlers = new Map(), stores = new Map();
    let skipped = 0, offline = false, missing = null; const messages = [];
    const key = request => typeof request === 'string' ? new URL(request, 'https://example.test').href : request.url;
    const cache = name => {
        if (!stores.has(name)) stores.set(name, new Map());
        const data = stores.get(name);
        return { addAll: async urls => urls.forEach(url => data.set(key(url), new Response('offline-page'))),
            match: async request => data.get(key(request))?.clone(), put: async (request,response) => data.set(key(request), response) };
    };
    const self = { location: { origin: 'https://example.test' }, clients: { claim: async () => {}, matchAll: async () => [{postMessage: message => messages.push(message)}] },
        addEventListener: (name,handler) => handlers.set(name, handler), skipWaiting: async () => { skipped++; } };
    vm.runInNewContext(source.replace('const MODE = "ReadOnly";', 'const MODE = '+JSON.stringify(mode)+';'), { self, URL, Response, Request: class extends Request { constructor(url,init){ super(new URL(url,'https://example.test'),init); } }, caches: { open: async name => cache(name), keys: async () => [...stores.keys()], delete: async name => stores.delete(name) },
        fetch: async request => { if (offline) throw new TypeError('offline'); const response = new Response(request.url.endsWith('/offline-app-shell') ? '<script type="importmap">{"imports":{"_framework/resource-collection.js":"./_framework/resource-collection.TEST.js"}}</script><div>offline-page</div>' : 'network', { status: new URL(request.url).pathname === missing ? 404 : request.status || 200, headers: { 'Content-Type': (request.url.endsWith('.html') || request.url.endsWith('/offline-app-shell')) ? 'text/html' : 'application/octet-stream', 'Cache-Control': request.private ? 'private' : 'public' } }); Object.defineProperty(response,'type',{value:'basic'}); return response; } });
    async function dispatch(name, properties = {}) {
        let response;
        const pending = [];
        handlers.get(name)({ ...properties, waitUntil: promise => pending.push(promise), respondWith: promise => { response = promise; } });
        await Promise.all(pending);
        return response ? await response : undefined;
    }
    return { stores, cache, dispatch, messages, get skipped() { return skipped; }, goOffline: () => { offline = true; }, failAsset: path => { missing = path; } };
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
    app.goOffline(); const response = await app.dispatch('fetch',{request:request('/users',{mode:'navigate'})}); assert.match(await response.text(),/offline-page/);
});
function page({ dirty = false, firstInstall = false, waiting = true, local, session,
    agent = 'test', path = '/dashboard', standalone = false } = {}) {
    const helper = readFileSync(new URL('../../src/Server/Mkx.Templates.Server/wwwroot/js/pwa-helper.js', import.meta.url), 'utf8');
    const handlers = new Map(), docHandlers = new Map(), winHandlers = new Map(), loadHandlers = [], messages = [], timers = new Map();
    const intervals = [], panels = [];
    let reloads = 0, timerId = 0, checks = 0, now = 1000000;
    const nextWorker = { state: 'installed', postMessage: message => messages.push(message), addEventListener: (name, handler) => handlers.set('worker-' + name, handler) };
    const registration = { waiting: waiting ? nextWorker : null, installing: null, addEventListener: (name, handler) => handlers.set(name, handler),
        update: async () => { checks++; } };
    const serviceWorker = { controller: firstInstall ? null : {}, addEventListener: (name, action) => handlers.set(name, action), register: async () => registration };
    const document = { baseURI: 'https://example.test/', visibilityState: 'visible', readyState: 'loading', addEventListener: (name, action) => docHandlers.set(name, action), querySelector: () => dirty ? {} : null,
        getElementById: id => panels.find(p => p.id === id && !p.removed), body: { append(panel) { panels.push(panel); } },
        createElement: tag => ({ tag, children: [], textContent: '', setAttribute() {}, removeAttribute(name) { delete this[name]; }, append(...children) { this.children.push(...children); }, remove() { this.removed = true; } }) };
    const context = { URL, document, navigator: { userAgent: agent, standalone, serviceWorker },
        window: { localStorage: local, sessionStorage: session, addEventListener: (name, action) => { if (name === 'load') loadHandlers.push(action); else winHandlers.set(name, action); } },
        location: { pathname: path, reload: () => reloads++ }, sessionStorage: { getItem: () => null, setItem() {} },
        matchMedia: () => ({ matches: false }), Date: { now: () => now },
        setTimeout: callback => { const id = ++timerId; timers.set(id, callback); return id; },
        clearTimeout: id => timers.delete(id), setInterval: callback => intervals.push(callback) };
    vm.runInNewContext(helper, context);
    return {
        messages, panels, registration, nextWorker, docHandlers, winHandlers, handlers,
        start: () => loadHandlers[0](), onLoad: () => loadHandlers.at(-1)(),
        rerun: () => vm.runInNewContext(helper, context),
        get loadCount() { return loadHandlers.length; },
        setDirty: value => { dirty = value; },
        setVisibility: value => { document.visibilityState = value; },
        advance: ms => { now += ms; },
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
    assert.equal(app.messages.length, 1);
    await app.poll();
    assert.equal(app.checks, 2);
    assert.equal(app.messages.length, 2); // The installed worker has not acknowledged activation.
    assert.ok(app.messages.every(x => x.action === 'activateUpdate'));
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
test('offline shell dependencies are precached and never depend on network', async () => {
    const app = worker(); await app.dispatch('install'); app.goOffline();
    for (const path of ['/icon-192.png','/icon-512.png','/favicon.png']) {
        const response = await app.dispatch('fetch',{request:request(path)});
        assert.equal(await response.text(),'network');
    }
});
test('online errors do not silently render stale information', async () => {
    const app = worker(); await app.dispatch('install');
    for (const status of [401,403]) {
        const response = await app.dispatch('fetch',{request:request('/',{mode:'navigate',status})});
        assert.equal(response.status,status);
    }
});
test('logout is network-only and broadcasts revocation only on success', async () => {
    const app = worker();
    await app.dispatch('fetch',{request:request('/api/Account/Logout',{method:'POST',status:403})});
    assert.equal(app.messages.length,0);
    await app.dispatch('fetch',{request:request('/api/Account/Logout',{method:'POST'})});
    assert.equal(app.messages[0].action,'offline-revoke');
    assert.equal(app.stores.size,0);
});


test('server outage returns public offline fallback, never authenticated HTML', async () => {
    const app = worker(); await app.dispatch('install');
    for (const status of [500,502,503,504]) {
        const response = await app.dispatch('fetch',{request:request('/',{mode:'navigate',status})});
        assert.match(await response.text(),/offline-page/);
    }
});

test('install precaches runtime import map modules, manifest and aliased WASM before offline navigation', async () => {
    const app=worker(); await app.dispatch('install'); app.goOffline();
    for (const path of ['/manifest.json','/_framework/resource-collection.TEST.js','/_framework/app.wasm','/_framework/app.hash.wasm']) {
        const response=await app.dispatch('fetch',{request:request(path)});
        assert.equal(response.ok,true,path);
        assert.equal(await response.text(),'network');
    }
    const response=await app.dispatch('fetch',{request:request('/_framework/dotnet-browser-tools/hot-reload-settings.json')});
    assert.equal((await response.json()).hotReload,false);
});
test('missing required runtime module prevents worker installation', async () => {
    const app=worker(); app.failAsset('/_framework/resource-collection.TEST.js');
    await assert.rejects(app.dispatch('install'),/Offline asset unavailable/);
    assert.equal(app.stores.has('Mkx.Templates-static-test-build'),false);
});

test('worker progress is monotonic and complete only after shell commit', async()=>{
    const app=worker();await app.dispatch('install');
    const progress=app.messages.filter(m=>m.type==='pwa-update-progress');
    assert.equal(progress[0].completed,0);
    assert.ok(progress.every((m,i)=>!i||m.completed>=progress[i-1].completed));
    assert.equal(progress.at(-1).completed,progress.at(-1).total);
    let latest;
    await app.dispatch('message',{data:{action:'getUpdateProgress'},source:{postMessage:m=>latest=m}});
    assert.equal(latest.completed,latest.total);
});
test('failed required asset keeps old cache and never reports complete', async()=>{
    const app=worker();app.cache('Mkx.Templates-static-old');app.failAsset('/_framework/resource-collection.TEST.js');
    await assert.rejects(app.dispatch('install'),/Offline asset unavailable/);
    assert.equal(app.stores.has('Mkx.Templates-static-test-build'),false);
    assert.equal(app.stores.has('Mkx.Templates-static-old'),true);
    assert.ok(app.messages.filter(m=>m.type==='pwa-update-progress').every(m=>m.completed<m.total));
});
test('unknown asset paths do not enter static cache', async()=>{
    const app=worker();
    assert.equal(await app.dispatch('fetch',{request:request('/assets/customer-upload.png')}),undefined);
    assert.equal(app.stores.size,0);
});

test('Debug symbol aliases are available offline without network after successful install',async()=>{
    const app=worker();await app.dispatch('install');app.goOffline();
    for(const path of ['/_framework/app.pdb','/_framework/app.hash.pdb']){
        const response=await app.dispatch('fetch',{request:request(path)});
        assert.equal(response.ok,true,path);
        assert.equal(await response.text(),'network');
    }
});
test('missing Debug symbol prevents a falsely complete worker install',async()=>{
    const app=worker();app.cache('Mkx.Templates-static-old');app.failAsset('/_framework/app.hash.pdb');
    await assert.rejects(app.dispatch('install'),/Offline asset unavailable/);
    assert.equal(app.stores.has('Mkx.Templates-static-test-build'),false);
    assert.equal(app.stores.has('Mkx.Templates-static-old'),true);
});

test('failed icon precache leaves previous build intact and never activates', async()=>{
    const app=worker();app.cache('Mkx.Templates-static-old');app.failAsset('/icon-512.png');
    await assert.rejects(app.dispatch('install'),/Offline asset unavailable/);
    assert.equal(app.stores.has('Mkx.Templates-static-old'),true);
    assert.equal(app.stores.has('Mkx.Templates-static-test-build'),false);
    assert.equal(app.skipped,0);
});
test('Disabled mode installs only the original public notice and icons',async()=>{
    const app=worker('Disabled');await app.dispatch('install');app.goOffline();
    const stored=app.stores.get('Mkx.Templates-static-test-build');
    assert.equal(stored.has('https://example.test/offline.html'),true);
    assert.equal(stored.has('https://example.test/offline-app-shell'),false);
    assert.equal(stored.has('https://example.test/_framework/app.hash.wasm'),false);
    assert.equal((await app.dispatch('fetch',{request:request('/',{mode:'navigate'})})).status,200);
});

test('persistent native form clears only after an acknowledged save, never merely on submit', async () => {
    const app = page({ waiting: false });
    await app.start();
    let revision = '0';
    const form = { isConnected: true, getAttribute: () => revision };
    app.docHandlers.get('input')({ target: { closest: () => form } });
    app.registration.waiting = app.nextWorker;
    app.reconcile();
    assert.equal(app.messages.filter(x => x.action === 'activateUpdate').length, 0);
    // A failed or pending submit does not change the save revision.
    app.retry();
    assert.equal(app.messages.filter(x => x.action === 'activateUpdate').length, 0);
    revision = '1';
    app.setDirty(true);
    app.retry();
    assert.equal(app.messages.filter(x => x.action === 'activateUpdate').length, 0);
    app.setDirty(false);
    app.retry();
    assert.equal(app.messages.filter(x => x.action === 'activateUpdate').length, 1);
    // Edits after a successful save still block reload.
    app.docHandlers.get('change')({ target: { closest: () => form } });
    app.claim(app.nextWorker);
    app.retry();
    assert.equal(app.reloads, 0);
    revision = '2';
    app.retry();
    app.retry();
    assert.equal(app.reloads, 1);
});
test('activation watchdog retries only three times, then offers safe manual recovery', async () => {
    const app = page();
    await app.start();
    const sends = () => app.messages.filter(x => x.action === 'activateUpdate').length;
    assert.equal(sends(), 1);
    app.advance(4999); app.reconcile();
    assert.equal(sends(), 1);
    app.advance(1); app.reconcile();
    assert.equal(sends(), 2);
    app.advance(5000); app.reconcile();
    assert.equal(sends(), 3);
    app.advance(5000); app.reconcile();
    const button = app.panels[0].children[3];
    assert.equal(button.hidden, false);
    assert.equal(button.textContent, 'اعمال نسخه جدید');
    app.advance(60000); app.reconcile();
    assert.equal(sends(), 3);
    // A previously rendered manual action cannot bypass a newly dirty form.
    app.setDirty(true);
    button.onclick();
    assert.equal(sends(), 3);
    assert.equal(app.reloads, 0);
    app.setDirty(false);
    app.reconcile();
    button.onclick();
    assert.equal(sends(), 4);
    assert.equal(button.hidden, true);
    app.claim(app.nextWorker);
    app.retry();
    assert.equal(app.reloads, 1);
});
test('manual reload requires browser-confirmed activated worker and respects unsaved edits', async () => {
    const app = page();
    await app.start();
    app.nextWorker.state = 'activating';
    app.registration.waiting = null;
    app.registration.active = app.nextWorker;
    app.advance(15000); app.reconcile();
    const button = app.panels[0].children[3];
    assert.equal(button.textContent, 'بررسی دوباره');
    button.onclick();
    app.retry();
    assert.equal(app.reloads, 0);
    app.nextWorker.state = 'activated';
    app.advance(15000); app.reconcile();
    assert.equal(button.textContent, 'اعمال نسخه جدید');
    app.setDirty(true);
    button.onclick();
    app.retry();
    assert.equal(app.reloads, 0);
    app.setDirty(false); app.reconcile();
    button.onclick(); app.retry(); app.retry();
    assert.equal(app.reloads, 1);
});
test('mobile resume requests latest installing progress and reconciles missed completion', async () => {
    const app = page({ waiting: false });
    await app.start();
    app.nextWorker.state = 'installing';
    app.registration.installing = app.nextWorker;
    app.handlers.get('updatefound')();
    app.setVisibility('hidden');
    const count = app.messages.filter(x => x.action === 'getUpdateProgress').length;
    app.setVisibility('visible');
    app.winHandlers.get('pageshow')();
    assert.equal(app.messages.filter(x => x.action === 'getUpdateProgress').length, count + 1);
    app.handlers.get('message')({ source: app.nextWorker, data: { type: 'pwa-update-progress', completed: 3, total: 4 } });
    assert.equal(app.panels[0].children[1].value, 75);
    app.setVisibility('hidden');
    app.nextWorker.state = 'installed';
    app.registration.installing = null;
    app.registration.waiting = app.nextWorker;
    app.reconcile();
    assert.equal(app.messages.filter(x => x.action === 'activateUpdate').length, 0);
    app.setVisibility('visible');
    app.docHandlers.get('visibilitychange')();
    assert.equal(app.messages.filter(x => x.action === 'activateUpdate').length, 1);
    app.claim(null, false); app.reconcile();
    app.claim(app.nextWorker, false);
    app.winHandlers.get('pageshow')();
    app.retry();
    assert.equal(app.reloads, 1);
});
test('update activation retries are paused in background and during dirty edits', async () => {
    const app = page(); await app.start();
    const sends = () => app.messages.filter(x => x.action === 'activateUpdate').length;
    app.setVisibility('hidden');
    app.advance(20000); app.reconcile();
    assert.equal(sends(), 1);
    app.setVisibility('visible'); app.setDirty(true);
    app.winHandlers.get('pageshow')();
    assert.equal(sends(), 1);
    app.setDirty(false); app.reconcile();
    assert.equal(sends(), 2);
    app.claim(app.nextWorker);
    app.setVisibility('hidden');
    app.retry(); assert.equal(app.reloads, 0);
    app.setVisibility('visible'); app.winHandlers.get('pageshow')();
    assert.equal(app.reloads, 1);
});
test('DOMContentLoaded starts the update lifecycle before load without duplicate registration', async () => {
    const app = page();
    await app.docHandlers.get('DOMContentLoaded')();
    await app.start();
    assert.equal(app.messages.filter(x => x.action === 'activateUpdate').length, 1);
    assert.equal(app.panels.length, 1);
});

function storage() {
    const data = new Map();
    return { getItem: key => data.get(key) ?? null, setItem: (key, value) => data.set(key, value) };
}
function installEvent(app) {
    let nativeCalls = 0, prevented = 0;
    app.winHandlers.get('beforeinstallprompt')({ preventDefault: () => prevented++, prompt: () => nativeCalls++, userChoice: Promise.resolve() });
    assert.equal(prevented, 1);
    return { calls: () => nativeCalls, panel: app.panels.find(p => p.id === 'pwa-install' && !p.removed) };
}
test('Later suppresses re-offers after reload and in another session, without triggering native installation', () => {
    const local = storage(), app = page({ local, session: storage() });
    const { panel, calls } = installEvent(app);
    assert.equal(panel.children[1].children[0].className, 'ui-button ui-button-filled');
    panel.children[1].children[1].onclick();
    assert.equal(calls(), 0);
    assert.ok(panel.removed);
    assert.equal(installEvent(app).panel, undefined);
    assert.equal(installEvent(page({ local, session: storage() })).panel, undefined);
});
test('denied local storage uses the session; fully disabled storage suppresses for the current document', () => {
    const unavailable = { getItem() { throw Error('denied'); }, setItem() { throw Error('denied'); } };
    const session = storage();
    installEvent(page({ local: unavailable, session })).panel.children[1].children[1].onclick();
    assert.equal(installEvent(page({ local: unavailable, session })).panel, undefined);
    const app = page({ local: unavailable, session: unavailable });
    installEvent(app).panel.children[1].children[1].onclick();
    assert.equal(installEvent(app).panel, undefined);
});
test('the native prompt only opens on Install; account and standalone pages stay clear', async () => {
    const app = page(), { panel, calls } = installEvent(app);
    assert.equal(calls(), 0);
    await panel.children[1].children[0].onclick();
    assert.equal(calls(), 1);
    assert.ok(panel.removed);
    assert.equal(installEvent(page({ path: '/Account/Login' })).panel, undefined);
    assert.equal(installEvent(page({ standalone: true })).panel, undefined);
    app.winHandlers.get('appinstalled')();
    assert.equal(installEvent(app).panel, undefined);
});
test('iOS manual installation hint respects acknowledgement across sessions and historical session dismissal', () => {
    const local = storage(), app = page({ local, agent: 'iPhone' });
    app.onLoad();
    assert.equal(app.panels[0].id, 'pwa-ios');
    app.panels[0].children[1].children[0].onclick();
    const reopened = page({ local, agent: 'iPhone' }); reopened.onLoad();
    assert.equal(reopened.panels.length, 0);
    const legacy = storage(); legacy.setItem('pwa-install','dismissed');
    assert.equal(installEvent(page({ session: legacy })).panel, undefined);
});
