import datetime, json, pathlib, socket, subprocess, tempfile, time

exe = pathlib.Path(__file__).with_name('LiveTransport.exe')

def wait(predicate, seconds=15):
    until = time.monotonic() + seconds
    while time.monotonic() < until:
        if predicate(): return
        time.sleep(.1)
    raise AssertionError('timeout')

def start_server(port, folder):
    return subprocess.Popen([str(exe), 'serve', '127.0.0.1', str(port), str(folder)], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)

def ready(port):
    try:
        with socket.create_connection(('127.0.0.1', port), timeout=.2): return True
    except OSError: return False

with tempfile.TemporaryDirectory(prefix='kiwi-live-') as name:
    root = pathlib.Path(name); queue = root/'queue'; store = root/'store'
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0)); port = sock.getsockname()[1]
    server = start_server(port, store)
    recorder = None
    try:
        wait(lambda: ready(port))
        recorder = subprocess.Popen([str(exe),'record','synthetic','1','5','127.0.0.1',str(port),str(queue),'25'], stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
        wait(lambda: queue.exists() and list(queue.glob('*.open')) and store.exists() and any(p.stat().st_size > 1000 for p in store.glob('*.part')))
        print('PASS: live bytes reached server before file was closed', flush=True)
        server.terminate(); server.wait(timeout=5)
        wait(lambda: len(list(queue.glob('*.mkv'))) >= 1, seconds=12)
        backlog_id = next(queue.glob('*.mkv')).stem
        assert recorder.poll() is None
        server = start_server(port, store)
        wait(lambda: ready(port))
        def concurrent_progress():
            active = list(queue.glob('*.open'))
            if not active: return False
            active_partial = store / (active[0].stem + '.part')
            return (store / (backlog_id + '.mkv')).exists() and active_partial.exists() and active_partial.stat().st_size > 0
        wait(concurrent_progress, seconds=12)
        print('PASS: backlog reached server while active file was being transferred', flush=True)
        out, err = recorder.communicate(timeout=65)
        assert recorder.returncode == 0, (out, err)
        drain = subprocess.run([str(exe), 'drain', '127.0.0.1', str(port), str(queue), '10'], capture_output=True, text=True, timeout=30)
        assert drain.returncode == 0, (drain.stdout, drain.stderr, out, err)
        ids = [line.split()[1] for line in out.splitlines() if line.startswith('CLOSED ')]
        assert len(ids) >= 3, (out, err)
        assert all((store / (ident + '.mkv')).exists() for ident in ids), (out, err)
        assert not list(queue.glob('*.mkv')) and not list(queue.glob('*.open'))
        closed = [datetime.datetime.fromisoformat(line.split()[2]) for line in out.splitlines() if line.startswith('CLOSED ')]
        assert len(closed) >= 3, (out, err)
        # The last fragment is stopped by the requested run duration rather than a grid boundary.
        for stamp in closed[:-1]:
            wall = stamp.hour * 3600 + stamp.minute * 60 + stamp.second + stamp.microsecond / 1e6
            distance = min(wall % 5, 5 - wall % 5)
            assert distance < 1.6, (stamp, distance, out)
        print('PASS: closed fragments lie near the five-second clock grid')
        total_frames = 0
        for ident in ids:
            path = store / (ident + '.mkv')
            subprocess.run(['ffmpeg','-v','error','-i',str(path),'-f','null','-'],check=True)
            probe = subprocess.run(['ffprobe','-v','error','-select_streams','v:0','-show_entries','frame=best_effort_timestamp_time','-of','json',str(path)],capture_output=True,text=True,check=True)
            timestamps = [float(f['best_effort_timestamp_time']) for f in json.loads(probe.stdout)['frames']]
            assert all(abs((b-a)-1)<.01 for a,b in zip(timestamps,timestamps[1:])), timestamps
            total_frames += len(timestamps)
        assert 24 <= total_frames <= 27, (total_frames, out, err)
        print('PASS: recorded MKV fragments decode; 25-second recording has %d frames' % total_frames)
    finally:
        if recorder and recorder.poll() is None: recorder.terminate(); recorder.wait(timeout=5)
        if server.poll() is None: server.terminate(); server.wait(timeout=5)




