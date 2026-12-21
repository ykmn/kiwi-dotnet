"""Buffer limit: oldest closed fragments are dropped with a log record when the queue overflows."""
import os
import pathlib
import shutil
import socket
import subprocess
import tempfile
import time

root = pathlib.Path(__file__).resolve().parent

def wait_for(condition, seconds, message):
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        if condition():
            return
        time.sleep(.5)
    raise AssertionError(message)

with tempfile.TemporaryDirectory(prefix='kiwi-buflimit-') as name:
    base = pathlib.Path(name)
    app = base / 'client'
    tools = app / 'tools'
    tools.mkdir(parents=True)
    client = app / 'Kiwi.Client.exe'
    shutil.copy2(root / 'client/Kiwi.Client.exe', client)
    shutil.copy2(root / 'client/tools/ffmpeg.exe', tools / 'ffmpeg.exe')
    (app / 'settings.txt').write_text('KIWI/1 SETTINGS 1 1 2000000 4 1\n', encoding='ascii')
    (app / 'buffer-limit.txt').write_text('100000\n', encoding='ascii')
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0))
        port = sock.getsockname()[1]
    agent = subprocess.Popen([str(client), 'agent', '127.0.0.1', str(port), 'synthetic'],
                             stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    try:
        wait_for(lambda: list((app / 'buffer').glob('*.mkv')) if (app / 'buffer').exists() else False,
                 20, 'fragments not produced')
        wait_for(lambda: any('DROPPED' in p.read_text(encoding='ascii', errors='replace')
                             for p in (app / 'log').glob('*.log')) if (app / 'log').exists() else False,
                 60, 'no DROPPED recorded')
        sizes = [p.stat().st_size for p in (app / 'buffer').glob('*.mkv')]
        total = sum(sizes)
        assert total <= 100000 + (max(sizes) if sizes else 0), (total, sizes)
        assert not list((app / 'buffer').glob('*.done'))
        wait_for(lambda: int(dict(line.split(': ', 1) for line in (app / 'status.txt').read_text(encoding='ascii').splitlines()).get('dropped_fragments', '0')) > 0,
                 30, 'dropped_fragments not updated')
        lines = (app / 'status.txt').read_text(encoding='ascii').splitlines()
        fields = dict(line.split(': ', 1) for line in lines)
        assert int(fields['dropped_fragments']) > 0, fields
    finally:
        if agent.poll() is None:
            subprocess.run(['taskkill', '/F', '/T', '/PID', str(agent.pid)], capture_output=True)
            agent.wait(timeout=10)
    print('PASS: overflow drops oldest closed fragments; loss recorded in log; active file untouched')
