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
    internal static class Program
    {
        private static Mutex _mutex;
        private const string ShowEventName = @"Global\WinUpdateGuard_ShowWindow_Event";

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr dpiFlag);
        private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);

        [STAThread]
        private static void Main(string[] args)
        {
            bool isBootLaunch = false;
            if (args != null && args.Length > 0)
            {
                string arg0 = args[0].Trim().ToLowerInvariant();
                if (arg0 == "--lock")
                {
                    UpdateEngine.LockUpdates();
                    return;
                }
                if (arg0 == "--unlock")
                {
                    UpdateEngine.UnlockUpdates();
                    return;
                }
                if (arg0 == "--uninstall")
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    var confirm = MessageBox.Show(
                        "Are you sure you want to completely remove WinUpdateGuard and restore Windows Update back to normal?",
                        "WinUpdateGuard Uninstall",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question);
                    if (confirm == DialogResult.Yes)
                    {
                        PerformSelfUninstall();
                        MessageBox.Show(
                            "WinUpdateGuard was successfully removed from your computer.\nWindows Update has been restored to normal.",
                            "WinUpdateGuard Uninstall",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Information);
                    }
                    return;
                }
                foreach (string a in args)
                {
                    if (string.Equals(a, "--boot", StringComparison.OrdinalIgnoreCase))
                        isBootLaunch = true;
                }
            }

            bool createdNew;
            _mutex = new Mutex(true, @"Global\WinUpdateGuard_SingleInstance_Mutex", out createdNew);
            if (!createdNew)
            {
                // Already running in background: simply open Windows Update Settings
                if (!isBootLaunch)
                {
                    try { Process.Start("ms-settings:windowsupdate"); } catch { }
                }
                return;
            }

            try
            {
                SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
            }
            catch { }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            using (var ctx = new GuardApplicationContext(isBootLaunch, ShowEventName))
            {
                Application.Run(ctx);
            }

            GC.KeepAlive(_mutex);
        }

        public static void PerformSelfUninstall()
        {
            // 0. Stop any other running WinUpdateGuard background instance
            int myPid = Process.GetCurrentProcess().Id;
            foreach (var p in Process.GetProcessesByName("WinUpdateGuard"))
            {
                if (p.Id != myPid)
                {
                    try { p.Kill(); p.WaitForExit(3000); } catch { }
                }
            }

            // 1. Restore Windows Update
            UpdateEngine.UnlockUpdates();

            // 2. Remove Scheduled Task
            RunHidden("schtasks.exe", "/Delete /TN \"WinUpdateGuard\" /F");

            // 3. Remove Desktop & Start Menu shortcuts
            try
            {
                string desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "WinUpdateGuard.lnk");
                if (File.Exists(desktopLnk)) File.Delete(desktopLnk);

                string commonDesktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "WinUpdateGuard.lnk");
                if (File.Exists(commonDesktopLnk)) File.Delete(commonDesktopLnk);

                string startMenuLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs", "WinUpdateGuard.lnk");
                if (File.Exists(startMenuLnk)) File.Delete(startMenuLnk);
            }
            catch { }

            // 4. Remove Registry keys (App state + Add/Remove Programs)
            try { Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\WinUpdateGuard", false); } catch { }
            try { Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\WinUpdateGuard", false); } catch { }

            // 5. Schedule folder deletion right after this process exits
            try
            {
                string installDir = @"C:\Program Files\WinUpdateGuard";
                var psi = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = string.Format("/c ping 127.0.0.1 -n 3 > nul & rd /s /q \"{0}\"", installDir),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                Process.Start(psi);
            }
            catch { }
        }

        private static void RunHidden(string fileName, string arguments)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (var p = Process.Start(psi))
                {
                    if (p != null) p.WaitForExit(10000);
                }
            }
            catch { }
        }
    }

    internal class GuardApplicationContext : ApplicationContext
    {
        private readonly NotifyIcon _trayIcon;
        private readonly OverlayManager _overlayManager;
        private readonly MainWindow _mainWindow;
        private readonly System.Windows.Forms.Timer _watchdogTimer;
        private readonly EventWaitHandle _showWindowEvent;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();

        private readonly ToolStripMenuItem _statusItem;
        private readonly ToolStripMenuItem _toggleItem;
        private readonly ToolStripMenuItem _autoRelockItem;

        private Icon _lockedIcon;
        private Icon _unlockedIcon;
        private volatile bool _isBusy;

        public GuardApplicationContext(bool isBootLaunch, string showEventName)
        {
            try
            {
                _lockedIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? CreateTrayIcon(true);
            }
            catch
            {
                _lockedIcon = CreateTrayIcon(true);
            }
            _unlockedIcon = CreateTrayIcon(false);

            _mainWindow = new MainWindow(ToggleLockState, HandleUninstall);
            _mainWindow.Icon = _lockedIcon;

            var menu = new ContextMenuStrip();

            _statusItem = new ToolStripMenuItem("Status: Checking...") { Enabled = false };
            var openControlItem = new ToolStripMenuItem("Open WinUpdateGuard", null, (s, e) => ShowMainWindow());
            _toggleItem = new ToolStripMenuItem("Toggle Lock", null, (s, e) => ToggleLockState());

            var openSettingsItem = new ToolStripMenuItem("Open Windows Update Settings", null, (s, e) =>
            {
                try { Process.Start("ms-settings:windowsupdate"); } catch { }
            });

            _autoRelockItem = new ToolStripMenuItem("Auto Re-Lock After Reboot")
            {
                CheckOnClick = true,
                Checked = UpdateEngine.AutoRelockOnBoot
            };
            _autoRelockItem.CheckedChanged += (s, e) =>
            {
                UpdateEngine.AutoRelockOnBoot = _autoRelockItem.Checked;
            };

            var uninstallItem = new ToolStripMenuItem("Uninstall WinUpdateGuard", null, (s, e) =>
            {
                ShowMainWindow();
            });

            var exitItem = new ToolStripMenuItem("Exit", null, (s, e) => ExitApp());

            menu.Items.Add(_statusItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(openControlItem);
            menu.Items.Add(_toggleItem);
            menu.Items.Add(openSettingsItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_autoRelockItem);
            menu.Items.Add(uninstallItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exitItem);

            _trayIcon = new NotifyIcon
            {
                Icon = UpdateEngine.IsLocked ? _lockedIcon : _unlockedIcon,
                Text = "WinUpdateGuard",
                ContextMenuStrip = menu,
                Visible = true
            };
            _trayIcon.DoubleClick += (s, e) => ShowMainWindow();

            _overlayManager = new OverlayManager(ToggleLockState);

            // Listen for Desktop shortcut double-clicks to show MainWindow
            _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, showEventName);
            Task.Run(() =>
            {
                while (!_cts.IsCancellationRequested)
                {
                    if (_showWindowEvent.WaitOne(500))
                    {
                        ShowMainWindow();
                    }
                }
            });

            // Enforce initial state on startup
            Task.Run(() =>
            {
                if (isBootLaunch && UpdateEngine.AutoRelockOnBoot)
                {
                    UpdateEngine.LockUpdates();
                }
                else if (UpdateEngine.IsLocked)
                {
                    UpdateEngine.LockUpdates();
                }
                RefreshUIState();
            });

            // Background Watchdog: every 5s make sure Windows didn't silently re-enable update services
            _watchdogTimer = new System.Windows.Forms.Timer { Interval = 5000 };
            _watchdogTimer.Tick += (s, e) =>
            {
                if (_isBusy || !UpdateEngine.IsLocked) return;
                Task.Run(() => UpdateEngine.EnforceWatchdog());
            };
            _watchdogTimer.Start();

            RefreshUIState();

            // Never pop up the extra dark control window automatically;
            // open Windows Update Settings directly if launched manually from shortcut
            if (!isBootLaunch)
            {
                try { Process.Start("ms-settings:windowsupdate"); } catch { }
            }
        }

        private void ShowMainWindow()
        {
            Action show = () =>
            {
                if (_mainWindow.IsDisposed) return;
                if (!_mainWindow.Visible) _mainWindow.Show();
                if (_mainWindow.WindowState == FormWindowState.Minimized)
                    _mainWindow.WindowState = FormWindowState.Normal;
                _mainWindow.Activate();
                _mainWindow.BringToFront();
            };

            try
            {
                if (_mainWindow.IsHandleCreated && _mainWindow.InvokeRequired)
                    _mainWindow.BeginInvoke(show);
                else
                    show();
            }
            catch { }
        }

        private void HandleUninstall()
        {
            _isBusy = true;
            RefreshUIState();

            Task.Run(() =>
            {
                Program.PerformSelfUninstall();
                try
                {
                    if (_mainWindow.IsHandleCreated && _mainWindow.InvokeRequired)
                        _mainWindow.BeginInvoke(new Action(ExitApp));
                    else
                        ExitApp();
                }
                catch
                {
                    Environment.Exit(0);
                }
            });
        }

        private void ToggleLockState()
        {
            if (_isBusy) return;
            _isBusy = true;

            bool currentlyLocked = UpdateEngine.IsLocked;
            _overlayManager.SetState(currentlyLocked, true);
            _mainWindow.UpdateState(currentlyLocked, true);

            Task.Run(() =>
            {
                try
                {
                    if (currentlyLocked)
                        UpdateEngine.UnlockUpdates();
                    else
                        UpdateEngine.LockUpdates();
                }
                finally
                {
                    _isBusy = false;
                    RefreshUIState();
                }
            });
        }

        private void RefreshUIState()
        {
            bool locked = UpdateEngine.IsLocked;
            _overlayManager.SetState(locked, _isBusy);
            _mainWindow.UpdateState(locked, _isBusy);

            Action updateTray = () =>
            {
                _trayIcon.Icon = locked ? _lockedIcon : _unlockedIcon;
                _mainWindow.Icon = locked ? _lockedIcon : _unlockedIcon;
                _trayIcon.Text = locked
                    ? "WinUpdateGuard: Windows Update LOCKED (OFF)"
                    : "WinUpdateGuard: Windows Update UNLOCKED (ON)";
                _statusItem.Text = locked
                    ? "Status: LOCKED (Updates OFF)"
                    : "Status: UNLOCKED (Updates ON)";
                _toggleItem.Text = locked
                    ? "Unlock Windows Update (Turn ON)"
                    : "Lock Windows Update (Turn OFF)";
            };

            try
            {
                if (_trayIcon.ContextMenuStrip != null && _trayIcon.ContextMenuStrip.InvokeRequired)
                    _trayIcon.ContextMenuStrip.BeginInvoke(updateTray);
                else
                    updateTray();
            }
            catch { }
        }

        private void ExitApp()
        {
            _cts.Cancel();
            try { _showWindowEvent.Dispose(); } catch { }
            try { _watchdogTimer.Stop(); _watchdogTimer.Dispose(); } catch { }
            try { _overlayManager.Dispose(); } catch { }
            try { _trayIcon.Visible = false; _trayIcon.Dispose(); } catch { }
            try { _mainWindow.Dispose(); } catch { }
            try { _lockedIcon.Dispose(); } catch { }
            try { _unlockedIcon.Dispose(); } catch { }
            ExitThread();
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool DestroyIcon(IntPtr handle);

        private static Icon CreateTrayIcon(bool locked)
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                Color fill = locked ? Color.FromArgb(178, 42, 56) : Color.FromArgb(32, 138, 86);
                Color border = locked ? Color.FromArgb(235, 95, 110) : Color.FromArgb(85, 200, 140);

                PointF[] shield = new[]
                {
                    new PointF(16, 2),
                    new PointF(28, 6),
                    new PointF(27, 17),
                    new PointF(16, 30),
                    new PointF(5, 17),
                    new PointF(4, 6)
                };

                using (SolidBrush b = new SolidBrush(fill))
                using (Pen p = new Pen(border, 2f))
                {
                    g.FillPolygon(b, shield);
                    g.DrawPolygon(p, shield);
                }

                using (Pen wp = new Pen(Color.White, 2f))
                {
                    g.DrawRectangle(wp, 11, 15, 10, 8);
                    if (locked)
                        g.DrawArc(wp, 13, 10, 6, 8, 180, 180);
                    else
                        g.DrawArc(wp, 13, 9, 6, 8, 180, 135);
                }

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    return (Icon)Icon.FromHandle(hIcon).Clone();
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }
    }
}
