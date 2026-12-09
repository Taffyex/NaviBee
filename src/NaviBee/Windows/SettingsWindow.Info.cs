using System;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace MusicBeePlugin
{
    public partial class SettingsWindow
    {
        private void ShowInfoDialog()
        {
            using (var dlg = CreateInfoDialog())
                dlg.ShowDialog(this);
        }

        public Form CreateInfoDialog()
        {
            var dlgFont = new Font("Segoe UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            var dlg = new Form
            {
                Text = "NaviBee — Plugin Info & Diagnostics",
                AutoScaleMode = AutoScaleMode.Font,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                MaximizeBox = false,
                MinimizeBox = false,
                ShowIcon = false,
                Font = dlgFont,
                ClientSize = new Size(480, 336)
            };
            dlg.Disposed += (s, e) => dlgFont.Dispose();

            string serverUrl = FriendlyErrors.NormalizeServerUrl(_txtServerUrl?.Text ?? _settings?.ServerUrl ?? "");
            if (string.IsNullOrWhiteSpace(serverUrl))
                serverUrl = "(not configured)";

            bool portableMode = _chkPortablePassword != null ? _chkPortablePassword.Checked : (_settings?.PortablePasswordMode ?? false);
            string protectionMode = portableMode
                ? "Portable (AES-256-CBC + HMAC-SHA256)"
                : "Windows DPAPI (per-PC / per-user)";

            string connState;
            if (Plugin.IsConnectionReady)
                connState = "Connected";
            else if (_settings != null && _settings.IsPasswordUnreadableOnThisMachine())
                connState = "Password unreadable on this PC";
            else if (_settings != null && !_settings.HasValidCredentials())
                connState = "Not logged in";
            else
                connState = "Offline / Disconnected";

            int catalogTracks = NavidromeCatalog.Instance.SongCount;
            int linkedTracks = LocalLibraryLinker.Instance.LinkCount;
            int pendingSync = PendingSyncQueue.Instance.PendingCount;
            string settingsPath = Plugin.CurrentSettingsFilePath ?? "(unknown)";
            string cacheDir = !string.IsNullOrWhiteSpace(Plugin.CurrentCacheRoot)
                ? Path.Combine(Plugin.CurrentCacheRoot, "NavidromeCache")
                : "(unknown)";

            var sb = new StringBuilder();
            sb.AppendLine("NaviBee — Navidrome Storage & Sync for MusicBee");
            sb.AppendLine("Version: 1.2.3");
            sb.AppendLine("Author: TaffyEx");
            sb.AppendLine("Target: Navidrome / Subsonic");
            sb.AppendLine();
            sb.AppendLine($"Connection: {connState}");
            sb.AppendLine($"Server URL: {serverUrl}");
            sb.AppendLine($"Password Protection: {protectionMode}");
            sb.AppendLine($"Catalog Tracks: {catalogTracks:N0}");
            sb.AppendLine($"Linked Local Tracks: {linkedTracks:N0}");
            sb.AppendLine($"Pending Offline Sync: {pendingSync:N0}");
            sb.AppendLine();
            sb.AppendLine($"Settings File: {settingsPath}");
            sb.AppendLine($"Cache Folder: {cacheDir}");
            string diagText = sb.ToString();

            var txtInfo = new TextBox
            {
                Location = new Point(14, 14),
                Size = new Size(452, 268),
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                WordWrap = true,
                BackColor = SystemColors.Window,
                TabStop = false,
                Text = diagText
            };
            dlg.Controls.Add(txtInfo);

            Timer copyFeedbackTimer = null;
            dlg.Disposed += (s, e) => copyFeedbackTimer?.Dispose();

            var btnCopy = new Button
            {
                Text = "Copy Info",
                Location = new Point(14, 294),
                Size = new Size(96, 28)
            };
            btnCopy.Click += (s, e) =>
            {
                try
                {
                    Clipboard.SetText(diagText);
                    btnCopy.Text = "Copied!";
                    copyFeedbackTimer?.Stop();
                    copyFeedbackTimer?.Dispose();
                    copyFeedbackTimer = new Timer { Interval = 1800 };
                    copyFeedbackTimer.Tick += (ts, te) =>
                    {
                        copyFeedbackTimer.Stop();
                        if (!dlg.IsDisposed)
                            btnCopy.Text = "Copy Info";
                    };
                    copyFeedbackTimer.Start();
                }
                catch { }
            };
            dlg.Controls.Add(btnCopy);

            var btnClose = new Button
            {
                Text = "Close",
                Location = new Point(386, 294),
                Size = new Size(80, 28),
                DialogResult = DialogResult.Cancel
            };
            dlg.Controls.Add(btnClose);
            dlg.AcceptButton = btnClose;
            dlg.CancelButton = btnClose;
            dlg.Shown += (s, e) =>
            {
                txtInfo.SelectionStart = 0;
                txtInfo.SelectionLength = 0;
                btnClose.Focus();
            };

            return dlg;
        }
    }
}
