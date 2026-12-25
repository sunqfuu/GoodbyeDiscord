using System;
using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;

namespace GoodbyeDiscord.Services
{
    public class NotificationService : IDisposable
    {
        private static NotificationService? _instance;
        public static NotificationService Instance => _instance ??= new NotificationService();

        private readonly NotifyIcon _notifyIcon;
        private readonly ContextMenuStrip _contextMenu;
        private EventHandler? _doubleClickHandler;
        private CancelEventHandler? _openingHandler;

        private NotificationService()
        {
            _notifyIcon = new NotifyIcon();
            _contextMenu = new ContextMenuStrip();
            _notifyIcon.ContextMenuStrip = _contextMenu;

            try
            {
                var executablePath = Environment.ProcessPath
                    ?? System.IO.Path.Combine(AppContext.BaseDirectory, "GoodbyeDiscord.exe");
                _notifyIcon.Icon = Icon.ExtractAssociatedIcon(executablePath);
            }
            catch
            {
                _notifyIcon.Icon = SystemIcons.Application;
            }
            _notifyIcon.Visible = true;
            _notifyIcon.Text = "Goodbye Discord";
        }

        public void EnsureVisible()
        {
            try { _notifyIcon.Visible = true; }
            catch { /* ignore */ }
        }

        public void SetDoubleClickAction(Action action)
        {
            if (_doubleClickHandler != null)
                _notifyIcon.DoubleClick -= _doubleClickHandler;
            _doubleClickHandler = (_, _) => action?.Invoke();
            _notifyIcon.DoubleClick += _doubleClickHandler;
        }

        /// <summary>Fills the tray menu. Labels are localization keys, read each time it opens.</summary>
        public void SetMenu(params (string Key, Action Action)[] items)
        {
            _contextMenu.Items.Clear();
            if (_openingHandler != null)
                _contextMenu.Opening -= _openingHandler;

            foreach (var (key, action) in items)
            {
                var item = new ToolStripMenuItem(LocalizationService.Instance[key]) { Tag = key };
                item.Click += (_, _) => action();
                _contextMenu.Items.Add(item);
            }

            _openingHandler = (_, _) =>
            {
                foreach (ToolStripItem item in _contextMenu.Items)
                {
                    if (item.Tag is string key)
                        item.Text = LocalizationService.Instance[key];
                }
            };
            _contextMenu.Opening += _openingHandler;
        }

        public void SetStatus(string text) => _notifyIcon.Text = text.Length > 63 ? text[..63] : text;

        public void ShowNotification(string title, string content, ToolTipIcon icon = ToolTipIcon.Info)
        {
            _notifyIcon.ShowBalloonTip(3000, title, content, icon);
        }

        public void Dispose()
        {
            if (_doubleClickHandler != null)
                _notifyIcon.DoubleClick -= _doubleClickHandler;
            if (_openingHandler != null)
                _contextMenu.Opening -= _openingHandler;
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _contextMenu.Dispose();
        }
    }
}
