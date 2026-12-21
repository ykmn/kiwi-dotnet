import os
import pathlib
import socket
import subprocess
import threading
import time

root = pathlib.Path(__file__).resolve().parent
client = root / 'client' / 'Kiwi.Client.exe'
server = pathlib.Path(os.environ.get('KIWI_TEST_SERVER', str(root / 'server' / 'bin' / 'portable' / 'Kiwi.Server.exe')))

with socket.socket() as sock:
    sock.bind(('127.0.0.1', 0))
    port = sock.getsockname()[1]

process = subprocess.Popen([str(server), '127.0.0.1', str(port)],
                           stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
try:
    deadline = time.monotonic() + 10
    while True:
        try:
            connection = socket.create_connection(('127.0.0.1', port), timeout=.2)
            connection.close()
            break
        except OSError:
            if process.poll() is not None or time.monotonic() > deadline:
                raise AssertionError('server did not start')
            time.sleep(.1)
    result = subprocess.run([str(client), '127.0.0.1', str(port)], capture_output=True, text=True, timeout=10)
    assert result.returncode == 0 and result.stdout.startswith('CONNECTED '), (result.stdout, result.stderr)
    for request in (b'KIWI/2 HELLO test\n', b'KIWI/1 HELLO ../bad\n', b'A' * 256 + b'\n'):
        with socket.create_connection(('127.0.0.1', port), timeout=3) as connection:
            connection.sendall(request)
            assert connection.recv(64) == b'KIWI/1 ERROR\n'
    print('PASS: client connected; server rejected invalid version, name and oversized message')
finally:
    process.terminate()
    process.wait(timeout=5)

with socket.socket() as listener:
    listener.bind(('127.0.0.1', 0))
    listener.listen()
    port = listener.getsockname()[1]
    def reject():
        with listener.accept()[0] as connection:
            connection.recv(256)
            connection.sendall(b'KIWI/2 OK\n')
    thread = threading.Thread(target=reject)
    thread.start()
    result = subprocess.run([str(client), '127.0.0.1', str(port)], capture_output=True, text=True, timeout=10)
    thread.join(timeout=5)
    assert result.returncode != 0 and 'Invalid server response' in result.stderr, (result.stdout, result.stderr)
    print('PASS: client rejected invalid server response')
