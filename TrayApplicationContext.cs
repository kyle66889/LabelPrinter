namespace LabelPrinter;

public sealed class TrayApplicationContext : ApplicationContext
{
    private readonly NotifyIcon _trayIcon;
    private readonly PrintHostService _host = new();
    private AppConfig _config;
    private SettingsForm? _settingsForm;

    public TrayApplicationContext()
    {
        _config = AppConfig.Load();

        _host.LogMessage += OnLogMessage;
        _host.Start(_config);
        TryApplyStartup(_config.RunAtStartup);

        _trayIcon = new NotifyIcon
        {
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application,
            Text = "Label Printer Service",
            Visible = true,
            ContextMenuStrip = BuildMenu()
        };
        _trayIcon.DoubleClick += (_, _) => ShowSettings();

        UpdateTrayText();
        // CainiaoAutoOffReason is only set on the start that decided the default, so this shows once.
        if (_config.CainiaoAutoOffReason is { } cainiao)
            _trayIcon.ShowBalloonTip(10000, L.T("tray.balloon.title"), L.F("tray.balloon.mofangOffCainiao", cainiao), ToolTipIcon.Warning);
        else
            _trayIcon.ShowBalloonTip(
                3000,
                L.T("tray.balloon.title"),
                L.T("tray.balloon.started"),
                ToolTipIcon.Info);

        L.LanguageChanged += () =>
        {
            _trayIcon.ContextMenuStrip = BuildMenu();
            UpdateTrayText();
        };

        var timer = new System.Windows.Forms.Timer { Interval = 2000 };
        timer.Tick += (_, _) =>
        {
            UpdateTrayText();
            ShowPendingFailureBalloon();
        };
        timer.Start();
    }

    private ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add(L.T("tray.menu.settings"), null, (_, _) => ShowSettings());
        menu.Items.Add(L.T("tray.menu.reconnect"), null, (_, _) => Reconnect());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(L.T("tray.menu.exit"), null, (_, _) => ExitThread());
        return menu;
    }

    private void ShowSettings()
    {
        if (_settingsForm == null || _settingsForm.IsDisposed)
        {
            _settingsForm = new SettingsForm(_config, _host);
            _settingsForm.ConfigSaved += OnConfigSaved;
            _settingsForm.FormClosed += (_, _) => _settingsForm = null;
        }

        _settingsForm.Show();
        _settingsForm.BringToFront();
        _settingsForm.WindowState = FormWindowState.Normal;
        _settingsForm.Activate();
    }

    private void OnConfigSaved(AppConfig config)
    {
        try
        {
            _config = config;
            config.Save();
            TryApplyStartup(config.RunAtStartup);
            _host.Restart(_config);
            UpdateTrayText();
        }
        catch (Exception ex)
        {
            // Saving / re-listening failed (disk, port permissions, etc.). Report it
            // instead of letting the exception tear the process down.
            OnLogMessage($"Apply settings failed: {ex.Message}");
            MessageBox.Show(ex.Message, L.T("tray.balloon.title"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // Writing the HKCU Run key can fail (policy, locked hive). Startup registration is a
    // convenience, never a reason to crash — log and carry on.
    private void TryApplyStartup(bool enabled)
    {
        try
        {
            StartupRegistration.Apply(enabled);
        }
        catch (Exception ex)
        {
            OnLogMessage($"Startup registration failed: {ex.Message}");
        }
    }

    private void Reconnect()
    {
        _host.Restart(_config);
        _trayIcon.ShowBalloonTip(2000, L.T("tray.text"), L.T("tray.balloon.reconnected"), ToolTipIcon.Info);
    }

    // 魔方 closes its socket before a print finishes and never sees the result, so a failed
    // label would go unnoticed. Log lines arrive on worker threads; the UI timer shows the balloon.
    private int _pendingMofangFailures;

    private void OnLogMessage(string message)
    {
        FileLog.Write(message);
        if (message.StartsWith("魔方 FAIL", StringComparison.Ordinal))
            Interlocked.Increment(ref _pendingMofangFailures);
    }

    // At most one balloon per 30 s: a failure burst (e.g. network down mid-batch) shows one
    // balloon with the running count instead of one every timer tick.
    private static readonly TimeSpan BalloonInterval = TimeSpan.FromSeconds(30);
    private DateTime _lastFailureBalloon = DateTime.MinValue;

    private void ShowPendingFailureBalloon()
    {
        if (Volatile.Read(ref _pendingMofangFailures) == 0 || DateTime.UtcNow - _lastFailureBalloon < BalloonInterval)
            return;

        var count = Interlocked.Exchange(ref _pendingMofangFailures, 0);
        if (count == 0)
            return;
        _lastFailureBalloon = DateTime.UtcNow;
        _trayIcon.ShowBalloonTip(5000, L.T("tray.balloon.title"), L.F("tray.balloon.mofangFailed", count), ToolTipIcon.Warning);
    }

    private void UpdateTrayText()
    {
        var mofang = _host.CainiaoState switch
        {
            CainiaoServiceState.Listening => L.T("tray.mofang.on"),
            CainiaoServiceState.PortBusy => L.T("tray.mofang.busy"),
            CainiaoServiceState.Failed => L.T("tray.mofang.failed"),
            _ => L.T("tray.mofang.off")
        };
        // NotifyIcon.Text is limited to 127 characters.
        var text = $"{L.T("tray.text")} | {L.T("tray.mofang")}:{mofang}";
        _trayIcon.Text = text.Length <= 127 ? text : text[..127];
    }

    protected override void ExitThreadCore()
    {
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        _host.Dispose();
        base.ExitThreadCore();
    }
}
