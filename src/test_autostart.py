"""Autostart: Run key install/uninstall and single agent per session."""
import os
import pathlib
import shutil
import socket
import subprocess
import tempfile
import time

root = pathlib.Path(__file__).resolve().parent
RUN_KEY = r'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

def reg_get(name):
    r = subprocess.run(['powershell', '-NoProfile', '-Command',
                        '(Get-ItemProperty -Path "%s" -Name "%s" -ErrorAction SilentlyContinue).%s' % (RUN_KEY, name, name)],
                       capture_output=True, text=True, timeout=30)
    return r.stdout.strip()

with tempfile.TemporaryDirectory(prefix='kiwi-autostart-') as name:
    base = pathlib.Path(name)
    app = base / 'client'
    tools = app / 'tools'
    tools.mkdir(parents=True)
    client = app / 'Kiwi.Client.exe'
    shutil.copy2(root / 'client/Kiwi.Client.exe', client)
    shutil.copy2(root / 'client/tools/ffmpeg.exe', tools / 'ffmpeg.exe')
    (app / 'settings.txt').write_text('KIWI/1 SETTINGS 1 1 2000000 4 0\n', encoding='ascii')

    try:
        installed = subprocess.run([str(client), 'install-autostart', '10.0.0.7', '45678', 'screen'],
                                   capture_output=True, text=True, timeout=30)
        assert installed.returncode == 0 and installed.stdout.startswith('INSTALLED '), (installed.stdout, installed.stderr)
        value = reg_get('KiwiAgent')
        assert str(client) in value and 'agent 10.0.0.7 45678 screen' in value, value

        again = subprocess.run([str(client), 'install-autostart', '10.0.0.8', '45679', 'synthetic'],
                               capture_output=True, text=True, timeout=30)
        assert again.returncode == 0, (again.stdout, again.stderr)
        value = reg_get('KiwiAgent')
        assert 'agent 10.0.0.8 45679 synthetic' in value, value

        with socket.socket() as sock:
            sock.bind(('127.0.0.1', 0))
            port = sock.getsockname()[1]
        first = subprocess.Popen([str(client), 'agent', '127.0.0.1', str(port), 'synthetic'],
                                 stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        try:
            time.sleep(3)
            second = subprocess.run([str(client), 'agent', '127.0.0.1', str(port), 'synthetic'],
                                    capture_output=True, text=True, timeout=30)
            assert second.returncode != 0 and 'already running' in second.stderr, (second.stdout, second.stderr)
        finally:
            if first.poll() is None:
                subprocess.run(['taskkill', '/F', '/T', '/PID', str(first.pid)], capture_output=True)
                first.wait(timeout=10)

        removed = subprocess.run([str(client), 'uninstall-autostart'], capture_output=True, text=True, timeout=30)
        assert removed.returncode == 0 and reg_get('KiwiAgent') == '', (removed.stdout, removed.stderr)
        removed_again = subprocess.run([str(client), 'uninstall-autostart'], capture_output=True, text=True, timeout=30)
        assert removed_again.returncode == 0, (removed_again.stdout, removed_again.stderr)
    finally:
        subprocess.run([str(client), 'uninstall-autostart'], capture_output=True, timeout=30)
    print('PASS: Run key installed/updated/removed; second agent instance refused')
