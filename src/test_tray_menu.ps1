$ErrorActionPreference = 'Stop'
$root = Join-Path $env:TEMP ('kiwi-tray-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
try {
    $test = Join-Path $root 'TrayMenuTest.cs'
    @'
using System;
using System.IO;
using System.Windows.Forms;
internal static class TrayMenuTest {
    [STAThread] private static int Main(string[] args) {
        string path = Path.Combine(args[0], "status.txt");
        bool exitInvoked = false;
        using (var menu = Tray.CreateMenu("1.00.001", delegate { exitInvoked = true; })) {
            if (menu.Items.Count != 6 || menu.Items[0].Text != "Киви Клиент 1.00.001" || menu.Items[0].Enabled || !(menu.Items[1] is ToolStripSeparator) || !(menu.Items[4] is ToolStripSeparator) || menu.Items[5].Text != "Выход") throw new Exception("Version heading, separators or exit action are incorrect");
            menu.Items[5].Enabled = true;
            ((ToolStripMenuItem)menu.Items[5]).PerformClick();
            if (!exitInvoked) throw new Exception("Exit action was not connected");
            Tray.RefreshMenu(path);
            if (menu.Items[2].Enabled || menu.Items[3].Enabled) throw new Exception("Unknown status enabled recording actions");
            File.WriteAllText(path, "recording_active: 0\n");
            Tray.RefreshMenu(path);
            if (!menu.Items[2].Enabled || menu.Items[3].Enabled) throw new Exception("Stopped recording actions are incorrect");
            File.WriteAllText(path, "recording_active: 1\n");
            Tray.RefreshMenu(path);
            if (menu.Items[2].Enabled || !menu.Items[3].Enabled) throw new Exception("Active recording actions are incorrect");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1));
            Tray.RefreshMenu(path);
            if (menu.Items[2].Enabled || menu.Items[3].Enabled) throw new Exception("Stale status enabled recording actions");
        }
        Console.WriteLine("PASS: tray version heading and recording action states");
        return 0;
    }
}
'@ | Set-Content -LiteralPath $test -Encoding UTF8
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $exe = Join-Path $root 'TrayMenuTest.exe'
    & $compiler /nologo /target:exe /main:TrayMenuTest /codepage:65001 /reference:System.Windows.Forms.dll /reference:System.Drawing.dll ("/out:" + $exe) $test (Join-Path $PSScriptRoot 'client\Tray.cs') (Join-Path $PSScriptRoot 'client\ClientLog.cs') (Join-Path $PSScriptRoot 'client\NetworkRetry.cs') (Join-Path $PSScriptRoot 'Settings.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Tray menu test compilation failed' }
    & $exe $root
    if ($LASTEXITCODE -ne 0) { throw 'Tray menu test failed' }
} finally { if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force } }
