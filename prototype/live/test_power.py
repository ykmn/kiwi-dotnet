import os, pathlib, socket, subprocess, tempfile, time

exe=pathlib.Path(__file__).with_name('LiveTransport.exe')
def wait(test, seconds=15):
    until=time.monotonic()+seconds
    while time.monotonic()<until:
        if test(): return
        time.sleep(.1)
    raise AssertionError('timeout')
def ready(port):
    try:
        with socket.create_connection(('127.0.0.1',port),timeout=.2): return True
    except OSError: return False
def run(*args):
    p=subprocess.run([str(exe),*map(str,args)],capture_output=True,text=True,timeout=30)
    assert p.returncode==0,(p.stdout,p.stderr)
    return p
with tempfile.TemporaryDirectory(prefix='kiwi-power-') as name:
    root=pathlib.Path(name); queue=root/'queue'; store=root/'store'
    with socket.socket() as sock:
        sock.bind(('127.0.0.1',0)); port=sock.getsockname()[1]
    def server():
        return subprocess.Popen([str(exe),'serve','127.0.0.1',str(port),str(store)],stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
    service=server(); recorder=None
    try:
        wait(lambda: ready(port))
        recorder=subprocess.Popen([str(exe),'record','synthetic','5','60','127.0.0.1',str(port),str(queue),'120'],stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
        wait(lambda: queue.exists() and list(queue.glob('*.open')) and store.exists() and any(p.stat().st_size>10000 for p in store.glob('*.part')))
        original=next(queue.glob('*.open')); old_id=original.stem
        # Abruptly stop this test's recorder process tree and receiver.
        subprocess.run(['taskkill','/PID',str(recorder.pid),'/T','/F'],check=True,capture_output=True)
        recorder.wait(timeout=10)
        service.kill(); service.wait(timeout=5)
        run('recover',queue)
        recovered=list(queue.glob('*.mkv'))
        assert len(recovered)==1 and (queue/(old_id+'.done')).exists()
        expected=recovered[0].read_bytes(); recovered_name=recovered[0].name
        service=server(); wait(lambda: ready(port))
        run('drain','127.0.0.1',port,queue,'15')
        assert not recovered[0].exists() and (store/recovered_name).read_bytes()==expected
        assert (store/(old_id+'.part')).exists()
        run('recover',queue)
        assert not list(queue.glob('*.mkv'))
        subprocess.run(['ffmpeg','-v','error','-i',str(store/recovered_name),'-f','null','-'],check=True)
        print('PASS: abrupt recorder/encoder/server termination; recovery, replay, decodable MKV, no duplicate')
    finally:
        if recorder and recorder.poll() is None:
            subprocess.run(['taskkill','/PID',str(recorder.pid),'/T','/F'],capture_output=True)
            recorder.wait(timeout=5)
        if service.poll() is None:
            service.terminate(); service.wait(timeout=5)
