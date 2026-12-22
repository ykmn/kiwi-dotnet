"""Server cleanup: date folders older than retention are removed, others untouched."""
import datetime
import os
import pathlib
import subprocess
import tempfile

root = pathlib.Path(__file__).resolve().parent
server = pathlib.Path(os.environ.get('KIWI_TEST_SERVER', str(root / 'server/bin/portable-upload/Kiwi.Server.exe')))

with tempfile.TemporaryDirectory(prefix='kiwi-cleanup-') as name:
    store = pathlib.Path(name)
    machine = store / 'PC1'
    kept_days = [datetime.date.today() - datetime.timedelta(days=n) for n in (0, 1)]
    removed_days = [datetime.date.today() - datetime.timedelta(days=n) for n in (2, 5)]
    for day in kept_days + removed_days:
        folder = machine / day.isoformat()
        folder.mkdir(parents=True)
        (folder / 'f.mkv').write_bytes(b'data')
    other = machine / 'not-a-date'
    other.mkdir()
    (other / 'keep.mkv').write_bytes(b'data')
    (machine / 'file.txt').write_bytes(b'data')
    stale_part = machine / (removed_days[0].isoformat()) / 'x.part'
    stale_part.write_bytes(b'data')
    os.utime(stale_part, (0, 0))
    fresh_part = machine / kept_days[0].isoformat() / 'y.part'
    fresh_part.write_bytes(b'data')

    result = subprocess.run([str(server), 'cleanup', '2', str(store)], capture_output=True, text=True, timeout=30)
    assert result.returncode == 0, (result.stdout, result.stderr)
    remaining = {p.name for p in machine.iterdir()}
    for day in kept_days:
        assert day.isoformat() in remaining, (day, remaining)
    for day in removed_days:
        assert day.isoformat() not in remaining, (day, remaining)
    assert 'not-a-date' in remaining and 'file.txt' in remaining, remaining
    assert not stale_part.exists() and fresh_part.exists()
    assert 'CLEANED 3' in result.stdout, result.stdout
    print('PASS: cleanup removed 2 old date folders, kept current, unknown and files')
