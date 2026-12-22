"""Crash recovery: unfinished .raw fragments are remuxed and delivered."""
import json
import os
import pathlib
import shutil
import socket
import subprocess
import tempfile
import time

root = pathlib.Path(__file__).resolve().parent
server = pathlib.Path(os.environ.get('KIWI_TEST_SERVER', str(root / 'server/bin/portable-upload/Kiwi.Server.exe')))
ffmpeg = root / 'client' / 'tools' / 'ffmpeg.exe'
ffprobe = root / 'client' / 'tools' / 'ffprobe.exe'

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

def kill_tree(pid):
    subprocess.run(['taskkill', '/F', '/T', '/PID', str(pid)], capture_output=True)

with tempfile.TemporaryDirectory(prefix='kiwi-recover-') as name:
    base = pathlib.Path(name)
    app = base / 'client'
    tools = app / 'tools'
    tools.mkdir(parents=True)
    client = app / 'Kiwi.Client.exe'
    shutil.copy2(root / 'client/Kiwi.Client.exe', client)
    shutil.copy2(ffmpeg, tools / 'ffmpeg.exe')
    (app / 'settings.txt').write_text('KIWI/1 SETTINGS 1 1 2000000 4 1\n', encoding='ascii')
    settings, store = base / 'settings', base / 'recordings'
    settings.mkdir()
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0))
        port = sock.getsockname()[1]

    live = subprocess.Popen([str(client), 'record-synthetic-live', '60', '127.0.0.1', str(port)],
                            stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
    time.sleep(6)
    locked = subprocess.run([str(client), 'recover'], capture_output=True, text=True, timeout=30)
    assert locked.returncode == 0 and 'RECOVERED' not in locked.stdout, (locked.stdout, locked.stderr)
    kill_tree(live.pid)
    live.wait(timeout=10)
    raws = list((app / 'buffer').glob('*.raw'))
    assert raws, 'expected an unfinished fragment after kill'
    recovered = subprocess.run([str(client), 'recover'], capture_output=True, text=True, timeout=60)
    assert recovered.returncode == 0 and recovered.stdout.startswith('RECOVERED '), (recovered.stdout, recovered.stderr)
    assert not list((app / 'buffer').glob('*.raw'))
    target = pathlib.Path(recovered.stdout.strip().split()[1])
    assert target.is_file() and target.suffix == '.mkv'
    subprocess.run([str(ffmpeg), '-v', 'error', '-xerror', '-i', str(target), '-f', 'null', '-'], check=True)
    probe = subprocess.run([str(ffprobe), '-v', 'error', '-select_streams', 'v:0', '-show_entries',
                            'frame=best_effort_timestamp_time', '-of', 'json', str(target)],
                           capture_output=True, text=True, check=True)
    pts = [float(f['best_effort_timestamp_time']) for f in json.loads(probe.stdout)['frames']]
    assert pts and all(abs(b - a - 1) < .01 for a, b in zip(pts, pts[1:])), pts
    again = subprocess.run([str(client), 'recover'], capture_output=True, text=True, timeout=30)
    assert again.returncode == 0 and again.stdout == '', (again.stdout, again.stderr)

    expected = {p.stem.split('-')[-1] for p in (app / 'buffer').glob('*.mkv')}
    process = subprocess.Popen([str(server), '127.0.0.1', str(port), str(settings), str(store)],
                               stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    try:
        wait_port(port, process)
        drained = subprocess.run([str(client), 'drain', '127.0.0.1', str(port)], capture_output=True, text=True, timeout=60)
        assert drained.returncode == 0, (drained.stdout, drained.stderr)
        published = {p.stem for p in (store / os.environ['COMPUTERNAME']).glob('*/*.mkv')}
        assert expected and expected <= published, (expected, published)
        assert not list((app / 'buffer').glob('*.mkv'))
    finally:
        process.terminate()
        process.wait(timeout=5)
    print('PASS: locked fragment skipped; killed encoder recovered; fragment decodable and delivered')
