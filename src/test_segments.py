"""Segmented recording: fragments follow the settings grid and keep continuous PTS."""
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

    cache.write_text('KIWI/1 SETTINGS 1 1 2000000 5 1\n', encoding='ascii')
    missing = run(3)
    assert missing.returncode != 0 and 'ffmpeg.exe is missing' in missing.stderr
    shutil.copy2(ffmpeg, tools / 'ffmpeg.exe')
    cache.write_text('KIWI/1 SETTINGS 2 1 2000000 5 0\n', encoding='ascii')
    disabled = run(3)
    assert disabled.returncode != 0 and 'Recording disabled' in disabled.stderr

    cache.write_text('KIWI/1 SETTINGS 3 1 2000000 5 1\n', encoding='ascii')
    result = run(12)
    assert result.returncode == 0, (result.stdout, result.stderr)
    closed = [line.split()[1] for line in result.stdout.splitlines() if line.startswith('CLOSED ')]
    assert len(closed) >= 2 and len(closed) == len(set(closed)), result.stdout
    previous_last = None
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
        if previous_last is not None:
            assert abs(pts[0] - previous_last - 1) < .01, (previous_last, pts[0])
        previous_last = pts[-1]
        total += len(pts)
    assert 11 <= total <= 13, total
    print('PASS: %d fragments on the 5-second grid; PTS continuous across boundaries; %d frames' % (len(closed), total))
