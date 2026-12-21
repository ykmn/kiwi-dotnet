"""Exercise server settings, client cache and local FFmpeg recording together."""
import json
import os
import pathlib
import shutil
import socket
import subprocess
import tempfile
import time

root = pathlib.Path(__file__).resolve().parent
server = pathlib.Path(os.environ.get('KIWI_TEST_SERVER', str(root / 'server' / 'bin' / 'portable' / 'Kiwi.Server.exe')))
ffmpeg = root / 'client' / 'tools' / 'ffmpeg.exe'
ffprobe = root / 'client' / 'tools' / 'ffprobe.exe'
with tempfile.TemporaryDirectory(prefix='kiwi-workflow-') as name:
    base = pathlib.Path(name)
    app = base / 'client'
    tools = app / 'tools'
    tools.mkdir(parents=True)
    client = app / 'Kiwi.Client.exe'
    shutil.copy2(root / 'client' / 'Kiwi.Client.exe', client)
    shutil.copy2(ffmpeg, tools / 'ffmpeg.exe')
    settings = base / 'server-settings'
    settings.mkdir()
    (settings / (os.environ['COMPUTERNAME'] + '.txt')).write_text(
        'KIWI/1 SETTINGS 7 1 2000000 600 1\n', encoding='ascii')
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0))
        port = sock.getsockname()[1]
    process = subprocess.Popen([str(server), '127.0.0.1', str(port), str(settings)],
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
        synced = subprocess.run([str(client), 'sync', '127.0.0.1', str(port)], capture_output=True, text=True, timeout=10)
        assert synced.returncode == 0 and synced.stdout.startswith('SYNCED KIWI/1 SETTINGS 7 '), (synced.stdout, synced.stderr)
    finally:
        process.terminate()
        process.wait(timeout=5)
    offline = subprocess.run([str(client), 'sync', '127.0.0.1', str(port)], capture_output=True, text=True, timeout=10)
    assert offline.returncode == 0 and offline.stdout.startswith('CACHED KIWI/1 SETTINGS 7 '), (offline.stdout, offline.stderr)
    recorded = subprocess.run([str(client), 'record-synthetic', '4'], capture_output=True, text=True, timeout=30)
    assert recorded.returncode == 0 and recorded.stdout.startswith('RECORDED '), (recorded.stdout, recorded.stderr)
    output = pathlib.Path(recorded.stdout.strip()[len('RECORDED '):])
    probe = subprocess.run([str(ffprobe), '-v', 'error', '-select_streams', 'v:0', '-show_entries',
                            'stream=codec_name:frame=best_effort_timestamp_time', '-of', 'json', str(output)],
                           capture_output=True, text=True, check=True)
    data = json.loads(probe.stdout)
    pts = [float(frame['best_effort_timestamp_time']) for frame in data['frames']]
    assert data['streams'][0]['codec_name'] == 'h264' and pts == [0, 1, 2, 3], data
    print('PASS: server settings -> client cache -> offline recording -> H.264 MKV')
