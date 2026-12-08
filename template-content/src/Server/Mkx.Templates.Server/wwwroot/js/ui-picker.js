// Shared anchored picker, adapted from Yarat's location-picker.js without domain-specific rules.
export function bind(anchor, panel, receiver, options = {}) {
    const trigger = anchor.querySelector('[data-picker-trigger]');
    let disposed = false, visible = false, frame = 0;
    const native = typeof panel.showPopover === 'function';
    function position() {
        if (disposed || !visible || !native) return;
        const r = trigger.getBoundingClientRect(), v = window.visualViewport;
        const left = v?.offsetLeft ?? 0, top = v?.offsetTop ?? 0;
        const right = left + (v?.width ?? window.innerWidth), bottom = top + (v?.height ?? window.innerHeight);
        const gap = 6, edge = 8;
        const below = Math.max(0, bottom - r.bottom - gap - edge), above = Math.max(0, r.top - top - gap - edge);
        const up = below < (options.calendar ? 340 : 150) && above > below;
        const width = Math.max(0, Math.min(Math.max(r.width, options.minWidth || 0), right - left - edge * 2));
        panel.style.width = width + 'px';
        panel.style.left = Math.max(left + edge, Math.min(r.left, right - edge - width)) + 'px';
        panel.style.maxHeight = Math.min(options.maxHeight || 320, up ? above : below) + 'px';
        panel.style.top = (up ? r.top - gap - panel.offsetHeight : r.bottom + gap) + 'px';
    }
    function hide() {
        visible = false;
        if (native && panel.matches(':popover-open')) panel.hidePopover();
        panel.classList.remove('ui-picker-visible');
    }
    function dismiss(restore) {
        if (!visible) return;
        hide();
        receiver.invokeMethodAsync('DismissPickerAsync', restore).catch(() => {});
    }
    function outside(e) { if (!anchor.contains(e.target) && !panel.contains(e.target)) dismiss(false); }
    function keys(e) {
        if (!anchor.contains(e.target)) return;
        if (options.calendar && trigger.contains(e.target) && e.target.matches('input') &&
            ['Enter','ArrowDown',' '].includes(e.key)) e.preventDefault();
        if (!visible) return;
        if (e.key === 'Escape') {
            // Prevent parent native dialog cancellation and Blazor modal Escape handlers.
            e.preventDefault(); e.stopPropagation(); dismiss(true);
        } else if (e.target.matches('[data-picker-search]') && !e.isComposing &&
                   ['ArrowUp','ArrowDown','Enter'].includes(e.key)) e.preventDefault();
    }
    function schedule() { if (!visible || disposed) return; cancelAnimationFrame(frame); frame = requestAnimationFrame(position); }
    document.addEventListener('pointerdown', outside, true);
    document.addEventListener('focusin', outside, true);
    document.addEventListener('keydown', keys, true);
    document.addEventListener('scroll', schedule, true);
    window.addEventListener('resize', schedule);
    window.visualViewport?.addEventListener('resize', schedule);
    window.visualViewport?.addEventListener('scroll', schedule);
    const observer = typeof ResizeObserver === 'function' ? new ResizeObserver(schedule) : null;
    observer?.observe(trigger);
    return {
        sync(open, optionId) {
            if (disposed) return;
            if (!open) { hide(); return; }
            visible = true;
            if (native && !panel.matches(':popover-open')) panel.showPopover();
            panel.classList.toggle('ui-picker-inline', !native);
            panel.classList.add('ui-picker-visible');
            position();
            const item = optionId && document.getElementById(optionId);
            const list = panel.querySelector('.ui-picker-options');
            if (item && list && list.contains(item)) {
                const a = item.getBoundingClientRect(), b = list.getBoundingClientRect();
                if (a.top < b.top) list.scrollTop += a.top - b.top;
                else if (a.bottom > b.bottom) list.scrollTop += a.bottom - b.bottom;
            }
        },
        dispose() {
            disposed = true; hide(); cancelAnimationFrame(frame); observer?.disconnect();
            document.removeEventListener('pointerdown', outside, true);
            document.removeEventListener('focusin', outside, true);
            document.removeEventListener('keydown', keys, true);
            document.removeEventListener('scroll', schedule, true);
            window.removeEventListener('resize', schedule);
            window.visualViewport?.removeEventListener('resize', schedule);
            window.visualViewport?.removeEventListener('scroll', schedule);
        }
    };
}