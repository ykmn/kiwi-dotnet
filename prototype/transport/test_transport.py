import hashlib
import os
import pathlib
import socket
import struct
import subprocess
import tempfile
import time
import uuid

ROOT = pathlib.Path(__file__).resolve().parent
EXE = ROOT / 'Transport.exe'


def run(*args, expected=0):
    p = subprocess.run([str(EXE), *map(str, args)], capture_output=True, text=True, timeout=30)
    if p.returncode != expected:
        raise AssertionError((args, p.returncode, p.stdout, p.stderr))
    return p


def wait_for(predicate, seconds=10):
    end = time.monotonic() + seconds
    while time.monotonic() < end:
        if predicate():
            return
        time.sleep(.05)
    raise AssertionError('timed out waiting for condition')


def raw(port, ident, data, *, partial=False, reset=False):
    digest = hashlib.sha256(data).hexdigest()
    s = socket.create_connection(('127.0.0.1', port), timeout=5)
    s.sendall(('KIWI1 %s %d %s\n' % (ident, len(data), digest)).encode('ascii'))
    s.sendall(data[:100] if partial else data)
    if reset:
        s.shutdown(socket.SHUT_WR)
        s.close()
        return None
    if partial:
        s.close()
        return None
    f = s.makefile('rb')
    answer = f.readline().decode('ascii').strip()
    f.close()
    s.close()
    return answer


def main():
    if not EXE.exists():
        raise SystemExit('Build Transport.exe first; see README.md')
    with tempfile.TemporaryDirectory(prefix='kiwi-transport-') as tmp:
        base = pathlib.Path(tmp)
        q, store = base / 'queue', base / 'store'
        source = base / 'input.mkv'
        subprocess.run(['ffmpeg', '-v', 'error', '-f', 'lavfi', '-i',
                        'testsrc2=size=128x72:rate=1', '-frames:v', '3', '-c:v',
                        'libx264', '-f', 'matroska', str(source)], check=True)
        data = source.read_bytes()
        with socket.socket() as sock:
            sock.bind(('127.0.0.1', 0))
            port = sock.getsockname()[1]
        run('enqueue', q, source)
        queued = list(q.glob('*.mkv'))
        assert len(queued) == 1 and queued[0].read_bytes() == data
        # No server: no acknowledgement, queue must remain intact.
        run('send', '127.0.0.1', port, q, expected=1)
        assert queued[0].exists() and queued[0].read_bytes() == data
        server = subprocess.Popen([str(EXE), 'serve', '127.0.0.1', str(port), str(store)],
                                  stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        try:
            def ready():
                if server.poll() is not None:
                    raise AssertionError('server exited')
                try:
                    with socket.create_connection(('127.0.0.1', port), timeout=.2):
                        return True
                except OSError:
                    return False
            wait_for(ready)
            ident = queued[0].stem
            raw(port, ident, data, partial=True)
            wait_for(lambda: not list(store.glob('*.part')))
            assert not (store / (ident + '.mkv')).exists()
            run('send', '127.0.0.1', port, q)
            final = store / (ident + '.mkv')
            assert final.read_bytes() == data and not queued[0].exists()
            # Recreate queue as if ACK had been lost; restarting server must preserve deduplication.
            server.terminate()
            server.wait(timeout=5)
            queued[0].write_bytes(data)
            server = subprocess.Popen([str(EXE), 'serve', '127.0.0.1', str(port), str(store)],
                                      stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            wait_for(ready)
            run('send', '127.0.0.1', port, q)
            assert not queued[0].exists() and final.read_bytes() == data
            assert len(list(store.glob('*.mkv'))) == 1
            # Same ID, different bytes must not overwrite previously committed recording.
            queued[0].write_bytes(data + b'conflict')
            p = run('send', '127.0.0.1', port, q, expected=1)
            assert 'CONFLICT' in p.stderr and queued[0].exists() and final.read_bytes() == data
            queued[0].unlink()
            # Actual lost response after full upload; replay returns OK without another file.
            lost = uuid.uuid4().hex
            raw(port, lost, data, reset=True)
            wait_for(lambda: (store / (lost + '.mkv')).exists())
            replay = raw(port, lost, data)
            assert replay == 'OK %s %s' % (lost, hashlib.sha256(data).hexdigest())
            assert len(list(store.glob('*.mkv'))) == 2
            # Confirm PTS and decodability of the recording after transport.
            probe = subprocess.run(['ffprobe', '-v', 'error', '-select_streams', 'v:0',
                                    '-show_entries', 'stream=codec_name:frame=best_effort_timestamp_time',
                                    '-of', 'csv=p=0', str(final)], check=True, capture_output=True, text=True)
            assert 'h264' in probe.stdout and '2.000000' in probe.stdout, probe.stdout
            subprocess.run(['ffmpeg', '-v', 'error', '-i', str(final), '-f', 'null', '-'], check=True)
            # Continuous sender retries while the server is down, then delivers automatically.
            server.terminate()
            server.wait(timeout=5)
            run('enqueue', q, source)
            pending = list(q.glob('*.mkv'))
            assert len(pending) == 1
            watcher = subprocess.Popen([str(EXE), 'watch', '127.0.0.1', str(port), str(q)],
                                       stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            try:
                time.sleep(2.5)
                assert pending[0].exists() and watcher.poll() is None
                server = subprocess.Popen([str(EXE), 'serve', '127.0.0.1', str(port), str(store)],
                                          stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
                wait_for(ready)
                wait_for(lambda: not pending[0].exists())
                assert (store / pending[0].name).read_bytes() == data
            finally:
                watcher.terminate()
                watcher.wait(timeout=5)
            print('PASS: offline queue, interrupted upload, retry, restart, duplicate, conflict, lost ACK, auto-reconnect, MKV decode/PTS')
        finally:
            if server.poll() is None:
                server.terminate()
                server.wait(timeout=5)


if __name__ == '__main__':
    main()


