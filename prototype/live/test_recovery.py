import os, pathlib, socket, subprocess, tempfile, time, uuid

exe = pathlib.Path(__file__).with_name('LiveTransport.exe')
def wait(test, seconds=15):
    until = time.monotonic() + seconds
    while time.monotonic() < until:
        if test(): return
        time.sleep(.1)
    raise AssertionError('timeout')

def command(*args):
    p = subprocess.run([str(exe), *map(str,args)], text=True, capture_output=True, timeout=30)
    assert p.returncode == 0, (p.stdout, p.stderr)
    return p

with tempfile.TemporaryDirectory(prefix='kiwi-crash-') as name:
    root = pathlib.Path(name); queue = root/'queue'; store=root/'store'; queue.mkdir(); store.mkdir()
    ident = uuid.uuid4().hex; active = queue/(ident + '.open')
    ff = subprocess.Popen([os.environ.get('KIWI_FFMPEG', 'ffmpeg'),'-hide_banner','-loglevel','error','-y','-re','-f','lavfi','-i','testsrc2=size=320x180:rate=5','-c:v','libx264','-preset','ultrafast','-tune','zerolatency','-g','1','-flush_packets','1','-live','1','-f','matroska',str(active)],stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
    try:
        wait(lambda: active.exists() and active.stat().st_size > 10000)
    finally:
        subprocess.run(['taskkill', '/F', '/T', '/PID', str(ff.pid)], capture_output=True)
        ff.wait(timeout=5)
    command('recover', queue)
    repaired = list(queue.glob('*.mkv'))
    assert len(repaired)==1 and (queue/(ident+'.done')).exists() and not active.exists()
    subprocess.run(['ffmpeg','-v','error','-i',str(repaired[0]),'-f','null','-'],check=True)
    # Simulate interruption between recording the recovery marker and publishing the file.
    repair = repaired[0].with_suffix('.repair')
    repaired[0].rename(repair)
    command('recover', queue)
    assert list(queue.glob('*.mkv')) == repaired and not repair.exists()
    command('recover', queue)
    assert list(queue.glob('*.mkv')) == repaired
    with socket.socket() as sock:
        sock.bind(('127.0.0.1',0)); port=sock.getsockname()[1]
    server=subprocess.Popen([str(exe),'serve','127.0.0.1',str(port),str(store)],stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
    try:
        def ready():
            try:
                with socket.create_connection(('127.0.0.1',port),timeout=.2): return True
            except OSError: return False
        wait(ready)
        content = repaired[0].read_bytes(); filename = repaired[0].name
        # Model a muxer rewriting bytes after they were already uploaded.
        prefix = bytes([content[0] ^ 1]) + content[1:1024]
        with socket.create_connection(('127.0.0.1',port),timeout=5) as conn:
            conn.sendall(('PUT %s 0 %d\n' % (repaired[0].stem,len(prefix))).encode('ascii') + prefix)
            assert conn.makefile('rb').readline().startswith(b'SIZE ')
        command('upload','127.0.0.1',port,repaired[0],'closed')
        assert (store/filename).read_bytes() == content and not repaired[0].exists()
        command('recover', queue)
        assert not list(queue.glob('*.mkv'))
        print('PASS: killed encoder, remux recovered data, retry recovery, upload, no duplicate')
    finally:
        server.terminate(); server.wait(timeout=5)



