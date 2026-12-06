'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const operations = require('../../src/Corion.Shell/Pages/home-folders.js');
const document = () => ({schemaVersion:2,revision:9,decks:[{id:'default',name:'Quick links'},{id:'work',name:'Work'}],folders:[{id:'research',name:'Research',deckId:'default',showInSidebar:true}],links:[{id:'one',name:'One',url:'https://example.com/',deckId:'default',folderId:'research',appearance:{kind:'image',assetId:'a'.repeat(64)}},{id:'two',name:'Two',url:'https://example.org/',deckId:'default',folderId:null},{id:'work-site',name:'Work site',url:'https://example.net/',deckId:'work',folderId:null}]});
test('deleting a folder preserves all websites, destinations, order and artwork',()=>{
 const original=document(), next=operations.remove(original,'research');
 assert.equal(next.folders.length,0); assert.equal(next.links[0].folderId,null);
 assert.deepEqual(next.links.map(({folderId,...link})=>link),original.links.map(({folderId,...link})=>link));
 assert.equal(original.links[0].folderId,'research');
});
test('move into folder and back changes only membership in the same deck',()=>{
 const original=document(), moved=operations.move(original,'two','research');
 assert.equal(moved.links[1].folderId,'research');assert.equal(operations.move(moved,'two',null).links[1].folderId,null);
 assert.throws(()=>operations.move(original,'work-site','research'));
 assert.throws(()=>operations.move(original,'two','missing'));
});
test('renaming and pinning use the shared folder identity and preserve children',()=>{
 const original=document(); const renamed=operations.rename(original,'research','Sources');
 assert.equal(renamed.folders[0].id,'research');assert.equal(renamed.folders[0].name,'Sources');assert.deepEqual(renamed.links,original.links);
 assert.equal(operations.pin(renamed,'research',false).folders[0].showInSidebar,false);assert.equal(original.folders[0].showInSidebar,true);
});
test('deleting one website is explicit and keeps its folder and other children',()=>{
 const original=document(), next=operations.deleteWebsite(original,'one');
 assert.deepEqual(next.folders,original.folders);assert.deepEqual(next.links.map(link=>link.id),['two','work-site']);assert.equal(original.links.length,3);
});
test('creating a folder and child retain the selected deck and apply total limits',()=>{
 const created=operations.create(document(),'Reading','work','new-folder');
 const added=operations.addWebsite(created,'new-folder','Docs','example.com/docs','new-link');
 assert.equal(added.links.at(-1).folderId,'new-folder');assert.equal(added.links.at(-1).deckId,'work');assert.equal(added.links.at(-1).url,'https://example.com/docs');
 assert.throws(()=>operations.create({...created,folders:Array.from({length:12},(_,i)=>({id:'f'+i}))},'Extra','work','extra'));
 assert.throws(()=>operations.addWebsite({...created,links:Array.from({length:28},(_,i)=>({id:'l'+i}))},'new-folder','Extra','example.com','extra'));
});
test('URLs reject executable schemes, credentials, control characters and backslashes',()=>{
 for(const url of ['javascript:alert(1)','file:///C:/private','https://user:password@example.com/','https://example.com/\\path','https://example.com/\npath'])assert.throws(()=>operations.normalizeUrl(url));
 assert.equal(operations.normalizeUrl('example.com:8080/docs'),'https://example.com:8080/docs');
});
