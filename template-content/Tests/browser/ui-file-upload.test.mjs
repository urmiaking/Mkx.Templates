import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
const src = await readFile(new URL('../../src/Server/Mkx.Templates.Server/wwwroot/js/ui-file-upload.js', import.meta.url), 'utf8');
const { accepts, canPreview, bind } = await import('data:text/javascript;base64,' + Buffer.from(src).toString('base64'));

test('accept rules match extensions, MIME types and wildcards', () => {
    assert.equal(accepts({name:'PHOTO.JPG',type:'image/jpeg'}, '.pdf, .jpg'), true);
    assert.equal(accepts({name:'PHOTO.JPG',type:'image/jpeg'}, 'image/*'), true);
    assert.equal(accepts({name:'REPORT.PDF',type:'application/pdf'}, 'application/pdf'), true);
    assert.equal(accepts({name:'script.js',type:'text/javascript'}, 'image/*,.pdf'), false);
    assert.equal(accepts({name:'report.pdf',type:''}, '.pdf'), true);
});
test('preview is restricted to bounded raster images, not active document formats', () => {
    assert.equal(canPreview({type:'image/png',size:1024}), true);
    assert.equal(canPreview({type:'image/png',size:10*1024*1024+1}), false);
    assert.equal(canPreview({type:'image/svg+xml',size:100}), false);
    assert.equal(canPreview({type:'text/html',size:100}), false);
    assert.equal(canPreview({type:'application/pdf',size:100}), false);
});
function node(tag = 'div') {
    const listeners = new Map(), classes = new Set();
    return {
        tag, listeners, children: [], style: {setProperty(){}}, classList: {
            add(x){classes.add(x);},remove(x){classes.delete(x);},contains(x){return classes.has(x);}
        },
        textContent:'', append(...children){this.children.push(...children);}, replaceChildren(){this.children=[];},
        addEventListener(n,f){listeners.set(n,f);},removeEventListener(n,f){if(listeners.get(n)===f)listeners.delete(n);},
        querySelector(s){return this.children.find(x=>x.tag===s) || null;},
        dispatchEvent(e){listeners.get(e.type)?.(e);},focus(){},remove(){}
    };
}
test('drop, clear, rejected drop and disposal retain a coherent native file selection', () => {
    const original = { document:globalThis.document, create:URL.createObjectURL, revoke:URL.revokeObjectURL };
    const input = Object.assign(node('input'),{files:[],disabled:false,multiple:false,accept:'.png'});
    Object.defineProperty(input,'value',{set(v){if(v==='')this.files=[];}});
    const zone=node(), list=node(), status=node(), root={querySelector(s){return ({
        'input[type=file]':input,'[data-file-zone]':zone,'[data-file-previews]':list,'[data-file-status]':status})[s];}};
    const urls=[], revoked=[];
    globalThis.document={createElement:tag=>node(tag)};
    URL.createObjectURL=()=>{const url='blob:test-'+urls.length;urls.push(url);return url;};
    URL.revokeObjectURL=url=>revoked.push(url);
    let binding;
    try {
        binding=bind(root,true);
        const pic={name:'a.png',size:1024,type:'image/png'};
        const event=files=>({dataTransfer:{types:['Files'],files},preventDefault(){}});
        zone.listeners.get('dragenter')(event([pic]));
        assert.equal(zone.classList.contains('is-dragging'),true);
        zone.listeners.get('drop')(event([pic]));
        assert.equal(zone.classList.contains('is-dragging'),false);
        assert.equal(input.files[0],pic);
        assert.equal(urls.length,1);
        assert.equal(list.children.length,2);
        zone.listeners.get('drop')(event([{name:'bad.exe',type:'application/octet-stream',size:1}]));
        assert.equal(input.files[0],pic);
        zone.listeners.get('drop')(event([pic,pic]));
        assert.equal(input.files.length,1);
        list.querySelector('button').listeners.get('click')();
        assert.equal(input.files.length,0);
        assert.deepEqual(revoked,urls);
        zone.listeners.get('drop')(event([pic]));
        binding.dispose();
        assert.deepEqual(revoked,urls);
        assert.equal(zone.listeners.size,0);
        assert.equal(input.listeners.size,0);
    } finally {
        globalThis.document=original.document;URL.createObjectURL=original.create;URL.revokeObjectURL=original.revoke;
    }
});
