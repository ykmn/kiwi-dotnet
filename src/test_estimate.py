"""Planner: server estimates storage bytes and fragment count from client settings."""
import os
import pathlib
import subprocess
import tempfile

root = pathlib.Path(__file__).resolve().parent
server = pathlib.Path(os.environ.get('KIWI_TEST_SERVER', str(root / 'server/bin/portable-upload/Kiwi.Server.exe')))

with tempfile.TemporaryDirectory(prefix='kiwi-estimate-') as name:
    settings = pathlib.Path(name)
    (settings / 'PC1.txt').write_text('KIWI/1 SETTINGS 1 1 2000000 10 1\n', encoding='ascii')
    (settings / 'PC2.txt').write_text('KIWI/1 SETTINGS 2 1 4000000 600 1\n', encoding='ascii')
    (settings / 'broken.txt').write_text('garbage\n', encoding='ascii')
    result = subprocess.run([str(server), 'estimate', '7', str(settings)], capture_output=True, text=True, timeout=30)
    assert result.returncode == 0, (result.stdout, result.stderr)
    lines = result.stdout.splitlines()
    total = [l for l in lines if l.startswith('TOTAL ')][0]
    fields = dict(item.split('=') for item in total.split()[1:])
    assert fields['machines'] == '2' and fields['days'] == '7', total
    assert fields['bytes'] == str((2000000 + 4000000) * 86400 * 7 // 8), total
    expected_fragments = (86400 // 10 + 86400 // 600) * 7
    assert fields['fragments'] == str(expected_fragments), total
    assert any(l.startswith('MACHINE PC1 ') for l in lines), result.stdout
    assert not any('broken' in l for l in lines), result.stdout
    print('PASS: estimate sums bitrates across machines, skips broken settings')
