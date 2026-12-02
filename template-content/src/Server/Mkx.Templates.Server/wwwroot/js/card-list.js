/* Observe the natural page-scroll sentinel. Re-arm only after a batch renders. */
export function bind(sentinel, receiver) {
    if (!('IntersectionObserver' in window)) return { arm: () => false, dispose() {} };
    let observer;
    return {
        arm(generation) {
            observer?.disconnect();
            if (!sentinel.isConnected) return false;
            const current = new IntersectionObserver(entries => {
                if (observer !== current || !entries.some(entry => entry.isIntersecting)) return;
                observer = null;
                current.disconnect();
                receiver.invokeMethodAsync('OnEndVisible', generation).catch(() => {});
            }, { root: null, rootMargin: '0px 0px 240px 0px' });
            observer = current;
            observer.observe(sentinel);
            return true;
        },
        dispose() {
            observer?.disconnect();
            observer = null;
        }
    };
}
