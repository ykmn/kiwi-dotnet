"""Agent: follows server settings, records while enabled, uploads in background."""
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

with tempfile.TemporaryDirectory(prefix='kiwi-agent-') as name:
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
                                 stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
        time.sleep(5)
        assert not (app / 'buffer').exists() or not list((app / 'buffer').iterdir()), 'recording while disabled'

        (settings_dir / (machine + '.txt')).write_text('KIWI/1 SETTINGS 2 1 2000000 4 1\n', encoding='ascii')
        wait_for(lambda: list((app / 'buffer').glob('*.mkv')) or list((app / 'buffer').glob('*.raw')),
                 15, 'agent did not start recording')
        time.sleep(10)

        (settings_dir / (machine + '.txt')).write_text('KIWI/1 SETTINGS 3 1 2000000 4 0\n', encoding='ascii')
        wait_for(lambda: not list((app / 'buffer').glob('*.raw')) and
                 not list((app / 'buffer').glob('*.mkv')), 30, 'queue not drained after disable')
    finally:
        if agent is not None and agent.poll() is None:
            subprocess.run(['taskkill', '/F', '/T', '/PID', str(agent.pid)], capture_output=True)
            agent.wait(timeout=10)
        process.terminate()
        process.wait(timeout=5)
    if agent is not None:
        agent.communicate(timeout=5)
    print('PASS: agent idle when disabled, records when enabled, queue empty after disable')
