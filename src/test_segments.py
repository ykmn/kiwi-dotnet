"""Segmented recording: fragments follow the settings grid and remain seekable."""
import json
import os
import pathlib
import shutil
import subprocess
import tempfile

root = pathlib.Path(__file__).resolve().parent
ffmpeg = pathlib.Path(os.environ.get('KIWI_TEST_FFMPEG', str(root / 'client' / 'tools' / 'ffmpeg.exe'))).resolve()
ffprobe = ffmpeg.with_name('ffprobe.exe')

with tempfile.TemporaryDirectory(prefix='kiwi-segments-') as name:
    app = pathlib.Path(name)
    client = app / 'Kiwi.Client.exe'
    shutil.copy2(root / 'client' / 'Kiwi.Client.exe', client)
    tools = app / 'tools'
    tools.mkdir()
    cache = app / 'settings.txt'

    def run(seconds):
        return subprocess.run([str(client), 'record-synthetic-segments', str(seconds)], capture_output=True, text=True, timeout=120)

    cache.write_text('KIWI/1 SETTINGS 00000000-0000-0000-0000-000000000001 1 2000000 5 1\n', encoding='ascii')
    missing = run(3)
    assert missing.returncode != 0 and 'ffmpeg.exe is missing' in missing.stderr
    shutil.copy2(ffmpeg, tools / 'ffmpeg.exe')
    cache.write_text('KIWI/1 SETTINGS 00000000-0000-0000-0000-000000000002 1 2000000 5 0\n', encoding='ascii')
    disabled = run(3)
    assert disabled.returncode != 0 and 'Recording disabled' in disabled.stderr

    cache.write_text('KIWI/1 SETTINGS 00000000-0000-0000-0000-000000000003 1 2000000 5 1\n', encoding='ascii')
    result = run(12)
    assert result.returncode == 0, (result.stdout, result.stderr)
    closed = [line.split()[1] for line in result.stdout.splitlines() if line.startswith('CLOSED ')]
    assert len(closed) >= 2 and len(closed) == len(set(closed)), result.stdout
    total = 0
    for path in closed:
        output = pathlib.Path(path)
        assert output.parent == app / 'buffer' and output.is_file()
        subprocess.run([str(ffmpeg), '-v', 'error', '-xerror', '-i', str(output), '-f', 'null', '-'], check=True)
        probe = subprocess.run([str(ffprobe), '-v', 'error', '-select_streams', 'v:0', '-show_entries',
                                'frame=best_effort_timestamp_time', '-of', 'json', str(output)],
                               capture_output=True, text=True, check=True)
        pts = [float(f['best_effort_timestamp_time']) for f in json.loads(probe.stdout)['frames']]
        assert pts and all(abs(b - a - 1) < .01 for a, b in zip(pts, pts[1:])), pts
        metadata = subprocess.run([str(ffprobe), '-v', 'error', '-show_entries', 'format=duration',
                                   '-of', 'default=noprint_wrappers=1:nokey=1', str(output)],
                                  capture_output=True, text=True, check=True)
        assert float(metadata.stdout.strip()) > 0, metadata.stdout
        seek = subprocess.run([str(ffmpeg), '-v', 'error', '-xerror', '-ss', '1', '-i', str(output),
                               '-frames:v', '1', '-f', 'framemd5', '-'],
                              capture_output=True, text=True, check=True)
        assert any(line and not line.startswith('#') for line in seek.stdout.splitlines()), seek.stdout
        assert pts[0] < 3, pts
        total += len(pts)
    assert 11 <= total <= 13, total
    print('PASS: %d seekable fragments on the 5-second grid; %d frames' % (len(closed), total))
