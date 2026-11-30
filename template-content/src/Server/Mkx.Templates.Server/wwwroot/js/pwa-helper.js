(() => {
    let refreshing = false;
    let deferredPrompt;
    const changedForms = new Set();
    const markChanged = event => {
        const form = event.target.closest?.('form');
        if (form) changedForms.add(form);
    };
    document.addEventListener('input', markChanged, { passive: true });
    document.addEventListener('change', markChanged, { passive: true });
    const hasChanges = () => {
        for (const form of changedForms) {
            if (!form.isConnected) changedForms.delete(form);
        }
        return changedForms.size > 0 || Boolean(document.querySelector(
            '[data-unsaved="true"], .ui-form[aria-busy="true"], dialog[open], #app-loading'));
    };
    function banner(id, text, label, action) {
        if (document.getElementById(id)) return;
        const panel = document.createElement('aside'); panel.id = id; panel.className = 'pwa-toast'; panel.setAttribute('aria-live', 'polite');
        const body = document.createElement('p'); body.textContent = text;
        const accept = document.createElement('button'); accept.className = 'pwa-btn'; accept.textContent = label;
        const later = document.createElement('button'); later.className = 'pwa-btn'; later.textContent = 'بعداً';
        accept.onclick = async () => { accept.disabled = true; try { if (await action() !== false) panel.remove(); } finally { accept.disabled = false; } };
        later.onclick = () => { panel.remove(); sessionStorage.setItem(id, 'dismissed'); };
        panel.append(body, accept, later); document.body.append(panel);
    }
    if ('serviceWorker' in navigator) {
        const workers = navigator.serviceWorker;
        let controller = workers.controller;
        let registration;
        let pendingWorker;
        let requestedWorker;
        let pendingReload = false;
        let retryTimer;
        let lastCheck = 0;

        function applyUpdate() {
            if (refreshing || (!pendingWorker && !pendingReload)) return;
            if (hasChanges()) {
                if (retryTimer === undefined) retryTimer = setTimeout(() => {
                    retryTimer = undefined;
                    applyUpdate();
                }, 1000);
                return;
            }
            if (retryTimer !== undefined) {
                clearTimeout(retryTimer);
                retryTimer = undefined;
            }
            if (pendingReload) {
                refreshing = true;
                location.reload();
                return;
            }
            const worker = pendingWorker;
            pendingWorker = undefined;
            if (worker.state !== 'redundant' && worker !== requestedWorker) {
                requestedWorker = worker;
                worker.postMessage({ action: 'activateUpdate' });
            }
        }

        function queueUpdate(worker) {
            if (!worker || worker === requestedWorker) return;
            pendingWorker = worker;
            applyUpdate();
        }

        workers.addEventListener('controllerchange', () => {
            const previous = controller;
            controller = workers.controller;
            if (previous && controller && previous !== controller) {
                pendingReload = true;
                pendingWorker = undefined;
                applyUpdate();
            }
        });

        async function checkForUpdate() {
            if (!registration || Date.now() - lastCheck < 300000) return;
            lastCheck = Date.now();
            try {
                await registration.update();
                queueUpdate(registration.waiting);
            } catch { /* Offline: retry on the next periodic check. */ }
        }

        async function start() {
            try {
                registration = await workers.register('/service-worker.js', { updateViaCache: 'none' });
                lastCheck = Date.now();
                queueUpdate(registration.waiting);
                const watchInstalling = () => {
                    const worker = registration.installing;
                    if (!worker) return;
                    const onStateChange = () => {
                        if (worker.state === 'installed' && workers.controller) queueUpdate(worker);
                    };
                    worker.addEventListener('statechange', onStateChange);
                    onStateChange();
                };
                registration.addEventListener('updatefound', watchInstalling);
                watchInstalling();
                setInterval(checkForUpdate, 300000);
                document.addEventListener('visibilitychange', () => {
                    if (document.visibilityState === 'visible') {
                        applyUpdate();
                        void checkForUpdate();
                    }
                });
            } catch { console.warn('Offline support is unavailable.'); }
        }

        if (document.readyState === 'complete') void start();
        else window.addEventListener('load', start, { once: true });
    }
    window.addEventListener('beforeinstallprompt', event => {
        event.preventDefault(); deferredPrompt = event;
        if (sessionStorage.getItem('pwa-install') !== 'dismissed') banner('pwa-install', 'برای دسترسی سریع‌تر برنامه را نصب کنید.', 'نصب', async () => {
            await deferredPrompt.prompt(); await deferredPrompt.userChoice; deferredPrompt = null;
        });
    });
    window.addEventListener('appinstalled', () => { document.getElementById('pwa-install')?.remove(); deferredPrompt = null; });
    window.addEventListener('load', () => {
        const ios = /iPad|iPhone|iPod/.test(navigator.userAgent);
        if (ios && !navigator.standalone && !matchMedia('(display-mode: standalone)').matches && sessionStorage.getItem('pwa-ios') !== 'dismissed')
            banner('pwa-ios', 'برای نصب در Safari از Share و سپس Add to Home Screen استفاده کنید.', 'متوجه شدم', () => { sessionStorage.setItem('pwa-ios', 'dismissed'); });
    });
})();
