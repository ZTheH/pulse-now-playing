using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace Pulse;

/// <summary>
/// The only piece of UI that is always present: a tray icon with a short menu.
/// Kept deliberately small - everything else is driven by config.json.
/// </summary>
public sealed class TrayController : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _startupItem;

    public event Action? TestRequested;
    public event Action? ReloadRequested;
    public event Action? QuitRequested;

    public TrayController()
    {
        var menu = new ContextMenuStrip { ShowImageMargin = false };

        var testItem = new ToolStripMenuItem("Show overlay now");
        testItem.Click += (_, _) => TestRequested?.Invoke();

        var reloadItem = new ToolStripMenuItem("Reload config.json");
        reloadItem.Click += (_, _) => ReloadRequested?.Invoke();

        var openItem = new ToolStripMenuItem("Edit config.json");
        openItem.Click += (_, _) => OpenConfig();

        _startupItem = new ToolStripMenuItem("Start with Windows")
        {
            CheckOnClick = true,
            Checked = StartupRegistration.IsEnabled
        };
        _startupItem.Click += (_, _) =>
        {
            if (!StartupRegistration.TrySetEnabled(_startupItem.Checked))
            {
                _startupItem.Checked = StartupRegistration.IsEnabled;
                ShowBalloon("Could not change the startup setting.");
            }
        };

        var quitItem = new ToolStripMenuItem("Quit Pulse");
        quitItem.Click += (_, _) => QuitRequested?.Invoke();

        menu.Items.Add(testItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(reloadItem);
        menu.Items.Add(openItem);
        menu.Items.Add(_startupItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(quitItem);

        _icon = new NotifyIcon
        {
            Icon = LoadIcon(),
            Text = "Pulse - now playing overlay",
            Visible = true,
            ContextMenuStrip = menu
        };

        _icon.DoubleClick += (_, _) => TestRequested?.Invoke();
    }

    public void ShowBalloon(string message)
    {
        try
        {
            _icon.BalloonTipTitle = "Pulse";
            _icon.BalloonTipText = message;
            _icon.ShowBalloonTip(3000);
        }
        catch { }
    }

    private static void OpenConfig()
    {
        try
        {
            if (!File.Exists(AppConfig.FilePath)) return;

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = AppConfig.FilePath,
                UseShellExecute = true
            });
        }
        catch { }
    }

    private static Icon LoadIcon()
    {
        try
        {
            var path = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                var extracted = Icon.ExtractAssociatedIcon(path);
                if (extracted != null) return extracted;
            }
        }
        catch { }

        return SystemIcons.Application;
    }

    public void Dispose()
    {
        try
        {
            _icon.Visible = false;
            _icon.Dispose();
        }
        catch { }
    }
}
