"""Outage mid-recording: recording continues, queue catches up after the server returns."""
import os
import pathlib
import shutil
import socket
import subprocess
import tempfile
import time

root = pathlib.Path(__file__).resolve().parent
server = pathlib.Path(os.environ.get('KIWI_TEST_SERVER', str(root / 'server/bin/portable-upload/Kiwi.Server.exe')))

def wait_port(port, process=None):
    deadline = time.monotonic() + 10
    while True:
        try:
            socket.create_connection(('127.0.0.1', port), timeout=.2).close()
            return
        except OSError:
            if process is not None and process.poll() is not None:
                raise AssertionError('server exited')
            if time.monotonic() > deadline:
                raise AssertionError('port did not open')
            time.sleep(.1)

with tempfile.TemporaryDirectory(prefix='kiwi-outage-') as name:
    base = pathlib.Path(name)
    app = base / 'client'
    tools = app / 'tools'
    tools.mkdir(parents=True)
    client = app / 'Kiwi.Client.exe'
    shutil.copy2(root / 'client/Kiwi.Client.exe', client)
    shutil.copy2(root / 'client/tools/ffmpeg.exe', tools / 'ffmpeg.exe')
    (app / 'settings.txt').write_text('KIWI/1 SETTINGS 1 1 2000000 4 1\n', encoding='ascii')
    settings, store = base / 'settings', base / 'recordings'
    settings.mkdir()
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0))
        port = sock.getsockname()[1]

    process = subprocess.Popen([str(server), '127.0.0.1', str(port), str(settings), str(store)],
                               stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    try:
        wait_port(port, process)
        started = time.monotonic()
        live = subprocess.Popen([str(client), 'record-synthetic-live', '14', '127.0.0.1', str(port)],
                                stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
        time.sleep(6)
        process.terminate()
        process.wait(timeout=5)
        stdout, stderr = live.communicate(timeout=120)
        elapsed = time.monotonic() - started
        assert live.returncode == 0, (stdout, stderr)
        assert elapsed < 30, elapsed
        kept = list((app / 'buffer').glob('*.mkv'))
        assert kept and not list((app / 'buffer').glob('*.raw')), (stdout, stderr)
    finally:
        if process.poll() is None:
            process.terminate()
            process.wait(timeout=5)

    process = subprocess.Popen([str(server), '127.0.0.1', str(port), str(settings), str(store)],
                               stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    try:
        wait_port(port, process)
        drained = subprocess.run([str(client), 'drain', '127.0.0.1', str(port)], capture_output=True, text=True, timeout=60)
        assert drained.returncode == 0, (drained.stdout, drained.stderr)
        published = {p.stem for p in (store / os.environ['COMPUTERNAME']).glob('*/*.mkv')}
        closed = [line.split()[1] for line in stdout.splitlines() if line.startswith('CLOSED ')]
        ids = {pathlib.Path(p).stem.split('-')[-1] for p in closed} | {p.stem.split('-')[-1] for p in kept}
        assert ids <= published, (ids, published)
        assert not list((app / 'buffer').glob('*.mkv'))
    finally:
        process.terminate()
        process.wait(timeout=5)
    print('PASS: server killed mid-recording; recording finished on time; queue delivered after restart')
