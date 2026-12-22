"""Check a ZIP through the host's read-only inspector in a disposable user profile."""
import json
import os
from pathlib import Path
import secrets
import socket
import subprocess
import sys
import time
import urllib.request
import urllib.error

base = Path(__file__).resolve().parents[1]
release = json.loads((base/'plugin/.acecode-plugin/plugin.json').read_text('utf-8'))['version']
archive = base/'dist'/f'ACEDive-{release}-win-x64.zip'
binary = Path(sys.argv[1]).resolve(strict=True)
root = base/'.artifacts'/('check-' + secrets.token_hex(5))
home = root/'profile'
work = root/'work'
work.mkdir(parents=True)
(home/'.acecode').mkdir(parents=True)
(home/'AppData').mkdir()
env = dict(os.environ, HOME=str(home), USERPROFILE=str(home),
           LOCALAPPDATA=str(home/'AppData'),APPDATA=str(home/'AppData'),
           NO_PROXY='127.0.0.1,localhost',HTTP_PROXY='',HTTPS_PROXY='',ALL_PROXY='')
with socket.socket() as s:
    s.bind(('127.0.0.1',0))
    port=s.getsockname()[1]
token = secrets.token_hex(32)
def call(route,obj=None):
    req = urllib.request.Request(f'http://127.0.0.1:{port}/api/'+route,
        data=None if obj is None else json.dumps(obj).encode(),
        headers={'Content-Type':'application/json','X-ACECode-Token':token})
    with urllib.request.build_opener(urllib.request.ProxyHandler({})).open(req,timeout=5) as resp:
        return json.load(resp)

proc = subprocess.Popen([binary,'daemon','--foreground','--require-local-token',f'--port={port}',
                         f'--token={token}',f'--cwd={work}',f'--run-dir={root/"run"}'],
                         env=env,cwd=work,stdin=subprocess.DEVNULL,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
try:
    for _ in range(100):
        if proc.poll() is not None:
            raise RuntimeError('ACECode fixture exited')
        try:
            call('health')
            break
        except OSError:
            time.sleep(.1)
    else:
        raise RuntimeError('Timed out waiting for fixture')
    try:
        result = call('plugins/inspect',{'path':str(archive)})
    except urllib.error.HTTPError as e:
        print(e.code,e.read()[:450])
        raise
    print(json.dumps(result,ensure_ascii=False)[:1650])
    assert result.get('plugin',{}).get('name') == 'acedive'
    assert not result.get('diagnostics')
    assert any(a.get("id")=="speech" and "--speech-settings" in a.get("command","")
               for a in result["plugin"].get("actions", []))
finally:
    proc.terminate()
    proc.wait(timeout=5)
