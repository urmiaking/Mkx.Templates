(() => {
    'use strict';
    const config = globalThis.MkxOfflineConfig;
    if (!config || globalThis.MkxOfflineStore) return;
    const settings = document.documentElement.dataset;
    const bounded = (value, fallback, min, max) => Number.isFinite(+value) && +value >= min && +value <= max ? +value : fallback;
    const schema = settings.mkxOfflineSchema || 'development';
    const enabled = (settings.mkxOfflineMode || 'ReadOnly') === 'ReadOnly';
    const TTL = bounded(settings.mkxOfflineMaxAge,24,1,168)*3600000;
    const MAX_TOTAL = bounded(settings.mkxOfflineMaxMb,50,4,200)*1048576, MAX_ENTRY = 2*1048576, MAX_ENTRIES = 250;
    const prefix = config.appId+'.offline.v3.', SESSION=prefix+'session', GENERATION=prefix+'generation', REVISION=prefix+'revision';
    const DB=config.appId+'WorkspaceCache';
    const encoder=new TextEncoder(), decoder=new TextDecoder();
    const random=n=>crypto.getRandomValues(new Uint8Array(n));
    const get=k=>{try{return localStorage.getItem(k);}catch{return null;}};
    const parse=s=>{try{return JSON.parse(s);}catch{return null;}};
    const generation=()=>get(GENERATION);
    const groupKey=group=>REVISION+'.'+group;
    const globalRevision=()=>get(REVISION)||'initial';
    const revision=group=>globalRevision()+'|'+(group?get(groupKey(group))||'initial':'initial');
    function captureRevisions(){
        const base=globalRevision();
        const groups=Object.fromEntries((config.groups||[]).map(group=>[group,base+'|'+(get(groupKey(group))||'initial')]));
        return {base,groups};
    }
    const revisionAt=(snapshot,group)=>snapshot.groups[group]||snapshot.base+'|initial';
    function session(){
        try {
            const s=parse(sessionStorage.getItem(SESSION));
            return enabled && s?.schema===schema && s.generation===generation() &&
                typeof s.scope==='string' && Array.isArray(s.key)&&s.key.length===32 ? s:null;
        }catch{return null;}
    }
    const same=s=>!!s&&session()?.id===s.id;
    function begin(scope){
        let g=generation(), owner=parse(g);
        if(owner?.scope!==scope || owner?.schema!==schema){
            g=JSON.stringify({scope,schema,id:crypto.randomUUID()});
            localStorage.setItem(GENERATION,g);
        }
        const s={id:crypto.randomUUID(),generation:g,schema,scope,key:Array.from(random(32))};
        sessionStorage.setItem(SESSION,JSON.stringify(s)); return s;
    }
    function revoke(all=true){
        let s;
        try { s=parse(sessionStorage.getItem(SESSION));
            if(all && (!s || s.generation===generation())) localStorage.removeItem(GENERATION);
            sessionStorage.removeItem(SESSION);
        }catch{}
        if(s?.id)void purge(e=>e.session===s.id).catch(()=>{});
    }
    function invalidate(groups=null){
        if(!enabled||Array.isArray(groups)&&groups.length===0)return;
        try{
            if(groups===null)localStorage.setItem(REVISION,crypto.randomUUID());
            else for(const group of groups)localStorage.setItem(groupKey(group),crypto.randomUUID());
        }catch{revoke();}
        void purge(e=>e.group!=='Identity'&&e.revision!==revision(e.group)).catch(()=>{});
    }
    function open(){
        return new Promise((resolve,reject)=>{
            const r=indexedDB.open(DB,2);let abandoned=false;
            r.onupgradeneeded=()=>{
                const db=r.result;
                if(db.objectStoreNames.contains('responses'))db.deleteObjectStore('responses');
                db.createObjectStore('responses'); db.createObjectStore('metadata');
            };
            r.onerror=()=>reject(r.error);r.onblocked=()=>{abandoned=true;reject(Error('Storage unavailable'));};
            r.onsuccess=()=>{const db=r.result;if(abandoned){db.close();return;}db.onversionchange=()=>db.close();resolve(db);};
        });
    }
    async function access(mode,action){
        const db=await open();
        try{return await new Promise((resolve,reject)=>{
            const tx=db.transaction(['responses','metadata'],mode);
            let result;
            tx.oncomplete=()=>resolve(result?.result);
            tx.onabort=tx.onerror=()=>reject(tx.error||Error('Cache transaction failed'));
            result=action(tx.objectStore('responses'),tx.objectStore('metadata'));
        });}finally{db.close();}
    }
    const erase=(data,meta,id)=>{data.delete(id);meta.delete(id);};
    async function purge(predicate){
        await access('readwrite',(data,meta)=>{
            const r=meta.getAll();r.onsuccess=()=>{for(const e of r.result)if(predicate(e))erase(data,meta,e.id);};return r;
        });
    }
    const stale=(e,now)=>e.schema!==schema||e.generation!==generation()||e.at>now||e.expires<=now||now-e.at>=TTL;
    const importKey=s=>crypto.subtle.importKey('raw',new Uint8Array(s.key),'AES-GCM',false,['encrypt','decrypt']);
    const entryKey=(s,url)=>s.id+'|'+url;
    const authPath=new URL(config.authPath,location.origin).pathname.toLowerCase();
    const aad=e=>encoder.encode(JSON.stringify([e.id,e.schema,e.group,e.at,e.expires,e.revision]));
    function canonical(url){
        const u=new URL(url,location.origin);u.hash='';
        // Preserve exact query names, order, duplicate keys and values; do not conflate request semantics.
        return u.pathname+u.search;
    }
    function policy(response){
        const raw=response.headers.get('X-Mkx-Offline-Policy')||'';
        const m=/^([A-Za-z][A-Za-z0-9_-]{0,63});([1-9][0-9]{0,5})$/.exec(raw);
        return m && (config.groups||[]).includes(m[1])?{group:m[1],ttl:Math.min(TTL,+m[2]*60000)}:null;
    }
    const validScope=s=>typeof s==='string'&&/^[A-F0-9]{64}$/.test(s);
    async function save(s,url,text,rule,rev=revision(rule?.group)){
        const identity=rule?.group==='Identity';
        if(!same(s)||!rule||!identity&&rev!==revision(rule.group)||typeof text!=='string')return false;
        const bytes=encoder.encode(text);if(bytes.length>MAX_ENTRY)return false;
        const iv=random(12),at=Date.now(),id=entryKey(s,url);
        const e={id,session:s.id,generation:s.generation,schema,group:rule.group,at,expires:at+rule.ttl,revision:identity?'identity':rev};
        const encrypted=await crypto.subtle.encrypt({name:'AES-GCM',iv,additionalData:aad(e)},await importKey(s),bytes);
        if(!same(s)||!identity&&rev!==revision(rule.group))return false;
        e.size=encrypted.byteLength+encoder.encode(id).length+512;
        await access('readwrite',(data,meta)=>{
            const r=meta.getAll();
            r.onsuccess=()=>{
                if(!same(s)||!identity&&rev!==revision(rule.group))return;
                const now=Date.now(),keep=[];
                for(const old of r.result){
                    if(old.id===id||stale(old,now)||old.group!=='Identity'&&old.revision!==revision(old.group))erase(data,meta,old.id);
                    else keep.push(old);
                }
                keep.sort((a,b)=>Number(a.group==='Identity')-Number(b.group==='Identity')||a.at-b.at);
                let size=keep.reduce((sum,x)=>sum+x.size,0);
                while(keep.length>=MAX_ENTRIES||size+e.size>MAX_TOTAL){const old=keep.shift();if(!old)return;size-=old.size;erase(data,meta,old.id);}
                data.put({...e,iv:Array.from(iv),data:encrypted},id);meta.put(e,id);
            };return r;
        });
        return same(s)&&(identity||rev===revision(rule.group));
    }
    async function load(s,url){
        if(!same(s))return null;
        try{
            const e=await access('readonly',data=>data.get(entryKey(s,url)));
            if(!e||!same(s)||stale(e,Date.now())||e.group!=='Identity'&&e.revision!==revision(e.group))return null;
            const text=decoder.decode(await crypto.subtle.decrypt({name:'AES-GCM',iv:new Uint8Array(e.iv),additionalData:aad(e)},await importKey(s),e.data));
            return same(s)&&!stale(e,Date.now())&&(e.group==='Identity'||e.revision===revision(e.group))?{text,at:e.at,expires:e.expires}:null;
        }catch{return null;}
    }
    async function remove(s,url){
        if(!same(s))return;
        try{await access('readwrite',(data,meta)=>{data.delete(entryKey(s,url));return meta.delete(entryKey(s,url));});}catch{}
    }
    function projectIdentity(value){
        if(!Array.isArray(value?.userClaims))throw Error('Invalid auth state');
        const p='http://schemas.xmlsoap.org/ws/2005/05/identity/claims/';
        const allowed=new Set([p+'nameidentifier',p+'name',p+'givenname','http://schemas.microsoft.com/ws/2008/06/identity/claims/role']);
        const claims=value.userClaims.filter(c=>typeof c?.type==='string'&&typeof c.value==='string'&&(allowed.has(c.type)||c.type.startsWith(config.claimPrefix)))
            .map(c=>({type:c.type,value:c.value}));
        return claims.some(c=>c.type===p+'nameidentifier'&&c.value)?{userClaims:claims}:null;
    }
    function canAcceptGeneration(expected,scope){
        const current=generation(), owner=parse(current);
        return current===expected || expected===null&&validScope(scope)&&owner?.scope===scope&&owner?.schema===schema;
    }
    async function acceptIdentity(value,scope,expectedGeneration){
        if(!canAcceptGeneration(expectedGeneration,scope))return null;
        const projected=projectIdentity(value);
        if(!projected||!validScope(scope)){revoke();return null;}
        if(!enabled)return null;
        let s=session();
        if(s&&s.scope!==scope){revoke();s=null;}
        s=s||begin(scope);
        await save(s,authPath,JSON.stringify(projected),{group:'Identity',ttl:TTL});
        return same(s)?s:null;
    }
    globalThis.MkxOfflineStore={SESSION,GENERATION,REVISION,TTL,enabled,session,same,revoke,generation,revision,captureRevisions,revisionAt,invalidate,save,load,remove,canonical,policy,validScope,canAcceptGeneration,acceptIdentity,authPath};
})();
