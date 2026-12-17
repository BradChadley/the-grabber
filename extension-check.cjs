// The tests call the actual extension handlers with fake browser APIs.
const assert = require('node:assert/strict')
const vm = require('node:vm')
const fs = require('node:fs')
const path = require('node:path')
const read = name => fs.readFileSync(path.join(__dirname,'extension',name),'utf8')
const permissions = JSON.parse(read('manifest.json')).permissions
assert.deepEqual(permissions,['activeTab','scripting','contextMenus','downloads','nativeMessaging'])
let click,installed,menu,badge,finished,receipt
const delivered = []
const chrome = {
  runtime:{id:'test',sendNativeMessage:async (host,item)=>{assert.equal(host,'app.thegrabber.rust');receipt=item;return {ok:true}},onInstalled:{addListener:f=>installed=f}},
  contextMenus:{removeAll:f=>f(),create:o=>menu=o,onClicked:{addListener:f=>click=f}},
  action:{setBadgeText:async o=>badge=o.text},
  downloads:{onChanged:{addListener:f=>finished=f},search:async ({id})=>[{state:'complete',filename:'sample.mp4',byExtensionId:id===1?'test':'other',fileSize:400}],download:async o=>delivered.push(o.url)}
}
vm.runInNewContext(read('worker.js'),{chrome,URL})
installed()
assert.equal(menu.id,'save')
async function streamChecks(){
 const origin="https://media.example.test"
 const fixture=new Map()
 const source=origin+"/video.m3u8"
 const init=Buffer.from([0,0,0,8,102,116,121,112])
 const segment=Buffer.from([0,0,0,8,109,111,111,102])
 fixture.set(source,'#EXTM3U\n#EXT-X-MAP:URI="init.mp4"\n#EXTINF:1,\np.m4s\n#EXT-X-ENDLIST')
 fixture.set(origin+'/init.mp4',init)
 fixture.set(origin+'/p.m4s',segment)
 let output
 class FixtureURL extends URL{
  static createObjectURL(blob){output=blob;return 'blob:'+origin+'/fixture'}
 }
 const sandbox={Response,ReadableStream,URL:FixtureURL,location:{origin,href:origin+'/page'},Blob,AbortSignal,setTimeout:()=>{},fetch:async(url,options)=>{
  assert.equal(options.redirect,'error')
  assert.equal(options.credentials,url.startsWith(origin+'/')?'same-origin':'include')
  assert.equal(options.mode,url.startsWith(origin+'/')?'same-origin':'cors')
  return new Response(fixture.get(url),{status:fixture.has(url)?200:404})
 }}
 vm.runInNewContext(read('stream.js'),sandbox)
 const stream=await sandbox.assembleStream(source)
 assert.equal(stream.ext,'mp4')
 assert.deepEqual(Buffer.from(await output.arrayBuffer()),Buffer.concat([init,segment]))
 fixture.set(origin+'/p.m4s','missing media')
 await assert.rejects(sandbox.assembleStream(source))
 await assert.rejects(sandbox.assembleStream('https://other.example.test/video.m3u8'))
 console.log('PASS: fragmented MP4 byte order, invalid fragment and foreign origin')
}
async function run(){
  await streamChecks()
  await click({menuItemId:'save',srcUrl:'https://example.com/video.mp4'})
  await click({menuItemId:'save',srcUrl:'https://example.org/stream.m3u8?item=1'})
  assert.equal(badge,'APP')
  await click({menuItemId:'save',srcUrl:'bad url'})
  await click({menuItemId:'save',srcUrl:'file:///hidden.txt'})
  await click({menuItemId:'save',srcUrl:'blob:https://example.org/opaque'})
  assert.deepEqual(delivered,['https://example.com/video.mp4'])
  assert.equal(badge,'!')
  await finished({id:2,state:{current:'complete'}})
  assert.equal(receipt,undefined)
  await finished({id:1,state:{current:'complete'}})
  assert.equal(JSON.stringify(receipt),JSON.stringify({path:'sample.mp4',bytes:400}))
  const tabUrl = 'https://example.com/watch?v=1&a=2'
  const nodes = {'#site':{},'#send':{},'#check':{},'#stream':{},'#progress':{},'#status':{}}
  chrome.tabs = {query:async()=>[{url:tabUrl}]}
  await vm.runInNewContext(read('popup.js'),{chrome,URL,document:{querySelector:id=>nodes[id]}})
  assert.equal(nodes['#send'].href,'grabber-rust:'+encodeURIComponent(tabUrl))
  await nodes['#check'].onclick()
  assert.equal(JSON.stringify(receipt),'{"check":true}')
  assert.match(nodes['#status'].textContent,/Connected/)
  chrome.runtime.sendNativeMessage=async()=>{throw Error()}
  await nodes['#check'].onclick()
  assert.match(nodes['#status'].textContent,/reload/)
  assert.equal(nodes['#check'].disabled,false)
  console.log('PASS: browser download, unsupported media rejection and link encoding')
}
run().catch(e=>{console.error(e);process.exitCode=1})
