// Project integration test. Always use an empty disposable user-data directory.
const fs = require('node:fs')
const path = require('node:path')
const os = require('node:os')
const assert = require('node:assert/strict')
const { chromium } = require('playwright')
const root = fs.mkdtempSync(path.join(os.tmpdir(), 'grabber-extension-'))
const folder = path.join(root, 'downloads')
const profile = path.join(root, 'profile')
// The test invokes the context-menu handler directly, so grant the test copy
// loopback only in place of the real user's activeTab gesture.
const extension = path.join(root,'extension')
fs.cpSync(path.resolve(__dirname,'extension'),extension,{recursive:true})
const manifest=path.join(extension,'manifest.json')
fs.writeFileSync(manifest,JSON.stringify({...JSON.parse(fs.readFileSync(manifest)),host_permissions:['http://127.0.0.1/*']}))
const site = 'http://127.0.0.1:19487'
async function test(){
 fs.mkdirSync(path.join(profile,'Default'),{recursive:true})
 fs.mkdirSync(folder)
 fs.writeFileSync(path.join(profile,'Default','Preferences'),JSON.stringify({download:{default_directory:folder,prompt_for_download:false}}))
 const context = await chromium.launchPersistentContext(profile, {
  headless:true,channel:'chromium',downloadsPath:folder,acceptDownloads:true,
  args:[`--disable-extensions-except=${extension}`,`--load-extension=${extension}`,'--disable-sync','--disable-background-networking']
 })
 try {
  const worker=context.serviceWorkers()[0]||await context.waitForEvent('serviceworker',{timeout:12000})
  assert.ok(worker.url().startsWith('chrome-extension://'))
  const page=context.pages()[0]
  const popup=await context.newPage()
  await popup.goto(new URL('popup.html',worker.url()).href)
  assert.equal(await popup.locator('#check').innerText(),'Check connection')
  assert.equal(await popup.locator('#check').evaluate(b=>typeof b.onclick),'function')
  await popup.close()
  assert.equal((await context.request.get(site+'/members.mp4')).status(),403)
  await page.goto(site+'/test-login')
  const stream=async link=>worker.evaluate(async url=>{
   const [tab]=await chrome.tabs.query({url:'http://127.0.0.1/*'})
   return globalThis.saveMedia({menuItemId:'save',linkUrl:url},tab)
  },site+link)
  const waitForFile=async id=>{
   for(let n=0;n<600;n++){
    const file=await worker.evaluate(async id=>(await chrome.downloads.search({id}))[0],id)
    if(file?.state==='complete'||file?.state==='interrupted')return file
    await new Promise(resolve=>setTimeout(resolve,100))
   }
  }
  await page.evaluate(()=>{const v=document.createElement('video');v.preload="none";v.src="/private.m3u8";document.body.appendChild(v)})
  const popupResult=await worker.evaluate(async()=>globalThis.fromPopup((await chrome.tabs.query({url:'http://127.0.0.1/*'}))[0].id))
  assert.equal(popupResult.ok,true)
  const saveCurrent=()=>worker.evaluate(async()=>globalThis.fromPopup((await chrome.tabs.query({url:'http://127.0.0.1/*'}))[0].id))
  await page.evaluate(()=>{const v=document.querySelector("video");v.src="/members.mp4";v.load()})
  await page.waitForFunction(()=>document.querySelector("video").currentSrc.endsWith("/members.mp4"))
  assert.equal((await saveCurrent()).ok,true)
  console.log("PASS direct signed-in player from popup")
  const split='#EXTM3U\n#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="external",NAME="English",URI="audio.m3u8"\n#EXT-X-STREAM-INF:BANDWIDTH=2000000,AUDIO="external"\nvideo-only.m3u8\n'
  const muxed='#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="main",NAME="English"\n#EXT-X-STREAM-INF:BANDWIDTH=900000,AUDIO="main"\nprivate.m3u8\n'
  await page.route(site+'/choice.m3u8',route=>route.fulfill({body:split+muxed}))
  await page.route(site+'/split.m3u8',route=>route.fulfill({body:split}))
  assert.equal(await stream('/split.m3u8'),undefined)
  assert.equal((await waitForFile(await stream('/choice.m3u8')))?.state,'complete')
  console.log('PASS selected muxed protected rendition, rejected split-only audio')
  for(const bad of ['/broken.m3u8','/foreign.m3u8','/locked.m3u8','/live.m3u8']){
   assert.equal(await stream(bad),undefined)
   console.log('PASS rejected',bad)
  }
  for(const name of ['/private.m3u8','/stream.m3u8','/master.m3u8']){
   const download=await stream(name)
   assert.ok(Number.isInteger(download),'Stream did not start '+name)
   const item=await waitForFile(download)
   assert.equal(item?.state,'complete',item?.error)
   let total=0
   for(let i=0;i<3;i++)total+=(await (await context.request.get(site+'/part'+i+'.ts')).body()).length
   assert.equal(item.bytesReceived,total)
   console.log('PASS',name,total)
  }
  // Synthetic CDN, no external DNS or remote sign-in.
  const payload=await (await context.request.get(site+'/part0.ts')).body()
  await page.route('https://media.example.test/**',route=>{
    const url=new URL(route.request().url())
    const headers=url.pathname==='/denied.m3u8'?{'Access-Control-Allow-Origin':'https://other.example.test','Access-Control-Allow-Credentials':'true'}:{'Access-Control-Allow-Origin':site,'Access-Control-Allow-Credentials':'true'}
    if(url.pathname.endsWith('.m3u8'))return route.fulfill({status:200,headers,contentType:'application/vnd.apple.mpegurl',body:'#EXTM3U\n#EXTINF:1,\npart.ts\n#EXT-X-ENDLIST\n'})
    return route.fulfill({status:200,headers,contentType:'video/mp2t',body:payload})
  })
  const cdn=async name=>worker.evaluate(async url=>{
    const [tab]=await chrome.tabs.query({url:'http://127.0.0.1/*'})
    return globalThis.saveMedia({menuItemId:'save',linkUrl:url},tab)
  },'https://media.example.test/'+name)
  assert.equal(await cdn('denied.m3u8'),undefined)
  const permitted=await cdn('allowed.m3u8')
  assert.ok(Number.isInteger(permitted),'CORS fixture did not start')
  assert.equal((await waitForFile(permitted)).bytesReceived,payload.length)
  console.log('PASS permitted CDN, rejected wrong CORS origin')
  const len=(await (await context.request.get(site+'/part0.ts')).body()).length
  const ranges=await waitForFile(await stream('/range.m3u8'))
  assert.equal(ranges.state,'complete')
  assert.equal(ranges.bytesReceived,len*2)
  console.log('PASS explicit and implicit byte ranges',ranges.bytesReceived)
  if(process.env.GRAB_LARGE_TEST==='1'){
    const big=await waitForFile(await stream('/large.m3u8'))
    assert.equal(big.state,'complete')
    assert.equal(big.bytesReceived,(Math.floor(536870912/(len*100))+1)*len*100)
    console.log('PASS over 512 MiB',big.bytesReceived)
  }
  const id=await worker.evaluate(url=>globalThis.saveMedia({menuItemId:'save',srcUrl:url}),site+'/members.mp4')
  assert.ok(Number.isInteger(id),'Extension did not start a download')
  let item
  for(let i=0;i<100;i++) {
   item=await worker.evaluate(async id=>(await chrome.downloads.search({id}))[0],id)
   if(item?.state==='complete'||item?.state==='interrupted')break
   await new Promise(resolve=>setTimeout(resolve,100))
  }
  assert.equal(item?.state,'complete',item?.error)
  const expected=await context.request.get(site+'/sample.mp4')
  assert.equal(item.bytesReceived,(await expected.body()).length)
  console.log('PASS: loaded extension, rejected anonymous request, saved protected sample with the disposable session',item.bytesReceived,'bytes')
 } finally { await context.close() }
}
test().catch(err=>{console.error(err);process.exitCode=1})
