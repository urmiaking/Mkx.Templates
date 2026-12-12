(() => {
    'use strict';
    const cache=globalThis.MkxOfflineStore, config=globalThis.MkxOfflineConfig;
    if(!cache||globalThis.MkxConnectivity)return;
    const network=globalThis.fetch.bind(globalThis);
    const account=/^\/account(?:\/|$)/i.test(location.pathname);
    if(account){cache.revoke();return;}
    let connection=navigator.onLine?'unknown':'offline', identity='unknown', authPending, lastWarm=0, warming=false, probing=false, warmTimer;
    let authEpoch=0, pendingWrites=0, identityBootstrapAttempted=false;
    const listeners=new Map();
    function status(value){
        const changed=connection!==value;
        connection=value;
        document.documentElement.dataset.mkxConnection=value;
        if(changed)for(const listener of listeners.values())void listener.invokeMethodAsync('ConnectionChanged',value).catch(()=>{});
    }
    function invalidateIdentity(all=true){++authEpoch;identity='unknown';cache.revoke(all);}
    function requestIdentityRefresh(){for(const listener of listeners.values())void listener.invokeMethodAsync('RefreshIdentity').catch(()=>{});}
    status(connection);
    async function fallback(s,key,error,auth=false){
        const principal=await cache.load(s,cache.authPath);
        const saved=principal&&(auth?principal:await cache.load(s,key));
        if(!saved){
            if(auth&&cache.enabled){identity='unknown';return new Response('',{status:503,headers:{'X-Mkx-Offline-Identity':'unavailable'}});}
            if(error instanceof Response)return error;throw error;
        }
        if(auth)identity='cached';
        return new Response(saved.text,{status:200,headers:{'Content-Type':'application/json; charset=utf-8','X-Mkx-Offline':'1','X-Mkx-Cached-At':String(saved.at)}});
    }
    async function handleAuth(request){
        const s=cache.session(), generation=cache.generation(), epoch=authEpoch;
        let response;
        try{response=await network(request);}catch(error){
            if(request.signal.aborted)throw error;status('offline');
            return fallback(s,cache.authPath,error,true);
        }
        if(response.status>=500){status('offline');return fallback(s,cache.authPath,response,true);}
        status('online');
        if(epoch!==authEpoch||!cache.canAcceptGeneration(generation,response.headers.get('X-Mkx-Offline-Scope')))return new Response('',{status:503,headers:{'X-Mkx-Offline-Identity':'unavailable'}});
        if(response.status===401||response.status===403||response.redirected){invalidateIdentity();return response;}
        if(response.ok&&response.headers.get('content-type')?.includes('json')){
            try{
                const info=await response.clone().json();
                if(epoch!==authEpoch||!cache.canAcceptGeneration(generation,response.headers.get('X-Mkx-Offline-Scope')))return new Response('',{status:503,headers:{'X-Mkx-Offline-Identity':'unavailable'}});
                const accepted=await cache.acceptIdentity(info,response.headers.get('X-Mkx-Offline-Scope'),generation);
                if(epoch!==authEpoch)return new Response('',{status:503,headers:{'X-Mkx-Offline-Identity':'unavailable'}});
                identity=accepted?'live':'unknown';
                if(accepted)scheduleWarm();
            }catch{identity='unknown';}
        }
        return response;
    }
    async function queueAuth(request){
        // Serialize authentication reads; older responses cannot replace a newer identity.
        const previous=authPending;
        const pending=(async()=>{if(previous){try{await previous;}catch{}}return handleAuth(request);})();
        authPending=pending;
        try{return await pending;}finally{if(authPending===pending)authPending=null;}
    }
    async function wrapped(input,init){
        let url;
        try { url=new URL(typeof input==='string'||input instanceof URL?input:input.url,location.origin); }
        catch { return network(input,init); }
        if(url.origin!==location.origin||!url.pathname.toLowerCase().startsWith('/api/'))return network(input,init);
        const request=new Request(input,init);
        const key=cache.canonical(url), isGet=request.method==='GET';
        if(isGet&&url.pathname.toLowerCase()===cache.authPath)return queueAuth(request);
        // A hydrated or custom auth provider may not issue auth-state at startup.
        // Restore the gate via the same network-first handshake, never by trusting
        // sessionStorage alone. Share the pending operation across concurrent reads.
        if(isGet&&!authPending&&identity==='unknown'&&cache.enabled&&!identityBootstrapAttempted&&cache.session()){
            identityBootstrapAttempted=true;
            void queueAuth(new Request(new URL(config.authPath,location.origin),{cache:'no-store',signal:AbortSignal.timeout(10000)})).catch(()=>{});
        }
        if(authPending){try{await authPending;}catch{}}
        const s=identity!=='unknown'?cache.session():null, epoch=authEpoch;
        const write=!['GET','HEAD','OPTIONS'].includes(request.method);
        if(write&&!navigator.onLine){status('offline');throw new TypeError('Network unavailable');}
        // Project policies declare independent dependencies; unknown mutations fail safe, so
        // unknown or cross-domain mutations invalidate all; independent mutations use explicit groups.
        const groups=write?(config.mutationGroups?.(request.method,url.pathname)??null):[];
        if(write){pendingWrites++;cache.invalidate(groups);}
        const revisions=cache.captureRevisions();
        let response;
        try{
            response=await network(request);
            if(write&&response.ok&&url.pathname.toLowerCase()===config.logoutPath.toLowerCase()){invalidateIdentity();requestIdentityRefresh();}
            if(response.status>=500){void probe();return isGet&&s?fallback(s,key,response):response;}
            if(response.status===401&&epoch===authEpoch&&(!s||cache.same(s)))invalidateIdentity();
            if(isGet&&s){
                const scope=response.headers.get('X-Mkx-Offline-Scope'),rule=cache.policy(response);
                if(response.status===403||response.status===404||response.ok&&!rule){
                    if(response.status===403&&await cache.load(s,key))cache.invalidate();
                    await cache.remove(s,key);
                }
                if(rule&&scope!==s.scope){if(cache.same(s)){invalidateIdentity();requestIdentityRefresh();}return new Response('',{status:409});}
                if(identity==='live'&&!pendingWrites&&epoch===authEpoch&&cache.same(s)&&response.ok&&!response.redirected&&rule&&
                    response.headers.get('content-type')?.includes('json')&&cache.revisionAt(revisions,rule.group)===cache.revision(rule.group)){
                    try{await cache.save(s,key,await response.clone().text(),rule,cache.revisionAt(revisions,rule.group));}catch{}
                }
            }
            return response;
        }catch(error){
            if(request.signal.aborted)throw error;
            status('offline');
            if(isGet&&s&&epoch===authEpoch)return fallback(s,key,error);
            throw error;
        }finally{
            if(write){pendingWrites--;cache.invalidate(groups);if(response?.ok&&(groups===null||groups.length))scheduleWarm(true);}
        }
    }
    globalThis.fetch=wrapped;
    function scheduleWarm(force=false){
        if(force)lastWarm=0;
        if(warmTimer||warming||!navigator.onLine||Date.now()-lastWarm<300000)return;
        warmTimer=setTimeout(async()=>{
            warmTimer=null;
            if(identity!=='live'||!cache.session()||!navigator.onLine||connection!=='online')return;
            warming=true;lastWarm=Date.now();
            try{
                for(const url of config.prefetch){
                    if(identity!=='live'||!cache.session()||connection!=='online'||pendingWrites)break;
                    try{await wrapped(url,{cache:'no-store',signal:AbortSignal.timeout(10000)});}catch{}
                }
            }finally{warming=false;}
        },2000);
    }
    async function probe(){
        if(probing)return connection;
        if(!navigator.onLine){status('offline');return connection;}
        probing=true;
        try{
            const r=await network(config.healthPath,{cache:'no-store',signal:AbortSignal.timeout(5000)});
            status(r.ok?'online':'offline');
        }catch{status('offline');}finally{probing=false;}
        return connection;
    }
    globalThis.MkxConnectivity={
        subscribe(id,listener){listeners.set(id,listener);return connection;},
        unsubscribe(id){listeners.delete(id);},
        check:probe
    };
    window.addEventListener('offline',()=>status('offline'));
    window.addEventListener('online',()=>void probe());
    window.addEventListener('storage',e=>{
        if(e.key===cache.GENERATION||e.key===null){
            if(!cache.session()&&(identity!=='unknown'||e.oldValue!=null||e.key===null)){invalidateIdentity(false);requestIdentityRefresh();}
        }
    });
    navigator.serviceWorker?.addEventListener('message',e=>{
        if(e.data?.action==='offline-revoke'){invalidateIdentity(false);requestIdentityRefresh();}
    });
    document.addEventListener('click',e=>{
        if(e.target.closest?.('.workspace-signout'))invalidateIdentity();
    },true);
    const interval=Number(document.documentElement.dataset.mkxOfflineHealthSeconds);
    setInterval(probe,Number.isFinite(interval)&&interval>=5&&interval<=300?interval*1000:15000);
    void probe();
})();
