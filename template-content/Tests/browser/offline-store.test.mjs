import assert from 'node:assert/strict';
import { webcrypto } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import vm from 'node:vm';

const root=new URL('../../src/Server/Mkx.Templates.Server/wwwroot/js/',import.meta.url);
const scripts=['offline-config.js','offline-store.js','offline-client.js'].map(name=>readFileSync(new URL(name,root),'utf8'));
const origin='https://example.test', authUrl='/api/Account/auth-state';
const idType='http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier';
const scope=id=>id==='one'?'A'.repeat(64):'B'.repeat(64);
const auth=id=>({userClaims:[{type:idType,value:id},{type:'Test-SampleItems-View',value:''},{type:'AspNet.Identity.SecurityStamp',value:'secret'}]});
const identity=id=>Response.json(auth(id),{headers:{'X-Mkx-Offline-Scope':scope(id)}});
const data=(id='one',value='123.456789123',rule='SampleItems;1440')=>Response.json({data:[{name:'Product',quantity:value}],total:1},{headers:{'X-Mkx-Offline-Scope':scope(id),'X-Mkx-Offline-Policy':rule}});
const storage=(map=new Map())=>({getItem:k=>map.get(k)??null,setItem:(k,v)=>map.set(k,String(v)),removeItem:k=>map.delete(k)});
function harness(){
    const records=new Map(),metadata=new Map(),local=storage(),requests=[];
    let now=Date.now(), reply=async req=>req.url.endsWith('auth-state')?identity('one'):req.url.endsWith('/health/ready')?new Response('Healthy'):data();
    // Transaction mock serializes transactions like IndexedDB and retains metadata separately.
    let tail=Promise.resolve();
    const indexedDB={open(){
        const r={};
        queueMicrotask(()=>{
            r.result={close(){},transaction(){
                const tx={};let pending=0,finish;
                const before=tail;tail=new Promise(r=>finish=r);
                const op=fn=>{const req={};pending++;before.then(()=>queueMicrotask(()=>{req.result=fn();req.onsuccess?.();if(--pending===0){tx.oncomplete();finish();}}));return req;};
                tx.objectStore=name=>{const map=name==='metadata'?metadata:records;return {
                    get:id=>op(()=>map.get(id)),put:(value,id)=>op(()=>map.set(id,value)),
                    delete:id=>op(()=>map.delete(id)),getAll:()=>op(()=>[...map.values()])
                };};return tx;
            }};r.onsuccess();
        });return r;
    }};
    function page(sessionStorage=storage(),settings={}){
        const root={dataset:{mkxOfflineSchema:'test-build',mkxOfflineClaimPrefix:'Test-',mkxOfflineSamplePrefetch:'/api/sample-items?Skip=0&Take=25',...settings}};
        const callbacks={};
        class BrowserRequest extends Request{constructor(input,init){super(typeof input==='string'?new URL(input,origin):input,init);}}
        const ctx={crypto:webcrypto,TextEncoder,TextDecoder,indexedDB,localStorage:local,sessionStorage,
            location:{origin,pathname:'/'},URL,URLSearchParams,Request:BrowserRequest,Response,AbortSignal,
            Date:class extends Date{static now(){return now;}},document:{documentElement:root,addEventListener(){}},
            window:{addEventListener:(name,fn)=>callbacks[name]=fn},navigator:{onLine:true},
            setTimeout:()=>1,setInterval:()=>1,
            fetch:async(input,init)=>{const req=new BrowserRequest(input,init);requests.push(req);return reply(req);}};
        vm.runInNewContext(scripts[0],ctx);
        // A synthetic independent domain exercises the generic group-revision engine.
        // The real adapter is tested unchanged in the other scenarios.
        if(settings.testIndependentGroup)ctx.MkxOfflineConfig=Object.freeze({
            ...ctx.MkxOfflineConfig,groups:[...ctx.MkxOfflineConfig.groups,'Secondary'],
            mutationGroups(method,path){return method==='POST'&&path==='/api/secondary/ack'?['Secondary']:
                path==='/api/push/subscriptions'?[]:null;}
        });
        for(const script of scripts.slice(1))vm.runInNewContext(script,ctx);
        return {ctx,store:ctx.MkxOfflineStore,fetch:ctx.fetch,sessionStorage,root,callbacks};
    }
    return {page,records,metadata,requests,setReply:fn=>reply=fn,advance:n=>now+=n};
}
const products='/api/sample-items?Skip=0&Take=25';
const unavailable=async()=>new Response('',{status:503});
test('exact successful opt-in GET survives offline reload; identity contains no security stamp',async()=>{
    const h=harness(),p=h.page();
    await p.fetch(authUrl);await p.fetch(products);
    assert.ok(h.records.size>=2);
    for(const e of h.records.values())assert.equal(Buffer.from(e.data).includes(Buffer.from('Product')),false);
    h.setReply(async()=>{throw new TypeError('offline');});
    const reload=h.page(p.sessionStorage);
    const principal=await (await reload.fetch(authUrl)).json();
    assert.equal(principal.userClaims.some(c=>c.value==='secret'),false);
    assert.ok(principal.userClaims.some(c=>c.type==='Test-SampleItems-View'));
    const cached=await reload.fetch(products);
    assert.equal(cached.headers.get('X-Mkx-Offline'),'1');
    assert.equal((await cached.json()).data[0].quantity,'123.456789123');
    assert.equal(reload.root.dataset.mkxConnection,'offline');
});
test('unmarked endpoints, unknown filters and writes are not simulated; 403 removes cached read',async()=>{
    const h=harness(),p=h.page();await p.fetch(authUrl);await p.fetch(products);
    h.setReply(async()=>Response.json({sensitive:true}));
    await p.fetch('/api/users');
    h.setReply(unavailable);
    assert.equal((await p.fetch('/api/users')).status,503);
    assert.equal((await p.fetch(products)).status,200);
    assert.equal((await p.fetch(products+'&Search=missing')).status,503);
    h.setReply(async()=>new Response('',{status:403}));assert.equal((await p.fetch(products)).status,403);
    h.setReply(unavailable);assert.equal((await p.fetch(products)).status,503);
    assert.equal((await p.fetch(products,{method:'POST',body:'{}'})).status,503);
});
test('mutation invalidates across tabs and late GET cannot resurrect old state',async()=>{
    const h=harness(),p=h.page();await p.fetch(authUrl);await p.fetch(products);
    const b=h.page();await b.fetch(authUrl);await b.fetch(products);
    let release;let started;
    const startedRead=new Promise(r=>started=r);
    h.setReply(async req=>req.method==='PUT'?Response.json({ok:true}):new Promise(r=>{release=r;started();}));
    const pending=p.fetch(products);await startedRead;
    assert.equal((await b.fetch('/api/sample-items/1',{method:'PUT',body:'{}'})).status,200);
    release(data());await pending;
    h.setReply(unavailable);
    assert.equal((await p.fetch(products)).status,503);
    assert.equal((await b.fetch(products)).status,503);
    // Identity remains available, even though business data was invalidated.
    assert.equal((await p.fetch(authUrl)).headers.get('X-Mkx-Offline'),'1');
});
test('response principal mismatch and changed identity cannot leak old cache',async()=>{
    const h=harness(),p=h.page();await p.fetch(authUrl);await p.fetch(products);
    const first=p.store.session();h.setReply(async()=>data('two'));await p.fetch(products);
    assert.equal(p.store.session(),null);
    h.setReply(async()=>identity('two'));await p.fetch(authUrl);
    assert.notEqual(first.id,p.store.session().id);
    h.setReply(unavailable);assert.equal((await p.fetch(products)).status,503);
    h.setReply(async()=>Response.json({userClaims:[]}));await p.fetch(authUrl);assert.equal(p.store.session(),null);
});
test('expiration, tampering, exact query keys and schema changes fail closed',async()=>{
    const h=harness(),p=h.page();await p.fetch(authUrl);await p.fetch(products);
    const s=p.store.session(),key=p.store.canonical(products);
    assert.notEqual(key,p.store.canonical('/api/sample-items?Take=25&Skip=0'));
    new Uint8Array(h.records.get(s.id+'|'+key).data)[0]^=255;
    assert.equal(await p.store.load(s,key),null);
    const changed=h.page(p.sessionStorage,{mkxOfflineSchema:'next-build'});
    assert.equal(changed.store.session(),null);
    h.advance(86400000);assert.equal(await p.store.load(s,p.store.authPath),null);
});
test('endpoint TTL and global budget are enforced without evicting identity first',async()=>{
    const h=harness(),p=h.page(undefined,{mkxOfflineMaxMb:'4'});await p.fetch(authUrl);
    const s=p.store.session();const rule={group:'SampleItems',ttl:60000};
    for(let i=0;i<5;i++){h.advance(1);await p.store.save(s,'/api/p/'+i,'x'.repeat(1048576),rule);}
    const bytes=[...h.metadata.values()].reduce((sum,e)=>sum+e.size,0);
    assert.ok(bytes<=4*1048576);assert.ok(await p.store.load(s,p.store.authPath));
    assert.equal(await p.store.load(s,'/api/p/0'),null);
    assert.ok(await p.store.load(s,'/api/p/4'));
    h.advance(60000);assert.equal(await p.store.load(s,'/api/p/4'),null);
});
test('offline identity expiry is explicit and ShellOnly never stores authenticated data',async()=>{
    const h=harness(),p=h.page();await p.fetch(authUrl);h.advance(86400000);h.setReply(unavailable);
    const expired=await p.fetch(authUrl);assert.equal(expired.status,503);assert.equal(expired.headers.get('X-Mkx-Offline-Identity'),'unavailable');
    const other=h.page(undefined,{mkxOfflineMode:'ShellOnly'});h.setReply(async()=>identity('one'));
    await other.fetch(authUrl);assert.equal(other.store.session(),null);
});


