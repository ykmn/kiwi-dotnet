"""Drain closed fragments from the client buffer to the server."""
import os
import pathlib
import shutil
import socket
import subprocess
import tempfile
import time

root = pathlib.Path(__file__).resolve().parent
server = pathlib.Path(os.environ.get('KIWI_TEST_SERVER', str(root / 'server/bin/portable-upload/Kiwi.Server.exe')))
with tempfile.TemporaryDirectory(prefix='kiwi-drain-') as name:
    base = pathlib.Path(name)
    app = base / 'client'
    tools = app / 'tools'
    tools.mkdir(parents=True)
    client = app / 'Kiwi.Client.exe'
    shutil.copy2(root / 'client/Kiwi.Client.exe', client)
    shutil.copy2(root / 'client/tools/ffmpeg.exe', tools / 'ffmpeg.exe')
    (app / 'settings.txt').write_text('KIWI/1 SETTINGS 1 1 2000000 5 1\n', encoding='ascii')
    recorded = subprocess.run([str(client), 'record-synthetic-segments', '12'], capture_output=True, text=True, timeout=60)
    assert recorded.returncode == 0, (recorded.stdout, recorded.stderr)
    closed = [line.split()[1] for line in recorded.stdout.splitlines() if line.startswith('CLOSED ')]
    assert len(closed) >= 2, recorded.stdout
    ids = {pathlib.Path(path).stem.split('-')[-1] for path in closed}
    settings, store = base / 'settings', base / 'recordings'
    settings.mkdir()

    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0))
        port = sock.getsockname()[1]
    offline = subprocess.run([str(client), 'drain', '127.0.0.1', str(port)], capture_output=True, text=True, timeout=60)
    assert offline.returncode != 0 and len(list((app / 'buffer').glob('*.mkv'))) == len(closed), (offline.stdout, offline.stderr)

    process = subprocess.Popen([str(server), '127.0.0.1', str(port), str(settings), str(store)],
                               stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    try:
        deadline = time.monotonic() + 10
        while True:
            try:
                socket.create_connection(('127.0.0.1', port), timeout=.2).close()
                break
            except OSError:
                if process.poll() is not None or time.monotonic() > deadline:
                    raise AssertionError('server did not start')
                time.sleep(.1)
        drained = subprocess.run([str(client), 'drain', '127.0.0.1', str(port)], capture_output=True, text=True, timeout=60)
        assert drained.returncode == 0, (drained.stdout, drained.stderr)
        published = {p.stem for p in (store / os.environ['COMPUTERNAME']).glob('*/*.mkv')}
        assert published == ids, (published, ids)
        assert not list((app / 'buffer').glob('*.mkv'))
        again = subprocess.run([str(client), 'drain', '127.0.0.1', str(port)], capture_output=True, text=True, timeout=60)
        assert again.returncode == 0 and again.stdout == '', (again.stdout, again.stderr)
    finally:
        process.terminate()
        process.wait(timeout=5)
    print('PASS: offline keeps fragments; drain delivers all; second drain is a no-op')
