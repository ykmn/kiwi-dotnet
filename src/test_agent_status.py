"""Agent status file and log reflect desired and actual state."""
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

def wait_for(condition, seconds, message):
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        if condition():
            return
        time.sleep(.5)
    raise AssertionError(message)

def status(app):
    lines = (app / 'status.txt').read_text(encoding='ascii').splitlines()
    return dict(line.split(': ', 1) for line in lines)

with tempfile.TemporaryDirectory(prefix='kiwi-agentstat-') as name:
    base = pathlib.Path(name)
    app = base / 'client'
    tools = app / 'tools'
    tools.mkdir(parents=True)
    client = app / 'Kiwi.Client.exe'
    shutil.copy2(root / 'client/Kiwi.Client.exe', client)
    shutil.copy2(root / 'client/tools/ffmpeg.exe', tools / 'ffmpeg.exe')
    settings_dir, store = base / 'settings', base / 'recordings'
    settings_dir.mkdir()
    machine = os.environ['COMPUTERNAME']
    (settings_dir / (machine + '.txt')).write_text('KIWI/1 SETTINGS 1 1 2000000 4 0\n', encoding='ascii')
    (app / 'settings.txt').write_text('KIWI/1 SETTINGS 1 1 2000000 4 0\n', encoding='ascii')
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0))
        port = sock.getsockname()[1]
    process = subprocess.Popen([str(server), '127.0.0.1', str(port), str(settings_dir), str(store)],
                               stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    agent = None
    try:
        wait_port(port, process)
        agent = subprocess.Popen([str(client), 'agent', '127.0.0.1', str(port), 'synthetic'],
                                 stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        wait_for(lambda: (app / 'status.txt').exists(), 10, 'status not written')
        wait_for(lambda: status(app).get('last_sync') == 'OK', 10, 'sync not OK')
        idle = status(app)
        assert idle['recording_requested'] == '0' and idle['recording_active'] == '0', idle
        assert idle['queue_files'] == '0', idle

        (settings_dir / (machine + '.txt')).write_text('KIWI/1 SETTINGS 2 1 2000000 4 1\n', encoding='ascii')
        wait_for(lambda: status(app).get('recording_active') == '1', 20, 'recording not active')
        active = status(app)
        assert active['recording_requested'] == '1' and active['generation'] == '2', active
        time.sleep(9)

        (settings_dir / (machine + '.txt')).write_text('KIWI/1 SETTINGS 3 1 2000000 4 0\n', encoding='ascii')
        wait_for(lambda: status(app).get('recording_active') == '0', 30, 'recording not stopped')
        wait_for(lambda: status(app).get('queue_files') == '0', 30, 'queue not drained')
        final = status(app)
        assert final['generation'] == '3' and final['queue_files'] == '0', final
        logs = list((app / 'log').glob('*.log'))
        assert logs and 'SYNCED' in logs[0].read_text(encoding='ascii'), logs
    finally:
        if agent is not None and agent.poll() is None:
            subprocess.run(['taskkill', '/F', '/T', '/PID', str(agent.pid)], capture_output=True)
            agent.wait(timeout=10)
        process.terminate()
        process.wait(timeout=5)
    print('PASS: status file tracks desired/actual state, queue and sync; log written')
