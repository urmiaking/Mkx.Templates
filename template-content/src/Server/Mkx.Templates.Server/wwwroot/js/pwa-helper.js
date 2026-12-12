(() => {
    // Enhanced navigation can execute scripts again; keep one lifecycle per document.
    if (window.__mkxPwaInitialized) return;
    window.__mkxPwaInitialized = true;
    let refreshing = false;
    let deferredPrompt;
    const changedForms = new Map();
    const savedRevision = form => form.getAttribute?.('data-pwa-save-revision') ?? null;
    const markChanged = event => {
        const form = event.target.closest?.('form');
        if (form) changedForms.set(form, savedRevision(form));
    };
    document.addEventListener('input', markChanged, { passive: true });
    document.addEventListener('change', markChanged, { passive: true });
    const hasChanges = () => {
        for (const [form, revision] of changedForms) {
            const current = savedRevision(form);
            if (!form.isConnected || (revision !== null && current !== null && current !== revision)) changedForms.delete(form);
        }
        return changedForms.size > 0 || Boolean(document.querySelector(
            '[data-unsaved="true"], .ui-form[aria-busy="true"], form[aria-busy="true"], dialog[open], #app-loading'));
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
        let installingWorker;
        let updatePanel;
        let progressBar;
        let progressText;
        let phaseText;
        let detailText;
        let reloadTimer;
        let reloadNoticeShown = false;
        let lastProgress = 0;
        let watchInstalling;
        let activationAttempts = 0;
        let activationRequestedAt = 0;
        let recoveryButton;
        let started = false;
        const activationRetryMs = 5000;
        const maxActivationAttempts = 3;
        const activationTimeoutMs = 15000;

        function showUpdate(phase, percent, detail = '', recovery) {
            if (!updatePanel) {
                updatePanel = document.createElement('aside');
                updatePanel.id = 'pwa-update';
                updatePanel.setAttribute('data-permanent', '');
                updatePanel.className = 'pwa-toast pwa-update';
                const header = document.createElement('div');
                header.className = 'pwa-update-header';
                const icon = document.createElement('span');
                icon.className = 'pwa-update-icon';
                icon.setAttribute('aria-hidden', 'true');
                icon.textContent = '↻';
                const titles = document.createElement('div');
                const title = document.createElement('strong');
                title.textContent = 'به‌روزرسانی برنامه';
                phaseText = document.createElement('p');
                phaseText.setAttribute('role', 'status');
                titles.append(title, phaseText);
                progressText = document.createElement('bdi');
                progressText.className = 'pwa-update-percent';
                progressText.setAttribute('aria-hidden', 'true');
                header.append(icon, titles, progressText);
                progressBar = document.createElement('progress');
                progressBar.max = 100;
                progressBar.dir = 'ltr';
                progressBar.setAttribute('aria-label', 'پیشرفت دریافت فایل‌های به‌روزرسانی');
                detailText = document.createElement('p');
                detailText.className = 'pwa-update-detail';
                recoveryButton = document.createElement('button');
                recoveryButton.type = 'button';
                recoveryButton.className = 'pwa-btn pwa-update-action';
                recoveryButton.hidden = true;
                updatePanel.append(header, progressBar, detailText, recoveryButton);
                document.body.append(updatePanel);
            }
            if (updatePanel.isConnected === false) document.body.append(updatePanel);
            if (phaseText.textContent !== phase) phaseText.textContent = phase;
            detailText.textContent = detail;
            recoveryButton.hidden = !recovery;
            recoveryButton.textContent = recovery?.label || '';
            recoveryButton.onclick = recovery?.action || null;
            if (Number.isFinite(percent)) {
                progressBar.value = percent;
                progressText.textContent = new Intl.NumberFormat('fa-IR').format(percent) + '٪';
            } else {
                progressBar.removeAttribute('value');
                progressText.textContent = '';
            }
        }

        function hideUpdate() {
            updatePanel?.remove();
            updatePanel = undefined;
        }

        workers.addEventListener('message', event => {
            reconcileUpdate();
            const data = event.data;
            if (!workers.controller || event.source !== installingWorker || event.source === workers.controller || event.source.state !== 'installing' || data?.type !== 'pwa-update-progress' ||
                !Number.isInteger(data.completed) || !Number.isInteger(data.total) ||
                data.total <= 0 || data.completed < 0 || data.completed > data.total) return;
            const percent = Math.floor(data.completed * 100 / data.total);
            if (percent < lastProgress) return;
            lastProgress = percent;
            const format = new Intl.NumberFormat('fa-IR');
            showUpdate(percent === 100 ? 'در حال آماده‌سازی نسخه جدید' : 'در حال دریافت فایل‌های نسخه جدید', percent,
                format.format(data.completed) + ' از ' + format.format(data.total) + ' فایل آماده شده است.');
        });


        function applyUpdate() {
            if (refreshing || document.visibilityState === 'hidden' || (!pendingWorker && !pendingReload)) return;
            if (hasChanges()) {
                showUpdate('نسخه جدید آماده است', 100, 'پس از پایان ویرایش یا بستن پنجره، برنامه خودکار به‌روزرسانی می‌شود.');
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
                showUpdate('در حال اعمال نسخه جدید', 100, 'برنامه تا لحظاتی دیگر دوباره بارگذاری می‌شود.');
                if (!reloadNoticeShown) {
                    reloadNoticeShown = true;
                    if (reloadTimer === undefined) reloadTimer = setTimeout(() => { reloadTimer = undefined; applyUpdate(); }, 650);
                    return;
                }
                if (reloadTimer !== undefined) return;
                refreshing = true;
                location.reload();
                return;
            }
            const worker = pendingWorker;
            pendingWorker = undefined;
            if (worker.state === 'redundant') { failUpdate(); return; }
            if (worker !== requestedWorker) {
                requestedWorker = worker;
                activationAttempts = 0;
                activationRequestedAt = Date.now();
            }
            if (worker.state === 'installed') sendActivation(worker);
            else watchActivation();
        }

        function sendActivation(worker) {
            if (refreshing || pendingReload || document.visibilityState === 'hidden' || worker !== requestedWorker ||
                worker.state !== 'installed' || worker === workers.controller || hasChanges()) return;
            activationAttempts++;
            activationRequestedAt = Date.now();
            showUpdate('در حال اعمال نسخه جدید', 100, 'در انتظار فعال شدن نسخه جدید.');
            try { worker.postMessage({ action: 'activateUpdate' }); }
            catch { /* A bounded watchdog retries a lost or rejected message. */ }
        }

        function showBlocked() {
            showUpdate('نسخه جدید آماده است', 100, 'پس از پایان ویرایش یا بستن پنجره، برنامه خودکار به‌روزرسانی می‌شود.');
        }

        function recoverActivation(worker) {
            // Never bypass the guard, even after a manual recovery click.
            reconcileUpdate();
            if (refreshing || pendingReload || worker !== requestedWorker || document.visibilityState === 'hidden') return;
            if (hasChanges()) { showBlocked(); return; }
            if (worker.state === 'installed' && registration?.waiting === worker) {
                activationAttempts = 0;
                sendActivation(worker);
            } else if (worker.state === 'activated' && registration?.active === worker) {
                // The browser confirms the complete new worker is active; a new
                // navigation may recover a page that missed controller takeover.
                pendingReload = true;
                applyUpdate();
            } else {
                activationRequestedAt = Date.now();
                showUpdate('در حال اعمال نسخه جدید', 100, 'در انتظار فعال شدن نسخه جدید در این صفحه.');
            }
        }

        function watchActivation() {
            const worker = requestedWorker;
            if (!worker || refreshing || pendingReload || document.visibilityState === 'hidden') return;
            if (worker.state === 'redundant') {
                requestedWorker = undefined;
                failUpdate();
                return;
            }
            if (hasChanges()) { showBlocked(); return; }
            const elapsed = Date.now() - activationRequestedAt;
            if (worker.state === 'installed' && registration?.waiting === worker) {
                if (elapsed < activationRetryMs) return;
                if (activationAttempts < maxActivationAttempts) {
                    sendActivation(worker);
                    return;
                }
                showUpdate('فعال‌سازی نسخه جدید کامل نشد', 100, 'نسخه فعلی قابل استفاده است؛ دوباره برای اعمال نسخه جدید تلاش کنید.',
                    { label: 'اعمال نسخه جدید', action: () => recoverActivation(worker) });
            } else if (elapsed >= activationTimeoutMs) {
                const active = worker.state === 'activated' && registration?.active === worker;
                showUpdate('فعال‌سازی نسخه جدید طولانی شده است', 100,
                    active ? 'نسخه جدید فعال است؛ برای بارگذاری امن صفحه اقدام کنید.' : 'هنوز در انتظار تأیید فعال‌سازی از مرورگر هستیم.',
                    { label: active ? 'اعمال نسخه جدید' : 'بررسی دوباره', action: () => recoverActivation(worker) });
            } else {
                showUpdate('در حال اعمال نسخه جدید', 100, 'در انتظار فعال شدن نسخه جدید در این صفحه.');
            }
        }

        function queueUpdate(worker) {
            if (!worker || !workers.controller || worker === workers.controller || worker.state !== 'installed' || worker === requestedWorker) return;
            if (requestedWorker && requestedWorker !== worker) requestedWorker = undefined;
            pendingWorker = worker;
            applyUpdate();
        }

        function syncController() {
            const previous = controller;
            const current = workers.controller;
            if (previous === current) return;
            // A temporary null controller during mobile resume is not a first install.
            if (!current) return;
            controller = current;
            if (installingWorker === current) installingWorker = undefined;
            if (requestedWorker === current) requestedWorker = undefined;
            if (pendingWorker === current) pendingWorker = undefined;
            if (previous) {
                pendingReload = true;
                pendingWorker = undefined;
                requestedWorker = undefined;
                installingWorker = undefined;
                applyUpdate();
            } else if (!installingWorker && !pendingWorker && !pendingReload) {
                // A previously uncontrolled document has received its first controller.
                hideUpdate();
            }
        }

        function failUpdate() {
            if (!workers.controller || pendingReload) return;
            showUpdate('دریافت نسخه جدید ناموفق بود', undefined, 'نسخه فعلی همچنان قابل استفاده است.');
            setTimeout(() => { if (!installingWorker && !pendingWorker && !requestedWorker && !pendingReload) hideUpdate(); }, 5000);
        }

        function reconcileUpdate() {
            if (refreshing) return;
            syncController();
            if (pendingReload) { applyUpdate(); return; }
            if (registration?.installing?.state === 'installing' && registration.installing !== installingWorker) watchInstalling?.();
            if (installingWorker) {
                const worker = installingWorker;
                if (worker === workers.controller) {
                    installingWorker = undefined;
                    hideUpdate();
                } else if (worker.state === 'installed') {
                    installingWorker = undefined;
                    queueUpdate(worker);
                } else if (worker.state === 'redundant') {
                    installingWorker = undefined;
                    failUpdate();
                } else if (worker.state === 'activating' || worker.state === 'activated') {
                    // Another tab may have requested activation before our statechange.
                    if (workers.controller && requestedWorker !== worker) {
                        requestedWorker = worker;
                        activationAttempts = 0;
                        activationRequestedAt = Date.now();
                        installingWorker = undefined;
                    }
                }
            }
            if (requestedWorker?.state === 'redundant') {
                requestedWorker = undefined;
                failUpdate();
            }
            if (pendingWorker?.state === 'redundant') {
                pendingWorker = undefined;
                failUpdate();
            }
            // The waiting slot is authoritative even if an installed event was delayed.
            queueUpdate(registration?.waiting);
            if (pendingWorker && pendingWorker.state !== 'installed') applyUpdate();
            watchActivation();
        }

        workers.addEventListener('controllerchange', reconcileUpdate);

        async function checkForUpdate() {
            if (!registration || Date.now() - lastCheck < 300000) return;
            lastCheck = Date.now();
            try {
                await registration.update();
                reconcileUpdate();
            } catch { /* Offline: retry on the next periodic check. */ }
        }

        async function start() {
            if (started) return;
            started = true;
            try {
                registration = await workers.register('/service-worker.js', { updateViaCache: 'none' });
                lastCheck = Date.now();
                queueUpdate(registration.waiting);
                watchInstalling = () => {
                    const worker = registration.installing;
                    if (!worker) return;
                    if (installingWorker === worker) return;
                    installingWorker = worker;
                    lastProgress = 0;
                    const onStateChange = () => reconcileUpdate();
                    if (workers.controller && worker !== workers.controller && worker.state === 'installing') {
                        showUpdate('در حال دریافت فایل‌های نسخه جدید', undefined, 'برنامه پس از آماده شدن نسخه جدید، خودکار به‌روزرسانی می‌شود.');
                        try { worker.postMessage({ action: 'getUpdateProgress' }); } catch { /* Worker may have just finished installing. */ }
                    }
                    worker.addEventListener('statechange', onStateChange);
                    onStateChange();
                };
                registration.addEventListener('updatefound', watchInstalling);
                watchInstalling();
                setInterval(checkForUpdate, 300000);
                // A short reconciliation is local only; never request new files here.
                setInterval(() => { if (workers.controller !== controller || installingWorker || pendingWorker || requestedWorker || pendingReload || registration.installing || registration.waiting) reconcileUpdate(); }, 1000);
                const resume = () => {
                    if (document.visibilityState === 'hidden') return;
                    reconcileUpdate();
                    // A frozen/background page can miss progress messages. Ask
                    // the currently installing worker for its latest real count.
                    if (installingWorker?.state === 'installing') {
                        try { installingWorker.postMessage({ action: 'getUpdateProgress' }); } catch {}
                    }
                    void checkForUpdate();
                };
                document.addEventListener('visibilitychange', resume);
                window.addEventListener('pageshow', resume);
                window.addEventListener('online', resume);
            } catch { console.warn('Offline support is unavailable.'); }
        }

        if (document.readyState !== 'loading') void start();
        else {
            document.addEventListener('DOMContentLoaded', start, { once: true });
            window.addEventListener('load', start, { once: true });
        }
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
