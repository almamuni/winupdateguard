using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace WinUpdateGuard
{
    internal class MainWindow : Form
    {
        private readonly Action _onToggleRequested;
        private readonly Action _onUninstallRequested;

        private readonly Panel _statusCard;
        private readonly Label _statusTitle;
        private readonly Label _statusSub;
        private readonly Button _toggleBtn;
        private readonly Button _openWuBtn;
        private readonly CheckBox _autoRelockCheck;
        private readonly Button _uninstallBtn;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        public MainWindow(Action onToggleRequested, Action onUninstallRequested)
        {
            _onToggleRequested = onToggleRequested;
            _onUninstallRequested = onUninstallRequested;

            Text = "WinUpdateGuard";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(440, 330);
            BackColor = Color.FromArgb(24, 24, 28);
            ForeColor = Color.White;
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);

            try
            {
                int dark = 1;
                DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
            }
            catch { }

            var title = new Label
            {
                Text = "WinUpdateGuard",
                Font = new Font("Segoe UI", 16f, FontStyle.Bold),
                ForeColor = Color.White,
                AutoSize = true,
                Location = new Point(22, 18)
            };

            var subtitle = new Label
            {
                Text = "Permanent Windows Update Lock & Settings Button",
                UseMnemonic = false,
                Font = new Font("Segoe UI", 9f, FontStyle.Regular),
                ForeColor = Color.FromArgb(165, 170, 180),
                AutoSize = true,
                Location = new Point(24, 50)
            };

            _statusCard = new Panel
            {
                Location = new Point(22, 82),
                Size = new Size(396, 68),
                BackColor = Color.FromArgb(52, 22, 28)
            };

            _statusTitle = new Label
            {
                Text = "Windows Update: LOCKED (OFF)",
                UseMnemonic = false,
                Font = new Font("Segoe UI", 11.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(255, 130, 140),
                AutoSize = true,
                Location = new Point(16, 12)
            };

            _statusSub = new Label
            {
                Text = "All updates, checks & notifications are blocked system-wide.",
                UseMnemonic = false,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Regular),
                ForeColor = Color.FromArgb(215, 215, 220),
                AutoSize = true,
                Location = new Point(16, 38)
            };

            _statusCard.Controls.Add(_statusTitle);
            _statusCard.Controls.Add(_statusSub);

            _toggleBtn = CreateButton("Update: OFF  (Click to Unlock)", Color.FromArgb(148, 36, 48), Color.White);
            _toggleBtn.Font = new Font("Segoe UI", 10.5f, FontStyle.Bold);
            _toggleBtn.Bounds = new Rectangle(22, 164, 396, 44);
            _toggleBtn.Click += (s, e) =>
            {
                if (_onToggleRequested != null) _onToggleRequested();
            };

            _openWuBtn = CreateButton("Open Windows Update Settings", Color.FromArgb(35, 105, 185), Color.White);
            _openWuBtn.Bounds = new Rectangle(22, 218, 396, 36);
            _openWuBtn.Click += (s, e) =>
            {
                try { Process.Start("ms-settings:windowsupdate"); } catch { }
            };

            _uninstallBtn = CreateButton("Uninstall", Color.FromArgb(50, 50, 58), Color.FromArgb(230, 150, 155));
            _uninstallBtn.Visible = false;

            _autoRelockCheck = new CheckBox
            {
                Text = "Auto re-lock Windows Update after PC restart",
                UseMnemonic = false,
                Checked = UpdateEngine.AutoRelockOnBoot,
                ForeColor = Color.FromArgb(195, 200, 210),
                AutoSize = true,
                Location = new Point(24, 268)
            };
            _autoRelockCheck.CheckedChanged += (s, e) =>
            {
                UpdateEngine.AutoRelockOnBoot = _autoRelockCheck.Checked;
            };

            var noteLabel = new Label
            {
                Text = "Closing this window keeps protection active in the System Tray.",
                UseMnemonic = false,
                Font = new Font("Segoe UI", 8.2f, FontStyle.Regular),
                ForeColor = Color.FromArgb(130, 135, 145),
                AutoSize = true,
                Location = new Point(24, 296)
            };

            Controls.AddRange(new Control[]
            {
                title, subtitle, _statusCard, _toggleBtn,
                _openWuBtn, _uninstallBtn, _autoRelockCheck, noteLabel
            });

            FormClosing += (s, e) =>
            {
                if (e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = true;
                    Hide();
                }
            };
        }

        public void UpdateState(bool isLocked, bool isBusy)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => UpdateState(isLocked, isBusy)));
                return;
            }

            _toggleBtn.Enabled = !isBusy;
            _uninstallBtn.Enabled = !isBusy;
            _autoRelockCheck.Checked = UpdateEngine.AutoRelockOnBoot;

            if (isBusy)
            {
                _toggleBtn.Text = isLocked ? "Unlocking Windows Update..." : "Locking Windows Update...";
                _toggleBtn.BackColor = Color.FromArgb(65, 65, 72);
                return;
            }

            if (isLocked)
            {
                _statusCard.BackColor = Color.FromArgb(52, 22, 28);
                _statusTitle.Text = "Windows Update: LOCKED (OFF)";
                _statusTitle.ForeColor = Color.FromArgb(255, 130, 140);
                _statusSub.Text = "Updates, checks & notifications are locked everywhere.";
                _toggleBtn.Text = "Update: OFF  —  Click to Unlock";
                _toggleBtn.BackColor = Color.FromArgb(148, 36, 48);
                _toggleBtn.FlatAppearance.BorderColor = Color.FromArgb(195, 75, 88);
            }
            else
            {
                _statusCard.BackColor = Color.FromArgb(20, 52, 38);
                _statusTitle.Text = "Windows Update: UNLOCKED (ON)";
                _statusTitle.ForeColor = Color.FromArgb(95, 225, 150);
                _statusSub.Text = "You can now check & install updates in Windows Settings.";
                _toggleBtn.Text = "Update: ON  —  Click to Lock";
                _toggleBtn.BackColor = Color.FromArgb(24, 108, 70);
                _toggleBtn.FlatAppearance.BorderColor = Color.FromArgb(55, 165, 110);
            }
        }

        private void OnUninstallClick(object sender, EventArgs e)
        {
            var res = MessageBox.Show(
                "Uninstall WinUpdateGuard and restore Windows Update back to normal?",
                "Uninstall WinUpdateGuard",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);

            if (res == DialogResult.Yes && _onUninstallRequested != null)
            {
                _onUninstallRequested();
            }
        }

        private Button CreateButton(string text, Color bg, Color fg)
        {
            var btn = new Button
            {
                Text = text,
                UseMnemonic = false,
                BackColor = bg,
                ForeColor = fg,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.BorderColor = ControlPaint.Light(bg, 0.25f);
            return btn;
        }
    }
}
