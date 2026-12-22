"""Verify delivery and retries using a synthetic recording and temporary folders."""
import hashlib
import os
import pathlib
import shutil
import socket
import subprocess
import tempfile
import time
import uuid

root = pathlib.Path(__file__).resolve().parent
server = pathlib.Path(os.environ.get('KIWI_TEST_SERVER', str(root / 'server/bin/portable-upload/Kiwi.Server.exe')))
with tempfile.TemporaryDirectory(prefix='kiwi-upload-') as name:
    base = pathlib.Path(name)
    app = base / 'client'
    tools = app / 'tools'
    tools.mkdir(parents=True)
    client = app / 'Kiwi.Client.exe'
    shutil.copy2(root / 'client/Kiwi.Client.exe', client)
    shutil.copy2(root / 'client/tools/ffmpeg.exe', tools / 'ffmpeg.exe')
    (app / 'settings.txt').write_text('KIWI/1 SETTINGS 1 1 2000000 600 1\n', encoding='ascii')
    recorded = subprocess.run([str(client), 'record-synthetic', '4'], capture_output=True, text=True, timeout=30)
    assert recorded.returncode == 0 and recorded.stdout.startswith('RECORDED '), (recorded.stdout, recorded.stderr)
    source = pathlib.Path(recorded.stdout.strip()[len('RECORDED '):])
    original = source.read_bytes()
    digest = hashlib.sha256(original).hexdigest()
    ident = source.stem.split('-')[-1]
    settings, store = base / 'settings', base / 'recordings'
    settings.mkdir()
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0))
        port = sock.getsockname()[1]
    def send(path):
        return subprocess.run([str(client), 'send', '127.0.0.1', str(port), str(path)], capture_output=True, text=True, timeout=20)
    unavailable = send(source)
    assert unavailable.returncode != 0 and source.read_bytes() == original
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
        for _ in range(2):
            result = send(source)
            assert result.returncode == 0 and result.stdout.strip() == 'STORED ' + ident + ' ' + digest, (result.stdout, result.stderr)
            assert source.read_bytes() == original
        published = store / os.environ['COMPUTERNAME'] / time.strftime('%Y-%m-%d') / (ident + '.mkv')
        assert published.read_bytes() == original
        other = base / 'other'
        other.mkdir()
        conflict = other / source.name
        conflict.write_bytes(original + b'conflict')
        result = send(conflict)
        assert result.returncode != 0 and published.read_bytes() == original and conflict.exists()
        partial_id = uuid.uuid4().hex
        with socket.create_connection(('127.0.0.1', port), timeout=3) as connection:
            header = 'KIWI/1 PUT %s %s 100 %s\n' % (os.environ['COMPUTERNAME'], partial_id, '0' * 64)
            connection.sendall(header.encode('ascii') + b'123')
        # A subsequent request confirms the sequential server finished handling the interruption.
        result = send(source)
        assert result.returncode == 0, (result.stdout, result.stderr)
        assert not (published.parent / (partial_id + '.mkv')).exists()
        assert not list(published.parent.glob('*.part'))
        lost_id = uuid.uuid4().hex
        lost_source = other / ('synthetic-' + lost_id + '.mkv')
        lost_source.write_bytes(original)
        with socket.create_connection(('127.0.0.1', port), timeout=3) as connection:
            header = 'KIWI/1 PUT %s %s %d %s\n' % (os.environ['COMPUTERNAME'], lost_id, len(original), digest)
            connection.sendall(header.encode('ascii') + original)
            connection.shutdown(socket.SHUT_WR)
        result = send(lost_source)
        assert result.returncode == 0, (result.stdout, result.stderr)
        assert (published.parent / (lost_id + '.mkv')).read_bytes() == original
        assert lost_source.read_bytes() == original
        with socket.create_connection(('127.0.0.1', port), timeout=3) as connection:
            connection.sendall(b'KIWI/1 PUT ../bad bad 1 bad\n')
            assert connection.recv(64) == b'KIWI/1 ERROR\n'
        print('PASS: offline retention, delivery, duplicate, lost ACK, conflict, interrupted upload and invalid header')
    finally:
        process.terminate()
        process.wait(timeout=5)
