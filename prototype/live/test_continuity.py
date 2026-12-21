"""Exercise a two-minute synthetic recording across multiple clock boundaries."""
import json
import pathlib
import socket
import subprocess
import tempfile

from test_live_helpers import ready, start_server, wait

exe = pathlib.Path(__file__).with_name('LiveTransport.exe')
duration = 120

with tempfile.TemporaryDirectory(prefix='kiwi-continuity-') as name:
    root = pathlib.Path(name)
    queue, store = root / 'queue', root / 'store'
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0))
        port = sock.getsockname()[1]
    server = start_server(port, store)
    try:
        wait(lambda: ready(port))
        result = subprocess.run(
            [str(exe), 'record', 'synthetic', '1', '10', '127.0.0.1', str(port), str(queue), str(duration)],
            capture_output=True, text=True, timeout=duration + 45)
        assert result.returncode == 0, (result.stdout, result.stderr)
        ids = [line.split()[1] for line in result.stdout.splitlines() if line.startswith('CLOSED ')]
        assert len(ids) >= 12 and len(ids) == len(set(ids)), result.stdout
        drain = subprocess.run([str(exe), 'drain', '127.0.0.1', str(port), str(queue), '30'],
                               capture_output=True, text=True, timeout=45)
        assert drain.returncode == 0, (drain.stdout, drain.stderr)
        assert not list(queue.glob('*.mkv')) and not list(queue.glob('*.open'))
        assert {p.stem for p in store.glob('*.mkv')} == set(ids)
        frames = 0
        for ident in ids:
            path = store / (ident + '.mkv')
            subprocess.run(['ffmpeg', '-v', 'error', '-xerror', '-i', str(path), '-f', 'null', '-'], check=True)
            probe = subprocess.run(
                ['ffprobe', '-v', 'error', '-select_streams', 'v:0', '-show_entries',
                 'frame=best_effort_timestamp_time', '-of', 'json', str(path)],
                capture_output=True, text=True, check=True)
            timestamps = [float(frame['best_effort_timestamp_time']) for frame in json.loads(probe.stdout)['frames']]
            assert timestamps and all(abs(b - a - 1) < .01 for a, b in zip(timestamps, timestamps[1:])), (ident, timestamps)
            frames += len(timestamps)
        assert duration - 1 <= frames <= duration + 2, (frames, result.stdout, result.stderr)
        print('PASS: %d fragments delivered and decoded; %d frames in %d seconds' % (len(ids), frames, duration))
    finally:
        if server.poll() is None:
            server.terminate()
            server.wait(timeout=5)
