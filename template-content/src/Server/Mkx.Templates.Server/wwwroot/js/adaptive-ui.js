// Progressive behavior: no listener is installed until a caller explicitly binds it.
export function bindCombo(host, input, receiver) {
    const owner = host.ownerDocument;
    const open = () => host.dataset.open === 'true';
    function key(event) {
        if (event.target !== input || !open()) return;
        if (event.key === 'ArrowDown' || event.key === 'ArrowUp' || event.key === 'Escape' ||
            (event.key === 'Enter' && host.dataset.active === 'true')) {
            event.preventDefault();
            // Blazor handles the action; do not stop the delegated keyboard event here.
        }
    }
    const dismiss = event => {
        if (open() && !host.contains(event.target)) receiver.invokeMethodAsync('DismissAutocomplete').catch(() => {});
    };
    host.addEventListener('keydown', key);
    owner.addEventListener('pointerdown', dismiss, true);
    owner.addEventListener('focusin', dismiss, true);
    return { dispose() {
        host.removeEventListener('keydown', key);
        owner.removeEventListener('pointerdown', dismiss, true);
        owner.removeEventListener('focusin', dismiss, true);
    } };
}

export function scrollOption(host, id) {
    const row = host.ownerDocument.getElementById(id);
    if (!row || !host.contains(row)) return;
    const scroll = row.closest('.adaptive-combo__popup');
    if (!scroll) return;
    const item = row.getBoundingClientRect(), viewport = scroll.getBoundingClientRect();
    if (item.top < viewport.top) scroll.scrollTop -= viewport.top - item.top;
    else if (item.bottom > viewport.bottom) scroll.scrollTop += item.bottom - viewport.bottom;
}

export function focusFirst(host, selector) {
    host.querySelector(selector)?.focus({ preventScroll: true });
}

const printStyles = new WeakMap();

function ensurePrintStyle(document) {
    if (printStyles.has(document)) return printStyles.get(document);
    const view = document.defaultView;
    const sheet = document.createElement('link');
    sheet.rel = 'stylesheet';
    sheet.href = new URL('../css/adaptive-print.css', import.meta.url).href;
    const load = new Promise(resolve => {
        const finish = ok => {
            view.clearTimeout(timeout);
            sheet.removeEventListener('load', loaded);
            sheet.removeEventListener('error', failed);
            if (!ok) { sheet.remove(); printStyles.delete(document); }
            resolve(ok);
        };
        const loaded = () => finish(true), failed = () => finish(false);
        const timeout = view.setTimeout(failed, 4000);
        sheet.addEventListener('load', loaded, { once: true });
        sheet.addEventListener('error', failed, { once: true });
        document.head.appendChild(sheet);
    });
    printStyles.set(document, load);
    return load;
}

export async function printReport(report) {
    if (!report?.isConnected) return false;
    const document = report.ownerDocument, view = document.defaultView, root = document.documentElement;
    if (!view || typeof view.print !== 'function' || root.dataset.mkxPrinting) return false;
    if (!(await ensurePrintStyle(document)) || !report.isConnected || root.dataset.mkxPrinting) return false;
    const target = report.closest('dialog') ?? report;
    let cleanupTimer;
    const reset = () => {
        delete root.dataset.mkxPrinting;
        delete target.dataset.mkxPrintDialog;
        delete report.dataset.mkxPrintReport;
        view.removeEventListener('afterprint', reset);
        view.clearTimeout(cleanupTimer);
    };
    root.dataset.mkxPrinting = 'true';
    target.dataset.mkxPrintDialog = 'true';
    report.dataset.mkxPrintReport = 'true';
    view.addEventListener('afterprint', reset, { once: true });
    cleanupTimer = view.setTimeout(reset, 120000);
    try { view.print(); return true; }
    catch (error) { reset(); throw error; }
}
