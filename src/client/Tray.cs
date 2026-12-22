using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Forms;

internal static class Tray
{
    private static NotifyIcon icon;
    private static string dataDirectory;
    private static ToolStripMenuItem startRecording;
    private static ToolStripMenuItem stopRecording;
    private static ToolStripMenuItem exitClient;
    private static bool? pendingRecording;
    private static DateTime pendingUntil;

    internal static ContextMenuStrip CreateMenu(string version, EventHandler exitHandler)
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem("Киви Клиент " + version) { Enabled = false });
        menu.Items.Add(new ToolStripSeparator());
        startRecording = new ToolStripMenuItem("Старт записи", null, delegate { SetRecording(true); }) { Enabled = false };
        stopRecording = new ToolStripMenuItem("Стоп записи", null, delegate { SetRecording(false); }) { Enabled = false };
        menu.Items.Add(startRecording);
        menu.Items.Add(stopRecording);
        menu.Items.Add(new ToolStripSeparator());
        exitClient = new ToolStripMenuItem("Выход", null, exitHandler) { Enabled = false };
        menu.Items.Add(exitClient);
        return menu;
    }

    internal static void RefreshMenu(string statusPath)
    {
        if (startRecording == null || stopRecording == null) return;
        startRecording.Enabled = stopRecording.Enabled = false;
        try
        {
            var file = new FileInfo(statusPath);
            if (!file.Exists || file.Length > 4096 || (DateTime.UtcNow - file.LastWriteTimeUtc).TotalSeconds > 15 || (file.LastWriteTimeUtc - DateTime.UtcNow).TotalSeconds > 5) return;
            string value = null;
            foreach (string line in File.ReadAllLines(statusPath))
                if (line.StartsWith("recording_active: ", StringComparison.Ordinal)) { value = line.Substring("recording_active: ".Length).Trim(); break; }
            if (value != "0" && value != "1") return;
            bool active = value == "1";
            if (pendingRecording.HasValue && (pendingRecording.Value == active || DateTime.UtcNow >= pendingUntil)) pendingRecording = null;
            bool effective = pendingRecording.HasValue ? pendingRecording.Value : active;
            startRecording.Enabled = !effective;
            stopRecording.Enabled = effective;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            dataDirectory = Environment.GetEnvironmentVariable("KIWI_DATA_DIR");
            if (String.IsNullOrEmpty(dataDirectory)) dataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kiwi");
            ClientLog.Initialize(dataDirectory);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e) { ClientLog.Write("Ошибка интерфейса клиента: " + e.Exception); };
            AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e) { ClientLog.Write("Необработанная ошибка клиента: " + e.ExceptionObject); };
            ClientLog.Write("Запуск клиента в трее");
            int result = Run(args);
            ClientLog.Write("Завершение клиента в трее, код " + result);
            return result;
        }
        catch (Exception ex) { ClientLog.Write("Ошибка запуска клиента в трее: " + ex); return 1; }
    }

    private static int Run(string[] args)
    {
        int port;
        if (args.Length != 2 || !System.Text.RegularExpressions.Regex.IsMatch(args[0], @"^[A-Za-z0-9][A-Za-z0-9._-]{0,252}$") || !Int32.TryParse(args[1], out port) || port < 1 || port > 65535) { ClientLog.Write("Неверные параметры сервера при запуске клиента."); return 2; }
        bool created;
        using (var mutex = new Mutex(true, @"Local\KiwiTray", out created))
        {
            if (!created) { ClientLog.Write("Клиент уже запущен в этой сессии."); return 1; }
            Directory.CreateDirectory(dataDirectory);
            Environment.SetEnvironmentVariable("KIWI_DATA_DIR", dataDirectory);
            Application.EnableVisualStyles();
            icon = new NotifyIcon();
            icon.Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            object[] version = System.Reflection.Assembly.GetExecutingAssembly().GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false);
            string versionValue = version.Length == 0 ? "—" : ((System.Reflection.AssemblyInformationalVersionAttribute)version[0]).InformationalVersion;
            string versionText = " " + versionValue;
            var context = new ApplicationContext();
            Process agent = null;
            bool exiting = false;
            DateTime exitDeadline = DateTime.MinValue;
            var menu = CreateMenu(versionValue, delegate
            {
                if (exiting || agent == null) return;
                try
                {
                    if (agent.HasExited) { context.ExitThread(); return; }
                    using (var signal = EventWaitHandle.OpenExisting(@"Global\KiwiAgentStop-" + agent.SessionId)) signal.Set();
                    ClientLog.Write("Запрошен выход из клиента; запись экрана останавливается.");
                    exiting = true;
                    exitDeadline = DateTime.UtcNow.AddSeconds(90);
                    exitClient.Enabled = startRecording.Enabled = stopRecording.Enabled = false;
                    icon.Text = "Kiwi" + versionText + ": остановка";
                }
                catch (Exception ex) { ClientLog.Write("Не удалось штатно остановить клиент: " + ex); }
            });
            menu.Opening += delegate { if (!exiting) RefreshMenu(Path.Combine(dataDirectory, "status.txt")); };
            icon.Text = "Kiwi" + versionText + ": запуск клиента";
            icon.ContextMenuStrip = menu;
            icon.Visible = true;
            var timer = new System.Windows.Forms.Timer();
            int starting = 1;
            string error = null;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    string client = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Kiwi.Client.exe");
                    string arguments = args[0] + " " + port.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    using (var sync = Process.Start(new ProcessStartInfo(client, "sync " + arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, StandardErrorEncoding = System.Text.Encoding.UTF8 }))
                    {
                        var diagnostic = sync.StandardError.ReadToEndAsync();
                        if (!sync.WaitForExit(20000))
                        {
                            try { sync.Kill(); sync.WaitForExit(); } catch (InvalidOperationException) { }
                            throw new IOException("Не удалось получить настройки: истекло время ожидания.");
                        }
                        if (sync.ExitCode != 0)
                        {
                            string detail = diagnostic.Result.Trim();
                            if (detail.Contains("Invalid server settings"))
                                detail = "Сервер не вернул настройки этого компьютера. Проверьте имя и папку настроек сервера.";
                            if (detail.Length > 1200) detail = detail.Substring(0, 1200);
                            throw new IOException("Не удалось получить настройки с " + args[0] + ":" + port + ". Проверьте запуск сервера, соединение и имя компьютера.\n" + detail);
                        }
                    }
                    agent = Process.Start(new ProcessStartInfo(client, "agent " + arguments + " screen") { UseShellExecute = false, CreateNoWindow = true });
                    if (agent == null) throw new IOException("Не удалось запустить клиент.");
                }
                catch (Exception ex) { error = ex.Message; ClientLog.Write("Ошибка запуска клиента: " + ex); }
                finally { Volatile.Write(ref starting, 0); }
            });
            timer.Interval = 1000;
            timer.Tick += delegate
            {
                if (Volatile.Read(ref starting) != 0) return;
                if (error != null)
                {
                    timer.Stop();
                    context.ExitThread();
                }
                else if (agent == null || agent.HasExited)
                {
                    timer.Stop();
                    if (agent != null && agent.ExitCode != 0)
                        ClientLog.Write("Клиент завершился с ошибкой, код " + agent.ExitCode + ". Проверьте соединение и настройки на сервере.");
                    context.ExitThread();
                }
                else if (exiting)
                {
                    if (DateTime.UtcNow >= exitDeadline)
                    {
                        exitDeadline = DateTime.MaxValue;
                        ClientLog.Write("Клиент ещё завершает запись или передачу; ожидание продолжается.");
                    }
                }
                else { exitClient.Enabled = true; icon.Text = "Kiwi" + versionText + ": клиент запущен"; RefreshMenu(Path.Combine(dataDirectory, "status.txt")); }
            };
            timer.Start();
            Application.Run(context);
            timer.Dispose();
            icon.Visible = false;
            icon.Dispose();
            menu.Dispose();
            if (agent != null) agent.Dispose();
            return error == null ? 0 : 1;
        }
    }

    private static void SetRecording(bool enabled)
    {
        try
        {
            string settingsPath = Path.Combine(dataDirectory, "settings.txt");
            Settings settings;
            if (!File.Exists(settingsPath) || !Settings.TryParse(File.ReadAllText(settingsPath).TrimEnd('\r', '\n'), out settings))
                throw new IOException("Настройки ещё не получены от сервера.");
            string path = Path.Combine(dataDirectory, "recording-override.txt");
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, settings.Generation.ToString(System.Globalization.CultureInfo.InvariantCulture) + (enabled ? " 1" : " 0"));
                if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            pendingRecording = enabled;
            pendingUntil = DateTime.UtcNow.AddSeconds(45);
            RefreshMenu(Path.Combine(dataDirectory, "status.txt"));
            ClientLog.Write(enabled ? "Запрошен запуск записи из трея." : "Запрошена остановка записи из трея.");
        }
        catch (Exception ex) { ClientLog.Write("Не удалось изменить состояние записи: " + ex); }
    }
}
