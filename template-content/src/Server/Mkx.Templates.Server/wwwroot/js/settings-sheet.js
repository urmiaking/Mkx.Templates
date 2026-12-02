export function isDesktop() {
    return window.matchMedia('(min-width: 960px)').matches;
}

// Native dialog provides top-layer modality and keyboard focus containment.
export function bind(panel) {
    const mobile = window.matchMedia('(max-width: 959.98px)');
    let previousFocus = null;

    function release() {
        if (panel.open) return;
        document.documentElement.classList.remove('settings-sheet-open');
        if (previousFocus?.isConnected && previousFocus.getClientRects().length)
            previousFocus.focus({ preventScroll: true });
        previousFocus = null;
    }

    function close() {
        if (panel.open) panel.close();
        release();
    }

    function open() {
        if (panel.open) return true;
        if (!mobile.matches || !panel.isConnected) return false;
        previousFocus = document.activeElement;
        panel.showModal();
        document.documentElement.classList.add('settings-sheet-open');
        return true;
    }

    function onClick(event) {
        if (event.target instanceof Element && event.target.closest('[data-settings-close], a[href]')) {
            close();
            return;
        }
        if (event.target !== panel) return;
        const rect = panel.getBoundingClientRect();
        if (event.clientX < rect.left || event.clientX > rect.right ||
            event.clientY < rect.top || event.clientY > rect.bottom) close();
    }

    function onViewportChange() {
        if (!mobile.matches) close();
    }

    panel.addEventListener('click', onClick);
    panel.addEventListener('close', release);
    mobile.addEventListener('change', onViewportChange);

    return {
        open,
        close,
        dispose() {
            close();
            panel.removeEventListener('click', onClick);
            panel.removeEventListener('close', release);
            mobile.removeEventListener('change', onViewportChange);
        }
    };
}
