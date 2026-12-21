import os
import pathlib
import socket
import subprocess
import tempfile
import time

root = pathlib.Path(__file__).resolve().parent
client = root / 'client' / 'Kiwi.Client.exe'
server = pathlib.Path(os.environ.get('KIWI_TEST_SERVER', str(root / 'server' / 'bin' / 'portable' / 'Kiwi.Server.exe')))

with tempfile.TemporaryDirectory(prefix='kiwi-settings-') as name:
    folder = pathlib.Path(name)
    settings = folder / 'server'
    settings.mkdir()
    cache = folder / 'client' / 'settings.txt'
    source = settings / (os.environ['COMPUTERNAME'] + '.txt')
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0))
        port = sock.getsockname()[1]
    process = subprocess.Popen([str(server), '127.0.0.1', str(port), str(settings)],
                               stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    def run():
        return subprocess.run([str(client), 'sync', '127.0.0.1', str(port), str(cache)],
                              capture_output=True, text=True, timeout=10)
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
        assert run().returncode != 0 and not cache.exists()
        first = 'KIWI/1 SETTINGS 1 1 2000000 600 1'
        source.write_text(first + '\n', encoding='ascii')
        result = run()
        assert result.returncode == 0 and result.stdout.strip() == 'SYNCED ' + first, (result.stdout, result.stderr)
        assert cache.read_text().strip() == first
        for bad in ('KIWI/1 SETTINGS 2 21 2000000 600 1',
                    'KIWI/1 SETTINGS 0 1 2000000 600 1',
                    'KIWI/1 SETTINGS 1 2 2000000 600 1'):
            source.write_text(bad + '\n', encoding='ascii')
            result = run()
            assert result.returncode == 0 and result.stdout.strip() == 'CACHED ' + first, (result.stdout, result.stderr)
            assert cache.read_text().strip() == first
        second = 'KIWI/1 SETTINGS 2 0.2 500000 300 0'
        source.write_text(second + '\n', encoding='ascii')
        result = run()
        assert result.returncode == 0 and result.stdout.strip() == 'SYNCED ' + second, (result.stdout, result.stderr)
        assert cache.read_text().strip() == second
        assert not list(cache.parent.glob('*.tmp'))
        print('PASS: initial and updated settings; invalid, stale and conflicting versions rejected')
    finally:
        process.terminate()
        process.wait(timeout=5)
    result = run()
    assert result.returncode == 0 and result.stdout.strip() == 'CACHED ' + second, (result.stdout, result.stderr)
    cache.write_text('broken', encoding='ascii')
    assert run().returncode != 0
    print('PASS: offline cache used; corrupt cache rejected')
