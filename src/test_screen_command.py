"""Check screen-capture arguments without capturing a real desktop."""
import os
import pathlib
import shutil
import subprocess
import tempfile

root = pathlib.Path(__file__).resolve().parent
compiler = pathlib.Path(os.environ['WINDIR']) / 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
with tempfile.TemporaryDirectory(prefix='kiwi-screen-command-') as name:
    app = pathlib.Path(name)
    client = app / 'Kiwi.Client.exe'
    shutil.copy2(pathlib.Path(os.environ.get('KIWI_TEST_CLIENT', root / 'client/Kiwi.Client.exe')), client)
    tools = app / 'tools'
    tools.mkdir()
    source = app / 'fake.cs'
    source.write_text('using System.IO; class Fake { static void Main(string[] a) { File.WriteAllLines("arguments.txt", a); } }', encoding='ascii')
    subprocess.run([str(compiler), '/nologo', '/target:exe', '/out:' + str(tools / 'ffmpeg.exe'), str(source)], check=True)
    config = app / 'settings.txt'
    for fps in ('1', '0.2'):
        config.write_text('KIWI/1 SETTINGS 1 %s 2000000 600 1\n' % fps, encoding='ascii')
        result = subprocess.run([str(client), 'record-screen', '10'], capture_output=True, text=True, timeout=10)
        assert result.returncode == 0, (result.stdout, result.stderr)
        args = (tools / 'arguments.txt').read_text().splitlines()
        def argument(option):
            return args[args.index(option) + 1]
        assert argument('-f') == 'gdigrab' and argument('-i') == 'desktop'
        assert argument('-draw_mouse') == '1' and argument('-maxrate') == '2000000'
        assert argument('-framerate') == ('5' if fps == '0.2' else '1')
        assert argument('-frames:v') == ('2' if fps == '0.2' else '10')
        assert ('-vf' in args) == (fps == '0.2')
        if fps == '0.2':
            assert argument('-vf') == 'fps=0.2:round=up'
        assert pathlib.Path(args[-1]).parent == app / 'buffer' and pathlib.Path(args[-1]).name.startswith('screen-')
    config.write_text('KIWI/1 SETTINGS 2 0.2 2000000 600 1 50\n', encoding='ascii')
    result = subprocess.run([str(client), 'record-screen', '10'], capture_output=True, text=True, timeout=10)
    assert result.returncode == 0, (result.stdout, result.stderr)
    args = (tools / 'arguments.txt').read_text().splitlines()
    assert args[args.index('-vf') + 1] == r'fps=0.2:round=up,scale=w=max(2\,trunc(iw*50/200)*2):h=max(2\,trunc(ih*50/200)*2)'
    config.write_text('KIWI/1 SETTINGS 2 1 2000000 600 0\n', encoding='ascii')
    result = subprocess.run([str(client), 'record-screen', '10'], capture_output=True, text=True, timeout=10)
    assert result.returncode != 0 and 'Recording disabled' in result.stderr
    print('PASS: screen arguments at 1 and 0.2 fps; disabled recording rejected; no desktop captured')
