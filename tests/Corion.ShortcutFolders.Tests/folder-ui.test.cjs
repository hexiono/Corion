'use strict';
// Use a disposable jsdom install through CORION_TEST_DOM_MODULE. This test
// never navigates sites and adds no production/browser dependency.
const {JSDOM} = require(process.env.CORION_TEST_DOM_MODULE || 'jsdom');
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const source = fs.readFileSync(path.resolve(__dirname,'../../src/Corion.Shell/Pages/home-folders.js'),'utf8');
function fixture() {
  const dom = new JSDOM('<!doctype html><body><div id="quickbar"></div><button id="add">Add</button></body>',{runScripts:'outside-only',url:'https://corion.test/'});
  const window=dom.window, document=window.document; window.eval(source);
  let saved={schemaVersion:2,revision:4,selectedDeck:'default',decks:[{id:'default',name:'Quick links'}],folders:[{id:'research',name:'Research',deckId:'default',showInSidebar:false,appearance:{kind:'icon'}}],links:Array.from({length:5},(_,i)=>({id:'child-'+i,name:'Website '+i,url:'https://example.com/'+i,deckId:'default',folderId:'research',appearance:{kind:'icon'},iconData:'cached'}))};
  const posts=[],opened=[],released=[],announcements=[],appearance=[]; let readOnly=false;
  const api=window.corionHomeFolders;
  const accept=values=>{saved=values.document;api.accept(values);api.render(document.getElementById('quickbar'));};
  api.configure({getDocument:()=>saved,getDeck:()=>saved.selectedDeck,getReadOnly:()=>readOnly,post:(type,value,requestId)=>posts.push({type,value,requestId}),paint:(link,target)=>{const icon=document.createElement('span');icon.textContent=link.name;target.append(icon);},icon:link=>{const icon=document.createElement('span');icon.dataset.cachedIcon=link.id;return icon;},navigate:event=>{event.preventDefault();opened.push(event.currentTarget.href);},openWebsite:id=>opened.push(id||'new-website'),openAppearance:id=>appearance.push(id),getDraggedId:()=>'child-0',endDrag:()=>{},announce:message=>announcements.push(message),release:id=>released.push(id),receiveDocument:accept});
  api.render(document.getElementById('quickbar'));
  return {window,document,api,posts,opened,released,announcements,appearance,accept,getSaved:()=>saved,setReadOnly:value=>readOnly=value,close:()=>window.close()};
}
const clickText=(f,text)=>{const node=[...f.document.querySelectorAll('.home-folder-panel button')].find(item=>item.textContent===text);assert.ok(node,'missing control: '+text);node.click();return node;};
test('folder tile shows four cached previews; expanding and closing never opens a website',()=>{
 const f=fixture();try{
  assert.equal(f.document.querySelectorAll('[data-cached-icon]').length,4);assert.equal(f.document.querySelectorAll('.home-folder-child').length,0);
  f.document.querySelector('.home-folder-tile').click();assert.equal(f.document.querySelectorAll('.home-folder-child').length,5);assert.equal(f.opened.length,0);
  f.document.dispatchEvent(new f.window.KeyboardEvent('keydown',{key:'Escape',bubbles:true}));assert.equal(f.document.querySelector('.home-folder-panel'),null);assert.equal(f.opened.length,0);assert.equal(f.released.length,5);
  assert.equal(f.document.activeElement,f.document.querySelector('.home-folder-tile'));
  f.document.querySelector('.home-folder-tile').click();f.document.querySelector('.home-folder-child').click();assert.deepEqual(f.opened,['https://example.com/0']);assert.equal(f.document.querySelector('.home-folder-panel'),null);
 }finally{f.close();}
});
test('create folder sends one revisioned structural document and restores controls after a rejected guard',()=>{
 const f=fixture();try{
  f.api.openAdd(f.document.getElementById('add'));clickText(f,'Folder');const input=f.document.querySelector('.home-folder-panel input');input.value='Reading';clickText(f,'Create folder');
  assert.equal(f.posts.length,1);assert.equal(f.posts[0].type,'folders.save');assert.equal(f.posts[0].value.revision,4);assert.equal(f.posts[0].value.folders.at(-1).name,'Reading');assert.equal(f.getSaved().folders.length,1);assert.equal(input.disabled,true);
  const handled=f.api.receive({status:'error',requestId:f.posts[0].requestId,message:'Keep editing',document:f.getSaved()});assert.equal(handled,true);assert.equal(input.disabled,false);assert.equal(input.value,'Reading');
  clickText(f,'Create folder');f.accept({status:'snapshot',requestId:f.posts[1].requestId,document:{...f.posts[1].value,revision:5}});assert.equal(f.document.querySelector('.home-folder-panel'),null);assert.equal(f.document.querySelectorAll('[data-folder-id]').length,2);
 }finally{f.close();}
});
test('membership changes retain saved children; deleting folder returns all children to deck',()=>{
 const f=fixture();try{
  f.api.openManage('research',f.document.querySelector('.home-folder-tile'));clickText(f,'Move to deck');const moving=f.posts[0];assert.equal(moving.value.links[0].folderId,null);assert.equal(moving.value.links.length,5);
  f.accept({status:'snapshot',requestId:moving.requestId,document:{...moving.value,revision:5}});assert.equal(f.document.querySelectorAll('.home-folder-member').length,4);
  f.api.dismiss();f.window.confirm=()=>true;f.document.querySelector('.shortcut-options').click();clickText(f,'Delete folder');const deleting=f.posts[1];
  assert.equal(deleting.value.folders.length,0);assert.ok(deleting.value.links.every(link=>link.folderId===null));assert.deepEqual(deleting.value.links.map(link=>link.url),f.getSaved().links.map(link=>link.url));
  f.accept({status:'snapshot',requestId:deleting.requestId,document:{...deleting.value,revision:6}});assert.equal(f.document.querySelectorAll('[data-folder-id]').length,0);
 }finally{f.close();}
});
test('private/read-only rendering allows child navigation and disables structural controls',()=>{
 const f=fixture();try{
  f.setReadOnly(true);f.api.openAdd(f.document.getElementById('add'));assert.equal(f.document.querySelector('.home-folder-panel'),null);
  f.document.querySelector('.home-folder-tile').click();assert.equal(f.document.querySelectorAll('.home-folder-panel .home-folder-action').length,0);f.document.querySelector('.home-folder-child').click();assert.equal(f.opened.length,1);
  f.document.querySelector('.shortcut-options').click();assert.ok([...f.document.querySelectorAll('[role="menuitem"]')].every(button=>button.disabled));assert.equal(f.posts.length,0);
 }finally{f.close();}
});
test('outside pointer dismisses an open grid without changing saved state',()=>{
 const f=fixture();try{
  f.document.querySelector('.home-folder-tile').click();f.document.body.dispatchEvent(new f.window.Event('pointerdown',{bubbles:true}));assert.equal(f.document.querySelector('.home-folder-panel'),null);assert.equal(f.posts.length,0);assert.equal(f.opened.length,0);
 }finally{f.close();}
});

test('folder options expose the existing bounded artwork picker',()=>{
 const f=fixture();try{f.document.querySelector('.shortcut-options').click();clickText(f,'Change folder icon');assert.deepEqual(f.appearance,['research']);}finally{f.close();}
});
test('drop moves only the internally dragged saved shortcut into the folder',()=>{
 const f=fixture();try{
  f.getSaved().links[0].folderId=null;
  const drop=new f.window.Event('drop',{bubbles:true,cancelable:true});Object.defineProperty(drop,'dataTransfer',{value:{getData:()=> 'child-0'}});
  f.document.querySelector('.home-folder-tile').dispatchEvent(drop);
  assert.equal(f.posts.length,1);assert.equal(f.posts[0].value.links[0].folderId,'research');assert.equal(f.posts[0].value.links[0].url,'https://example.com/0');assert.equal(f.opened.length,0);
 }finally{f.close();}
});
