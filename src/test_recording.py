import json
import os
import pathlib
import shutil
import subprocess
import tempfile

root = pathlib.Path(__file__).resolve().parent
ffmpeg = pathlib.Path(os.environ.get('KIWI_TEST_FFMPEG', str(root / 'client' / 'tools' / 'ffmpeg.exe'))).resolve()
ffprobe = ffmpeg.with_name('ffprobe.exe')
assert ffmpeg.is_file() and ffprobe.is_file(), 'Expected ffmpeg.exe and ffprobe.exe together in client/tools'

with tempfile.TemporaryDirectory(prefix='kiwi-record-') as name:
    app = pathlib.Path(name)
    client = app / 'Kiwi.Client.exe'
    shutil.copy2(root / 'client' / 'Kiwi.Client.exe', client)
    tools = app / 'tools'
    tools.mkdir()
    cache = app / 'settings.txt'
    def run(seconds):
        return subprocess.run([str(client), 'record-synthetic', str(seconds)], capture_output=True, text=True, timeout=60)
    cache.write_text('KIWI/1 SETTINGS 1 1 2000000 600 1\n', encoding='ascii')
    missing = run(3)
    assert missing.returncode != 0 and 'ffmpeg.exe is missing' in missing.stderr
    assert not (app / 'buffer').exists()
    shutil.copy2(ffmpeg, tools / 'ffmpeg.exe')
    cache.write_text('KIWI/1 SETTINGS 2 1 2000000 600 0\n', encoding='ascii')
    disabled = run(3)
    assert disabled.returncode != 0 and 'Recording disabled' in disabled.stderr
    assert not (app / 'buffer').exists()
    for generation, fps, duration, expected, step in [(3, '1', 4, 4, 1), (4, '0.2', 11, 3, 5)]:
        cache.write_text('KIWI/1 SETTINGS %d %s 2000000 600 1\n' % (generation, fps), encoding='ascii')
        result = run(duration)
        assert result.returncode == 0 and result.stdout.startswith('RECORDED '), (result.stdout, result.stderr)
        output = pathlib.Path(result.stdout.strip()[len('RECORDED '):])
        assert output.parent == app / 'buffer' and output.is_file()
        subprocess.run([str(ffmpeg), '-v', 'error', '-xerror', '-i', str(output), '-f', 'null', '-'], check=True)
        probe = subprocess.run([str(ffprobe), '-v', 'error', '-select_streams', 'v:0', '-show_entries',
                                'stream=codec_name:frame=best_effort_timestamp_time', '-of', 'json', str(output)],
                               capture_output=True, text=True, check=True)
        data = json.loads(probe.stdout)
        pts = [float(frame['best_effort_timestamp_time']) for frame in data['frames']]
        assert data['streams'][0]['codec_name'] == 'h264' and len(pts) == expected, data
        assert all(abs(b - a - step) < .01 for a, b in zip(pts, pts[1:])), pts
    print('PASS: local FFmpeg recorded H.264 at 1 and 0.2 fps; frames and timestamps verified')
    print('PASS: missing local FFmpeg and disabled recording rejected')
