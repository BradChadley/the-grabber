"""Loopback test only. A synthetic value gates the private copy of sample.mp4."""
from http.server import ThreadingHTTPServer, SimpleHTTPRequestHandler

class Sample(SimpleHTTPRequestHandler):
    def do_GET(self):
        if self.path == '/test-login':
            self.send_response(200)
            self.send_header('Content-Type','text/html')
            self.send_header('Set-Cookie','fixture=local-only; Max-Age=900; HttpOnly; Path=/; SameSite=Lax')
            self.end_headers()
            self.wfile.write(b'<html><body>Synthetic test session</body></html>')
            return
        super().do_GET()

    def send_head(self):
        if self.path in ('/large.m3u8','/block.ts','/range.m3u8','/ranges.ts'):
            from pathlib import Path
            if 'fixture=local-only' not in self.headers.get('Cookie',''):
                self.send_error(403)
                return None
            part=Path('part0.ts').read_bytes()
            status=200
            mime='application/vnd.apple.mpegurl'
            if self.path=='/ranges.ts':
                r=self.headers.get('Range','')
                if r not in ('bytes=0-'+str(len(part)-1),'bytes='+str(len(part))+'-'+str(2*len(part)-1)):
                    self.send_error(416)
                    return None
                status=206
                body=part
                mime='video/mp2t'
            elif self.path=='/block.ts':
                body=part*100
                mime='video/mp2t'
            else:
                if self.path=='/large.m3u8':
                    lines='#EXTINF:100,\nblock.ts\n'*(536870912//(100*len(part))+1)
                else:
                    lines=f'#EXTINF:1,\n#EXT-X-BYTERANGE:{len(part)}@0\nranges.ts\n#EXTINF:1,\n#EXT-X-BYTERANGE:{len(part)}\nranges.ts\n'
                body=('#EXTM3U\n'+lines+'#EXT-X-ENDLIST\n').encode()
            self.send_response(status)
            self.send_header('Content-Type',mime)
            self.send_header('Content-Length',str(len(body)))
            if status==206:
                self.send_header('Content-Range','bytes '+r[6:]+'/'+str(2*len(part)))
            self.end_headers()
            if self.command=='GET':
                self.wfile.write(body)
            return None
        if self.path in ('/master.m3u8','/foreign.m3u8','/locked.m3u8','/live.m3u8'):
            from pathlib import Path
            text=Path('stream.m3u8').read_text()
            if self.path=='/master.m3u8':
                text='#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=300000\nprivate.m3u8\n'
            elif self.path=='/foreign.m3u8':
                text=text.replace('part1.ts','http://127.0.0.1:19488/part1.ts')
            elif self.path=='/locked.m3u8':
                text=text.replace('#EXTM3U','#EXTM3U\n#EXT-X-KEY:METHOD=AES-128,URI="fixture"')
            else:
                text=text.replace('#EXT-X-ENDLIST','')
            body=text.encode()
            self.send_response(200)
            self.send_header('Content-Type','application/vnd.apple.mpegurl')
            self.send_header('Content-Length',str(len(body)))
            self.end_headers()
            if self.command=='GET':
                self.wfile.write(body)
            return None
        if self.path in ('/broken.m3u8','/list-one.html','/list-two.html'):
            if self.path == '/broken.m3u8':
                from pathlib import Path
                body=Path('stream.m3u8').read_bytes().replace(b'part1.ts',b'part999.ts')
                mime='application/vnd.apple.mpegurl'
            else:
                body=b'<html><title>Local series</title><video src="/sample.mp4?item=1"></video><video src="/sample.mp4?item=2"></video></html>'
                mime='text/html'
            self.send_response(200)
            self.send_header('Content-Type',mime)
            self.send_header('Content-Length',str(len(body)))
            self.end_headers()
            if self.command=='GET':
                self.wfile.write(body)
            return None
        if self.path.startswith('/sample.mp4?item='):
            self.path='/sample.mp4'
        if self.path in ('/stream.m3u8', '/private.m3u8') or self.path.startswith('/part'):
            import re
            if self.path != '/stream.m3u8' and not re.fullmatch(r'/private\.m3u8|/part\d+\.ts', self.path):
                self.send_error(404)
                return None
            if self.path != '/stream.m3u8' and 'fixture=local-only' not in self.headers.get('Cookie',''):
                self.send_error(403)
                return None
            if self.path == '/private.m3u8':
                self.path = '/stream.m3u8'
            return super().send_head()
        if self.path == '/members.mp4':
            if 'fixture=local-only' not in self.headers.get('Cookie',''):
                self.send_error(403)
                return None
            self.path = '/sample.mp4'
        if self.path != '/sample.mp4':
            self.send_error(404)
            return None
        return super().send_head()

ThreadingHTTPServer(('127.0.0.1',19487),Sample).serve_forever()
