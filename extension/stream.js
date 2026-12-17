// Runs in the isolated world of the tab selected by the user.
// Only finite, unencrypted, browser-authorized HLS. No session data leaves the browser.
async function assembleStream(source) {
  const safe = (path,base) => {
    const u=new URL(path,base);
    if((u.protocol!=="https:" && !(u.hostname==="127.0.0.1" && u.origin===location.origin)) ||
       u.username || u.password || !/^https?:$/.test(u.protocol)) throw Error("Unsupported origin");
    return u.href;
  };
  const get=async (url,limit,range)=>{
    const local=new URL(url).origin===location.origin;
    const headers=range?{Range:'bytes='+range.start+'-'+range.end}:{};
    const response=await fetch(url,{headers,credentials:local?"same-origin":"include",mode:local?"same-origin":"cors",redirect:"error",signal:AbortSignal.timeout(60000)});
    if(range){
      if(response.status!==206 || !response.headers.get("Content-Range")?.startsWith("bytes "+range.start+"-"+range.end+"/"))throw Error("Unexpected byte range");
    }else if(response.status!==200)throw Error("Missing media");
    if(!response.body) throw Error("Missing media");
    const reader=response.body.getReader();
    const parts=[];
    let length=0;
    for(;;){
      const {value,done}=await reader.read();
      if(done) break;
      length+=value.length;
      if(length>limit){await reader.cancel();throw Error("Too large");}
      parts.push(value);
    }
    if(!length || (range && length!==range.end-range.start+1)) throw Error("Empty media");
    return new Blob(parts);
  };
  let url=safe(source,location.href);
  for(let depth=0;depth<4;depth++){
    const text=await (await get(url,1024*1024)).text();
    const lines=text.split(/\r?\n/).map(x=>x.trim()).filter(Boolean);
    if(lines[0]!=="#EXTM3U" || /^#EXT-X-(?:KEY|SESSION-KEY|DISCONTINUITY|GAP|PART|I-FRAMES-ONLY)/m.test(lines.join("\n"))) throw Error("Unsupported playlist");
    const variants=[];
    // URI-less audio renditions live in the video stream itself.
    const inBand=new Set();
    for(const line of lines.filter(x=>x.startsWith("#EXT-X-MEDIA:"))){
      const attrs=line.slice(13);
      const group=attrs.match(/(?:^|,)GROUP-ID="([^"]+)"/)?.[1];
      if(group && /(?:^|,)TYPE=AUDIO(?:,|$)/.test(attrs) && !/(?:^|,)URI=/.test(attrs))inBand.add(group);
    }
    let master=false;
    for(let i=0;i<lines.length;i++){
      if(lines[i].startsWith("#EXT-X-STREAM-INF:")){
        master=true;
        const attrs=lines[i].slice(18);
        if(/(?:^|,)AUDIO=/.test(attrs) && !inBand.has(attrs.match(/(?:^|,)AUDIO="([^"]+)"/)?.[1]))continue;
        if(!lines[i+1] || lines[i+1].startsWith("#")) throw Error("Separate media");
        variants.push({url:safe(lines[i+1],url),rate:Number(lines[i].match(/BANDWIDTH=(\d+)/)?.[1]||0)});
      }
    }
    if(master && !variants.length)throw Error("Separate audio requires desktop");
    if(variants.length){url=variants.sort((a,b)=>b.rate-a.rate)[0].url;continue;}
    const segments=lines.filter(x=>!x.startsWith("#"));
    const maps=lines.filter(x=>x.startsWith("#EXT-X-MAP:"));
    if(!segments.length || !lines.includes("#EXT-X-ENDLIST") ||
       segments.length!==lines.filter(x=>x.startsWith("#EXTINF:")).length || maps.length>1) throw Error("Incomplete playlist");
    const mp4=maps.length===1;
    const requests=[];
    function add(path,range){
      const link=safe(path,url);
      const last=requests.at(-1);
      let bytes;
      if(range!==undefined){
        const m=/^(\d+)(?:@(\d+))?$/.exec(range);
        if(!m)throw Error("Invalid byte range");
        const start=m[2]!==undefined ? Number(m[2]) : last?.link===link && last.range ? last.range.end+1 : NaN;
        const end=start+Number(m[1])-1;
        if(!Number.isSafeInteger(start)||!Number.isSafeInteger(end)||end<start)throw Error("Invalid byte range");
        bytes={start,end};
      }
      requests.push({link,range:bytes});
    }
    let range;
    for(const line of lines){
      if(line.startsWith("#EXT-X-MAP:")){
        const init=line.match(/^#EXT-X-MAP:URI="([^"]+)"(?:,BYTERANGE="([^"]+)")?$/);
        if(!init || requests.length)throw Error("Unsupported initialization");
        add(init[1],init[2]);
      }else if(line.startsWith("#EXT-X-BYTERANGE:"))range=line.split(":")[1];
      else if(!line.startsWith("#")){add(line,range);range=undefined;}
    }
    // Backpressure lets the browser spool the output while JS holds one segment.
    let index=0;
    const stream=new ReadableStream({
      async pull(controller){
        if(index===requests.length){controller.close();return;}
        const {link,range}=requests[index];
        const part=await get(link,Number.MAX_SAFE_INTEGER,range);
        const head=new Uint8Array(await part.slice(0,376).arrayBuffer());
        if(mp4 ? !(index ? ["styp","moof","sidx","emsg"] : ["ftyp"]).includes(String.fromCharCode(...head.slice(4,8)))
               : (part.size%188!==0 || head[0]!==71 || head[188]!==71))throw Error("Invalid media");
        controller.enqueue(new Uint8Array(await part.arrayBuffer()));
        index++;
      }
    });
    const file=await new Response(stream,{headers:{"Content-Type":mp4?"video/mp4":"video/mp2t"}}).blob();
    const blob=URL.createObjectURL(file);
    setTimeout(()=>URL.revokeObjectURL(blob),120000);
    return {blob,ext:mp4?"mp4":"ts"};
  }
  throw Error("Nested playlist");
}