test('independent writes invalidate only their group; push registration leaves business cache intact',async()=>{
    const h=harness(),p=h.page(undefined,{testIndependentGroup:true});await p.fetch(authUrl);await p.fetch(products);
    h.setReply(async()=>data('one','1','Secondary;1440'));
    const notifications='/api/secondary/count';await p.fetch(notifications);
    h.setReply(async()=>new Response(null,{status:204}));
    await p.fetch('/api/push/subscriptions',{method:'POST',body:'{}'});
    const session=p.store.session();
    assert.ok(await p.store.load(session,p.store.canonical(notifications)));
    await p.fetch('/api/secondary/ack',{method:'POST'});
    assert.equal(await p.store.load(session,p.store.canonical(notifications)),null);
    assert.ok(await p.store.load(session,p.store.canonical(products)));
});

test('first concurrent tabs accept the same verified scope without mixing another principal',async()=>{
    const h=harness(),a=h.page(),b=h.page();
    let pending=[];h.setReply(req=>req.url.endsWith('auth-state')?new Promise(r=>pending.push(r)):Promise.resolve(new Response('Healthy')));
    const first=a.fetch(authUrl), second=b.fetch(authUrl);
    while(pending.length<2)await new Promise(r=>setImmediate(r));
    pending[0](identity('one'));assert.equal((await first).status,200);
    pending[1](identity('one'));assert.equal((await second).status,200);
    assert.equal(a.store.session().generation,b.store.session().generation);
    assert.notEqual(a.store.session().id,b.store.session().id);
});

