import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import vm from 'node:vm';

const razorSource = fs.readFileSync(
    new URL('../../src/Server/Mkx.Templates.Server/Components/Account/PasskeySubmit.razor', import.meta.url),
    'utf8'
);
const scriptMatch = razorSource.match(/<script>([\s\S]*?)<\/script>/);
assert.ok(scriptMatch, 'PasskeySubmit.razor must contain a <script> block');
const scriptCode = scriptMatch[1];

function createHarness({ isKnownDevice = false, conditionalAvailable = true, getImpl } = {}) {
    const fetchCalls = [];
    const credentialGetCalls = [];
    let submittedFormData = null;
    let formSubmittedCount = 0;
    const storage = new Map();
    if (isKnownDevice) storage.set('DeviceRegisteredPasskey', 'true');

    const formListeners = {};
    const form = {
        addEventListener(type, fn) { formListeners[type] = fn; },
        submit() { formSubmittedCount++; }
    };

    const definedElements = {};
    class FakeHTMLElement {
        constructor(attrs = {}) {
            this._attrs = { ...attrs };
        }
        getAttribute(name) { return this._attrs[name] ?? null; }
        hasAttribute(name) { return Object.prototype.hasOwnProperty.call(this._attrs, name) && this._attrs[name] !== null; }
        setAttribute(name, value) { this._attrs[name] = String(value); }
        attachInternals() {
            return {
                form,
                setFormValue(fd) { submittedFormData = fd; }
            };
        }
    }

    const PublicKeyCredential = {
        parseCreationOptionsFromJSON: (x) => x,
        parseRequestOptionsFromJSON: (x) => x,
        isConditionalMediationAvailable: async () => conditionalAvailable
    };

    const context = {
        HTMLElement: FakeHTMLElement,
        AbortController,
        FormData: class FakeFormData {
            constructor() { this.entries = new Map(); }
            append(k, v) { this.entries.set(k, v); }
            get(k) { return this.entries.get(k) ?? null; }
        },
        localStorage: {
            getItem: (k) => storage.get(k) ?? null,
            setItem: (k, v) => storage.set(k, String(v))
        },
        customElements: {
            define(name, ctor) { definedElements[name] = ctor; }
        },
        navigator: {
            credentials: {
                get: async (opts) => {
                    credentialGetCalls.push(opts);
                    if (getImpl) return await getImpl(opts);
                    return { id: 'cred-1', type: 'public-key' };
                }
            }
        },
        fetch: async (url, options) => {
            fetchCalls.push({ url, options });
            return {
                ok: true,
                status: 200,
                json: async () => ({ challenge: 'abc123', rpId: 'localhost' }),
                text: async () => ''
            };
        },
        console: { error() {}, log() {} }
    };
    context.window = { PublicKeyCredential };
    context.PublicKeyCredential = PublicKeyCredential;

    vm.runInNewContext(scriptCode, context);
    const PasskeySubmitElement = definedElements['passkey-submit'];
    assert.ok(PasskeySubmitElement, 'passkey-submit custom element must be registered');

    return {
        PasskeySubmitElement,
        fetchCalls,
        credentialGetCalls,
        formListeners,
        getSubmittedFormData: () => submittedFormData,
        getFormSubmittedCount: () => formSubmittedCount,
        storage
    };
}

test('conditional mediation posts without username query string and sends antiforgery header', async () => {
    const harness = createHarness({ isKnownDevice: false, conditionalAvailable: true });
    const el = new harness.PasskeySubmitElement({
        name: 'Input.Passkey',
        'username-name': 'Input.Username',
        'request-token-name': 'X-CSRF-TOKEN',
        'request-token-value': 'token-123',
        auto: 'true'
    });

    el.connectedCallback();
    await new Promise((r) => setTimeout(r, 10));

    assert.equal(harness.fetchCalls.length, 1);
    assert.equal(harness.fetchCalls[0].url, '/api/user-accounts/passkeys/request-options');
    assert.equal(harness.fetchCalls[0].options.method, 'POST');
    assert.equal(harness.fetchCalls[0].options.credentials, 'include');
    assert.equal(harness.fetchCalls[0].options.headers['X-CSRF-TOKEN'], 'token-123');
    assert.deepEqual(Object.keys(harness.fetchCalls[0].options.headers), ['X-CSRF-TOKEN']);
    assert.equal(harness.credentialGetCalls[0].mediation, 'conditional');
    assert.equal(harness.getFormSubmittedCount(), 1);
    assert.ok(harness.getSubmittedFormData().get('Input.Passkey.CredentialJson'));
});

test('known device auto modal posts without username, sets data-auto-triggered, and falls back to conditional mediation on cancel', async () => {
    let calls = 0;
    const harness = createHarness({
        isKnownDevice: true,
        conditionalAvailable: true,
        getImpl: async (opts) => {
            calls++;
            if (calls === 1) {
                const err = new Error('User cancelled');
                err.name = 'NotAllowedError';
                throw err;
            }
            return { id: 'cred-fallback', type: 'public-key', mediation: opts.mediation };
        }
    });

    const el = new harness.PasskeySubmitElement({
        name: 'Input.Passkey',
        'username-name': 'Input.Username',
        'request-token-name': 'X-CSRF-TOKEN',
        'request-token-value': 'token-456',
        auto: 'true'
    });

    el.connectedCallback();
    await new Promise((r) => setTimeout(r, 20));

    assert.equal(el.getAttribute('data-auto-triggered'), 'true');
    assert.equal(harness.fetchCalls.length, 2);
    for (const call of harness.fetchCalls) {
        assert.equal(call.url, '/api/user-accounts/passkeys/request-options');
        assert.equal(call.options.method, 'POST');
        assert.equal(call.options.headers['X-CSRF-TOKEN'], 'token-456');
        assert.deepEqual(Object.keys(call.options.headers), ['X-CSRF-TOKEN']);
    }
    assert.equal(harness.credentialGetCalls[0].mediation, undefined);
    assert.equal(harness.credentialGetCalls[1].mediation, 'conditional');
    assert.equal(harness.getFormSubmittedCount(), 1);
});

test('manual passkey button click triggers modal POST without username, while normal form submit is untouched', async () => {
    const harness = createHarness({ isKnownDevice: false, conditionalAvailable: false });
    const el = new harness.PasskeySubmitElement({
        name: 'Input.Passkey',
        'username-name': 'Input.Username',
        'request-token-name': 'X-CSRF-TOKEN',
        'request-token-value': 'token-789'
    });

    el.connectedCallback();
    await new Promise((r) => setTimeout(r, 10));
    assert.equal(harness.fetchCalls.length, 0);

    // Password submit does not preventDefault or call passkey endpoint.
    let passwordPrevented = false;
    harness.formListeners.submit({
        submitter: { name: '' },
        preventDefault() { passwordPrevented = true; }
    });
    assert.equal(passwordPrevented, false);
    assert.equal(harness.fetchCalls.length, 0);

    // Manual passkey button submit prevents default and triggers modal POST.
    let passkeyPrevented = false;
    harness.formListeners.submit({
        submitter: { name: '__passkeySubmit' },
        preventDefault() { passkeyPrevented = true; }
    });
    await new Promise((r) => setTimeout(r, 10));
    assert.equal(passkeyPrevented, true);
    assert.equal(harness.fetchCalls.length, 1);
    assert.equal(harness.fetchCalls[0].url, '/api/user-accounts/passkeys/request-options');
    assert.equal(harness.fetchCalls[0].options.method, 'POST');
    assert.equal(harness.credentialGetCalls[0].mediation, undefined);
    assert.equal(harness.getFormSubmittedCount(), 1);
});
