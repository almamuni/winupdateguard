using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace WinUpdateGuardSetup
{
    internal static class SetupProgram
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr dpiFlag);
        private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);

        [STAThread]
        private static void Main()
        {
            try { SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new WizardForm());
        }
    }

    internal class WizardForm : Form
    {
        private const string InstallDir = @"C:\Program Files\WinUpdateGuard";
        private const string DestExe = @"C:\Program Files\WinUpdateGuard\WinUpdateGuard.exe";
        private const string TaskName = "WinUpdateGuard";

        private int _step = 0; // 0 = Welcome, 1 = Installing, 2 = Complete

        private readonly Label _headerTitle;
        private readonly Label _headerSub;
        private readonly Panel _contentPanel;
        private readonly Button _backBtn;
        private readonly Button _nextBtn;
        private readonly Button _cancelBtn;

        // Step 0 controls
        private readonly Label _welcomeText;
        private readonly Label _pathLabel;
        private readonly TextBox _pathBox;
        private readonly CheckBox _desktopShortcutCheck;
        private readonly CheckBox _startWithWinCheck;

        // Step 1 controls
        private readonly Label _progressLabel;
        private readonly ProgressBar _progressBar;

        // Step 2 controls
        private readonly Label _doneText;
        private readonly CheckBox _launchNowCheck;

        public WizardForm()
        {
            Text = "Setup - WinUpdateGuard";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(490, 355);
            BackColor = SystemColors.Control;
            Font = new Font("Segoe UI", 9f, FontStyle.Regular);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            // Classic white wizard header banner
            var headerPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 64,
                BackColor = Color.White
            };

            _headerTitle = new Label
            {
                Text = "Welcome to the WinUpdateGuard Setup Wizard",
                UseMnemonic = false,
                Font = new Font("Segoe UI", 10.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(20, 20, 20),
                AutoSize = true,
                Location = new Point(20, 12)
            };

            _headerSub = new Label
            {
                Text = "This will install WinUpdateGuard on your computer.",
                UseMnemonic = false,
                Font = new Font("Segoe UI", 8.8f, FontStyle.Regular),
                ForeColor = Color.FromArgb(90, 90, 90),
                AutoSize = true,
                Location = new Point(20, 36)
            };

            var topDivider = new Label
            {
                Dock = DockStyle.Bottom,
                Height = 1,
                BackColor = Color.FromArgb(215, 215, 215)
            };

            headerPanel.Controls.Add(_headerTitle);
            headerPanel.Controls.Add(_headerSub);
            headerPanel.Controls.Add(topDivider);

            // Bottom button bar
            var footerPanel = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 52,
                BackColor = SystemColors.Control
            };

            var bottomDivider = new Label
            {
                Dock = DockStyle.Top,
                Height = 1,
                BackColor = Color.FromArgb(215, 215, 215)
            };

            _backBtn = new Button { Text = "< Back", Size = new Size(80, 28), Location = new Point(220, 13), Enabled = false };
            _nextBtn = new Button { Text = "Install", Size = new Size(84, 28), Location = new Point(306, 13) };
            _cancelBtn = new Button { Text = "Cancel", Size = new Size(80, 28), Location = new Point(396, 13) };

            _nextBtn.Click += OnNextClick;
            _cancelBtn.Click += (s, e) => Close();

            footerPanel.Controls.Add(bottomDivider);
            footerPanel.Controls.Add(_backBtn);
            footerPanel.Controls.Add(_nextBtn);
            footerPanel.Controls.Add(_cancelBtn);

            // Main content area
            _contentPanel = new Panel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(22)
            };

            // Step 0: Ready to Install
            _welcomeText = new Label
            {
                Text = "Setup will install WinUpdateGuard into the following folder and add the permanent 'Update: OFF' lock button to Windows Update Settings.",
                UseMnemonic = false,
                Location = new Point(24, 18),
                Size = new Size(440, 42)
            };

            _pathLabel = new Label
            {
                Text = "Destination folder:",
                UseMnemonic = false,
                AutoSize = true,
                Location = new Point(24, 70)
            };

            _pathBox = new TextBox
            {
                Text = InstallDir,
                ReadOnly = true,
                Location = new Point(24, 92),
                Size = new Size(436, 24)
            };

            _desktopShortcutCheck = new CheckBox
            {
                Text = "Create a Desktop shortcut",
                UseMnemonic = false,
                Checked = true,
                AutoSize = true,
                Location = new Point(24, 134)
            };

            _startWithWinCheck = new CheckBox
            {
                Text = "Start automatically with Windows (keeps Windows Update locked)",
                UseMnemonic = false,
                Checked = true,
                AutoSize = true,
                Location = new Point(24, 162)
            };

            // Step 1: Installing
            _progressLabel = new Label
            {
                Text = "Installing WinUpdateGuard...",
                UseMnemonic = false,
                AutoSize = true,
                Location = new Point(24, 66),
                Visible = false
            };

            _progressBar = new ProgressBar
            {
                Location = new Point(24, 92),
                Size = new Size(436, 22),
                Minimum = 0,
                Maximum = 100,
                Value = 0,
                Visible = false
            };

            // Step 2: Finish
            _doneText = new Label
            {
                Text = "WinUpdateGuard has been installed on your computer.\n\nYou can launch it from the Desktop shortcut anytime, and the 'Update: OFF' button will appear automatically next to 'Check for updates' in Windows Settings.\n\nTo uninstall later, use Windows Settings > Apps > Installed apps.",
                UseMnemonic = false,
                Location = new Point(24, 22),
                Size = new Size(440, 115),
                Visible = false
            };

            _launchNowCheck = new CheckBox
            {
                Text = "Start WinUpdateGuard in background and open Windows Update",
                UseMnemonic = false,
                Checked = true,
                AutoSize = true,
                Location = new Point(24, 152),
                Visible = false
            };

            _contentPanel.Controls.AddRange(new Control[]
            {
                _welcomeText, _pathLabel, _pathBox, _desktopShortcutCheck, _startWithWinCheck,
                _progressLabel, _progressBar,
                _doneText, _launchNowCheck
            });

            Controls.Add(_contentPanel);
            Controls.Add(footerPanel);
            Controls.Add(headerPanel);

            AcceptButton = _nextBtn;
        }

        private async void OnNextClick(object sender, EventArgs e)
        {
            if (_step == 0)
            {
                await RunInstallStepAsync();
            }
            else if (_step == 2)
            {
                if (_launchNowCheck.Checked && File.Exists(DestExe))
                {
                    try { Process.Start(DestExe, "--boot"); } catch { }
                    try { Process.Start("ms-settings:windowsupdate"); } catch { }
                }
                Close();
            }
        }

        private async Task RunInstallStepAsync()
        {
            _step = 1;
            bool createDesktop = _desktopShortcutCheck.Checked;
            bool autoStart = _startWithWinCheck.Checked;

            _welcomeText.Visible = false;
            _pathLabel.Visible = false;
            _pathBox.Visible = false;
            _desktopShortcutCheck.Visible = false;
            _startWithWinCheck.Visible = false;

            _headerTitle.Text = "Installing WinUpdateGuard";
            _headerSub.Text = "Please wait while Setup installs WinUpdateGuard on your computer.";
            _progressLabel.Visible = true;
            _progressBar.Visible = true;
            _nextBtn.Enabled = false;
            _cancelBtn.Enabled = false;

            try
            {
                await Task.Run(() =>
                {
                    UpdateProgress(15, "Stopping existing instances...");
                    foreach (var p in Process.GetProcessesByName("WinUpdateGuard"))
                    {
                        try { p.Kill(); p.WaitForExit(3000); } catch { }
                    }
                    Thread.Sleep(350);

                    UpdateProgress(40, "Copying program files to C:\\Program Files\\WinUpdateGuard...");
                    Directory.CreateDirectory(InstallDir);
                    using (Stream res = Assembly.GetExecutingAssembly().GetManifestResourceStream("WinUpdateGuard.exe"))
                    {
                        if (res == null)
                            throw new Exception("Embedded WinUpdateGuard.exe not found.");
                        using (FileStream fs = new FileStream(DestExe, FileMode.Create, FileAccess.Write))
                        {
                            res.CopyTo(fs);
                        }
                    }

                    UpdateProgress(65, "Creating shortcuts & startup service...");
                    string user = Environment.UserName;
                    string desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "WinUpdateGuard.lnk");
                    string startMenuLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs", "WinUpdateGuard.lnk");

                    string psCmd = "$ws = New-Object -ComObject WScript.Shell; ";
                    if (createDesktop)
                    {
                        psCmd += string.Format("$s1 = $ws.CreateShortcut('{0}'); $s1.TargetPath = '{1}'; $s1.WorkingDirectory = '{2}'; $s1.IconLocation = '{1},0'; $s1.Description = 'WinUpdateGuard'; $s1.Save(); ",
                            desktopLnk, DestExe, InstallDir);
                    }
                    psCmd += string.Format("$s2 = $ws.CreateShortcut('{0}'); $s2.TargetPath = '{1}'; $s2.WorkingDirectory = '{2}'; $s2.IconLocation = '{1},0'; $s2.Description = 'WinUpdateGuard'; $s2.Save(); ",
                        startMenuLnk, DestExe, InstallDir);

                    if (autoStart)
                    {
                        psCmd += string.Format(
                            "$a = New-ScheduledTaskAction -Execute '{0}' -Argument '--boot'; " +
                            "$t = New-ScheduledTaskTrigger -AtLogOn -User '{1}'; " +
                            "$t.Delay = 'PT0S'; " +
                            "$p = New-ScheduledTaskPrincipal -UserId '{1}' -LogonType Interactive -RunLevel Highest; " +
                            "$st = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew -Priority 4 -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1); " +
                            "Register-ScheduledTask -TaskName '{2}' -Action $a -Trigger $t -Principal $p -Settings $st -Force | Out-Null",
                            DestExe, user, TaskName);
                    }

                    RunHidden("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + psCmd + "\"");

                    UpdateProgress(85, "Registering in Windows Apps & Features...");
                    using (var key = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\WinUpdateGuard"))
                    {
                        if (key != null)
                        {
                            key.SetValue("DisplayName", "WinUpdateGuard");
                            key.SetValue("DisplayVersion", "1.0.0");
                            key.SetValue("Publisher", "WinUpdateGuard");
                            key.SetValue("InstallLocation", InstallDir);
                            key.SetValue("DisplayIcon", DestExe);
                            key.SetValue("UninstallString", "\"" + DestExe + "\" --uninstall");
                            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                        }
                    }

                    UpdateProgress(100, "Installation complete.");
                    Thread.Sleep(250);
                });

                _step = 2;
                _progressLabel.Visible = false;
                _progressBar.Visible = false;

                _headerTitle.Text = "Completing the WinUpdateGuard Setup Wizard";
                _headerSub.Text = "Setup has finished installing WinUpdateGuard on your computer.";
                _doneText.Visible = true;
                _launchNowCheck.Visible = true;

                _nextBtn.Text = "Finish";
                _nextBtn.Enabled = true;
                _cancelBtn.Visible = false;
            }
            catch (Exception ex)
            {
                MessageBox.Show("Installation failed: " + ex.Message, "Setup Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Close();
            }
        }

        private void UpdateProgress(int pct, string msg)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => UpdateProgress(pct, msg)));
                return;
            }
            _progressBar.Value = Math.Max(0, Math.Min(100, pct));
            _progressLabel.Text = msg;
        }

        private static void RunHidden(string fileName, string arguments)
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
                if (p != null) p.WaitForExit(15000);
            }
        }
    }
}
