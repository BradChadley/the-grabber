// Run with a built executable and a small synthetic test video.
// No browser registration, existing profiles or installed app data are used.
const fs=require('node:fs')
const path=require('node:path')
const os=require('node:os')
const assert=require('node:assert/strict')
const {spawnSync}=require('node:child_process')
const {createHash}=require('node:crypto')
const exe=path.resolve(process.argv[2])
const root=fs.mkdtempSync(path.join(os.tmpdir(),'grabber-receipts-'))
const file=path.join(root,'sample.mp4')
fs.copyFileSync(process.argv[3],file)
const key=require('./extension/manifest.json').key
const id=createHash('sha256').update(Buffer.from(key,'base64')).digest('hex').slice(0,32).replace(/./g,x=>String.fromCharCode(97+parseInt(x,16)))
const env={...process.env,GRAB_RUST_DATA:root}
function deliver(payload){
 const data=Buffer.from(JSON.stringify(payload))
 const size=Buffer.alloc(4)
 size.writeUInt32LE(data.length)
 const proc=spawnSync(exe,['chrome-extension://'+id+'/'],{env,input:Buffer.concat([size,data]),windowsHide:true,timeout:8000})
 assert.equal(proc.status,0)
 assert.equal(proc.stdout.readUInt32LE(),proc.stdout.length-4)
 return JSON.parse(proc.stdout.subarray(4)).ok
}
assert.equal(deliver({check:true}),true)
assert.equal(deliver({check:true,url:'invalid'}),false)
assert.equal(deliver({check:false}),false)
assert.equal(fs.existsSync(path.join(root,'receipts')),false)
const receipt={path:file,bytes:fs.statSync(file).size}
assert.equal(deliver({...receipt,url:'not-allowed'}),false)
assert.equal(deliver(receipt),true)
const ui=spawnSync(exe,['--preview-test'],{env,windowsHide:true,timeout:16000})
assert.equal(ui.status,0)
const lib=JSON.parse(fs.readFileSync(path.join(root,'library.json'),'utf8'))
assert.equal(lib.jobs.length,1)
assert.equal(lib.jobs[0].file,file)
assert.equal(lib.jobs[0].phase,'Done')
assert.equal(lib.jobs[0].url,'')
console.log('PASS: framed message accepted, URL-bearing message rejected, media saved in history')
