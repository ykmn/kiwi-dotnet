"""Live upload: fragments reach the server during recording; offline keeps the queue."""
import os
import pathlib
import shutil
import socket
import subprocess
import tempfile
import time

root = pathlib.Path(__file__).resolve().parent
server = pathlib.Path(os.environ.get('KIWI_TEST_SERVER', str(root / 'server/bin/portable-upload/Kiwi.Server.exe')))

def prepare(base):
    app = base / 'client'
    tools = app / 'tools'
    tools.mkdir(parents=True)
    client = app / 'Kiwi.Client.exe'
    shutil.copy2(root / 'client/Kiwi.Client.exe', client)
    shutil.copy2(root / 'client/tools/ffmpeg.exe', tools / 'ffmpeg.exe')
    (app / 'settings.txt').write_text('KIWI/1 SETTINGS 1 1 2000000 4 1\n', encoding='ascii')
    return app, client

def wait_server(port, process):
    deadline = time.monotonic() + 10
    while True:
        try:
            socket.create_connection(('127.0.0.1', port), timeout=.2).close()
            return
        except OSError:
            if process.poll() is not None or time.monotonic() > deadline:
                raise AssertionError('server did not start')
            time.sleep(.1)

with tempfile.TemporaryDirectory(prefix='kiwi-liveup-') as name:
    base = pathlib.Path(name)
    app, client = prepare(base)
    settings, store = base / 'settings', base / 'recordings'
    settings.mkdir()
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0))
        port = sock.getsockname()[1]

    offline = subprocess.run([str(client), 'record-synthetic-live', '9', '127.0.0.1', str(port)],
                             capture_output=True, text=True, timeout=120)
    assert offline.returncode == 0, (offline.stdout, offline.stderr)
    kept = list((app / 'buffer').glob('*.mkv'))
    assert len(kept) >= 2 and not list((app / 'buffer').glob('*.raw')), (offline.stdout, offline.stderr)

    process = subprocess.Popen([str(server), '127.0.0.1', str(port), str(settings), str(store)],
                               stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    try:
        wait_server(port, process)
        app2 = base / 'client2'
        shutil.copytree(app, app2)
        live = subprocess.run([str(app2 / 'Kiwi.Client.exe'), 'record-synthetic-live', '9', '127.0.0.1', str(port)],
                              capture_output=True, text=True, timeout=120)
        assert live.returncode == 0, (live.stdout, live.stderr)
        assert not list((app2 / 'buffer').glob('*.mkv')) and not list((app2 / 'buffer').glob('*.raw')), live.stdout
        published = {p.stem for p in (store / os.environ['COMPUTERNAME']).glob('*/*.mkv')}
        closed = [line.split()[1] for line in live.stdout.splitlines() if line.startswith('CLOSED ')]
        assert {pathlib.Path(p).stem.split('-')[-1] for p in closed} <= published, (closed, published)
        assert len(closed) >= 2, live.stdout
    finally:
        process.terminate()
        process.wait(timeout=5)
    print('PASS: live upload empties the queue; offline keeps fragments with closed MKV names')
