using System.IO;
using System.Reflection;

namespace Owlwatch.Desktop.Services;

public sealed class TrayService : IDisposable
{
    private readonly System.Windows.Forms.NotifyIcon _notifyIcon;
    private readonly System.Windows.Forms.ContextMenuStrip _menu;
    private readonly System.Drawing.Icon? _ownedIcon;
    private bool _disposed;

    public event Action? ShowRequested;
    public event Action? StopBroadcastRequested;
    public event Action? ExitRequested;

    public TrayService()
    {
        _menu = new System.Windows.Forms.ContextMenuStrip();

        var itemShow = new System.Windows.Forms.ToolStripMenuItem("Göster / Gizle");
        itemShow.Click += (_, _) => ShowRequested?.Invoke();

        var itemStop = new System.Windows.Forms.ToolStripMenuItem("Yayını Durdur");
        itemStop.Click += (_, _) => StopBroadcastRequested?.Invoke();

        var itemExit = new System.Windows.Forms.ToolStripMenuItem("Çıkış");
        itemExit.Click += (_, _) => ExitRequested?.Invoke();

        _menu.Items.Add(itemShow);
        _menu.Items.Add(itemStop);
        _menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        _menu.Items.Add(itemExit);

        _ownedIcon = LoadEmbeddedIcon();
        _notifyIcon = new System.Windows.Forms.NotifyIcon
        {
            Icon = _ownedIcon ?? System.Drawing.SystemIcons.Application,
            Text = "Owlwatch Desktop",
            ContextMenuStrip = _menu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => ShowRequested?.Invoke();
    }

    public void ShowBalloon(string title, string message)
    {
        if (_disposed) return;
        try
        {
            _notifyIcon.BalloonTipTitle = title;
            _notifyIcon.BalloonTipText = message;
            _notifyIcon.ShowBalloonTip(2500);
        }
        catch
        {
            // Ignore balloon failures on restricted shells.
        }
    }

    private static System.Drawing.Icon? LoadEmbeddedIcon()
    {
        try
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            using Stream? stream = asm.GetManifestResourceStream("Assets/owlwatch.ico");
            if (stream is not null)
            {
                return new System.Drawing.Icon(stream);
            }

            string diskPath = Path.Combine(AppContext.BaseDirectory, "Assets", "owlwatch.ico");
            if (File.Exists(diskPath))
            {
                return new System.Drawing.Icon(diskPath);
            }
        }
        catch
        {
            // Fall back to default system icon.
        }
        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _ownedIcon?.Dispose();
    }
}
