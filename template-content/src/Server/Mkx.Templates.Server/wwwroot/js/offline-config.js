(() => {
    'use strict';
    const settings = document.documentElement.dataset;
    const samplePrefetch = settings.mkxOfflineSamplePrefetch;
    // Product adapter: register only explicitly approved API groups and default reads.
    // Project-name replacement namespaces storage; the server supplies the actual
    // claim prefix (nameof uses the final namespace segment for multi-part names).
    globalThis.MkxOfflineConfig = Object.freeze({
        appId: 'Mkx.Templates',
        claimPrefix: settings.mkxOfflineClaimPrefix || '\u0000',
        authPath: '/api/Account/auth-state',
        healthPath: '/health/ready',
        logoutPath: '/api/Account/Logout',
        groups: samplePrefetch ? ['SampleItems'] : [],
        prefetch: samplePrefetch ? [samplePrefetch] : [],
        mutationGroups(method, path) {
            if (['POST','DELETE'].includes(method) && /^\/api\/push\/subscriptions$/i.test(path))
                return []; // Device registration is independent of business records.
            // Unknown and cross-domain mutations invalidate every business group.
            return null;
        }
    });
})();
