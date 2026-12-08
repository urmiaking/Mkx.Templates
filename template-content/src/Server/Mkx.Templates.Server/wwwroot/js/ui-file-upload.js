const imageTypes = new Set(['image/jpeg', 'image/png', 'image/webp', 'image/gif', 'image/bmp', 'image/avif']);
export function accepts(file, accept) {
    const rules = (accept || '').split(',').map(x => x.trim().toLowerCase()).filter(Boolean);
    const name = file.name.toLowerCase(), type = (file.type || '').toLowerCase();
    return !rules.length || rules.some(r => r.startsWith('.') ? name.endsWith(r) :
        r.endsWith('/*') ? type.startsWith(r.slice(0,-1)) : type === r);
}
export function canPreview(file) {
    return imageTypes.has((file.type || '').toLowerCase()) && file.size <= 10 * 1024 * 1024;
}
function formatSize(size) {
    const format = n => n.toLocaleString('fa-IR', { maximumFractionDigits: 1 });
    return size >= 1048576 ? format(size / 1048576) + ' MB' : size >= 1024 ? format(size / 1024) + ' KB' : format(size) + ' B';
}
function element(tag, cls, text) {
    const el = document.createElement(tag);
    if (cls) el.className = cls;
    if (text !== undefined) el.textContent = text;
    return el;
}
export function bind(root, preview = true) {
    const input = root.querySelector('input[type=file]');
    const zone = root.querySelector('[data-file-zone]');
    const list = root.querySelector('[data-file-previews]');
    const status = root.querySelector('[data-file-status]');
    let urls = [], show = preview, depth = 0, disposed = false;
    function release() { for (const url of urls) URL.revokeObjectURL(url); urls = []; list.replaceChildren(); }
    function resetDrag() { depth = 0; zone.classList.remove('is-dragging'); }
    function render() {
        release();
        const files = Array.from(input.files || []);
        status.textContent = files.length ? files.length.toLocaleString('fa-IR') + ' فایل انتخاب شد' : '';
        if (!files.length) return;
        if (show) {
            const grid = element('div','ui-file-preview-grid');
            files.slice(0, 12).forEach((file,i) => {
                const row = element('div','ui-file-preview');
                row.style.setProperty('--file-index', String(Math.min(i, 5)));
                const thumb = element('span','ui-file-thumb');
                const ext = file.name.includes('.') ? file.name.split('.').pop().toUpperCase().slice(0,5) : 'FILE';
                const fallback = element('span','ui-file-ext',ext);
                thumb.append(fallback);
                if (canPreview(file)) {
                    const url = URL.createObjectURL(file);
                    urls.push(url);
                    const img = element('img','');
                    img.alt = ''; img.decoding = 'async';
                    img.addEventListener('load', () => { fallback.hidden = true; }, { once: true });
                    img.addEventListener('error', () => { img.remove(); fallback.hidden = false; }, { once: true });
                    img.src = url; thumb.append(img);
                }
                const copy = element('span','ui-file-copy');
                const title = element('strong','',file.name); title.dir = 'auto'; title.title = file.name;
                const size = element('small','',formatSize(file.size)); size.dir = 'ltr';
                copy.append(title,size); row.append(thumb,copy);
                grid.append(row);
            });
            list.append(grid);
            if (files.length > 12) list.append(element('small','ui-file-extra','و ' + (files.length - 12).toLocaleString('fa-IR') + ' فایل دیگر'));
        }
        const clear = element('button','ui-file-clear','پاک کردن انتخاب');
        clear.type = 'button'; clear.disabled = input.disabled;
        clear.addEventListener('click', () => {
            if (input.disabled || disposed) return;
            input.value = '';
            input.dispatchEvent(new Event('change', { bubbles: true }));
            input.focus({ preventScroll: true });
        });
        list.append(clear);
    }
    function hasFiles(e) { return Array.from(e.dataTransfer?.types || []).includes('Files'); }
    function enter(e) {
        if (!hasFiles(e)) return;
        e.preventDefault();
        if (input.disabled) return;
        depth++; zone.classList.add('is-dragging');
    }
    function over(e) {
        if (!hasFiles(e)) return;
        e.preventDefault();
        if (e.dataTransfer) e.dataTransfer.dropEffect = input.disabled ? 'none' : 'copy';
    }
    function leave(e) {
        if (!hasFiles(e)) return;
        depth = Math.max(0, depth - 1);
        if (!depth) resetDrag();
    }
    function drop(e) {
        if (!hasFiles(e)) return;
        e.preventDefault(); resetDrag();
        if (input.disabled) return;
        const files = Array.from(e.dataTransfer.files || []);
        if (!files.length) return;
        if ((!input.multiple && files.length > 1) || files.some(f => !accepts(f,input.accept))) {
            status.textContent = 'نوع یا تعداد فایل‌های انتخاب‌شده مجاز نیست.';
            return;
        }
        try {
            input.files = e.dataTransfer.files;
            input.dispatchEvent(new Event('change', { bubbles: true }));
        } catch { status.textContent = 'مرورگر از رها کردن فایل پشتیبانی نمی‌کند؛ فایل را انتخاب کنید.'; }
    }
    input.addEventListener('change',render);
    zone.addEventListener('dragenter',enter);
    zone.addEventListener('dragover',over);
    zone.addEventListener('dragleave',leave);
    zone.addEventListener('drop',drop);
    render();
    return {
        sync(next) {
            if (disposed) return;
            if (show !== next) { show = next; render(); }
            const clear = list.querySelector('button');
            if (clear) clear.disabled = input.disabled;
            if (input.disabled) resetDrag();
        },
        dispose() {
            disposed = true; release(); resetDrag();
            input.removeEventListener('change',render);
            zone.removeEventListener('dragenter',enter);
            zone.removeEventListener('dragover',over);
            zone.removeEventListener('dragleave',leave);
            zone.removeEventListener('drop',drop);
        }
    };
}
