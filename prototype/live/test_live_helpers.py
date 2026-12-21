import socket
import subprocess
import time
from pathlib import Path

exe = Path(__file__).with_name('LiveTransport.exe')

def wait(predicate, seconds=15):
    until = time.monotonic() + seconds
    while time.monotonic() < until:
        if predicate():
            return
        time.sleep(.1)
    raise AssertionError('timeout')

def start_server(port, folder):
    return subprocess.Popen([str(exe), 'serve', '127.0.0.1', str(port), str(folder)],
                            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)

def ready(port):
    try:
        with socket.create_connection(('127.0.0.1', port), timeout=.2):
            return True
    except OSError:
        return False