test('minimal product declares no sample group or prefetch and rejects unregistered policy',async()=>{
    const h=harness(),p=h.page(undefined,{mkxOfflineSamplePrefetch:''});
    assert.equal(p.ctx.MkxOfflineConfig.prefetch.length,0);
    assert.equal(p.ctx.MkxOfflineConfig.groups.length,0);
    await p.fetch(authUrl);await p.fetch(products);
    h.setReply(unavailable);
    assert.equal((await p.fetch(products)).status,503);
});

test('a hydrated UI can read a prepared list without explicitly fetching auth-state first',async()=>{
    const h=harness(),p=h.page();
    await p.fetch(authUrl);await p.fetch(products);
    h.setReply(async()=>{throw new TypeError('offline');});
    const reload=h.page(p.sessionStorage);
    const responses=await Promise.all([reload.fetch(products),reload.fetch(products)]);
    for(const r of responses){
        assert.equal(r.headers.get('X-Mkx-Offline'),'1');
        assert.equal((await r.json()).data[0].name,'Product');
    }
    const authRequests=h.requests.filter(r=>r.url.endsWith('auth-state'));
    assert.equal(authRequests.length,2);
});
test('lazy identity handshake never serves old data after an online unauthorized response',async()=>{
    const h=harness(),p=h.page();
    await p.fetch(authUrl);await p.fetch(products);
    const reload=h.page(p.sessionStorage);
    h.setReply(async req=>new Response('',{status:req.url.endsWith('auth-state')?401:503}));
    assert.equal((await reload.fetch(products)).status,503);
    assert.equal(reload.store.session(),null);
});
