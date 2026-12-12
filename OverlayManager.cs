using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Forms;

namespace WinUpdateGuard
{
    public class OverlayManager : IDisposable
    {
        // Dedicated hidden dispatcher on UI thread (never owned by Settings, never destroyed when Settings closes!)
        private readonly Control _uiDispatcher;
        private OverlayButtonForm _buttonForm;
        private ClickShieldForm _shieldForm;
        private ToastForm _toastForm;
        private readonly System.Windows.Forms.Timer _fastTrackTimer;
        private readonly System.Windows.Forms.Timer _uiaScanTimer;
        private readonly Action _onToggleRequested;

        private volatile bool _isScanning;
        private volatile bool _disposed;
        private volatile bool _isBusy;
        private bool _isLocked;

        private IntPtr _ownedSettingsHwnd = IntPtr.Zero;
        private Rectangle _lastSettingsWinRect = Rectangle.Empty;
        private Rectangle _lastTargetRect = Rectangle.Empty;
        private bool _lastTargetIsFallback = false;
        private int _consecutiveMisses = 0;

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);
        private const uint GW_HWNDNEXT = 2;
        private const uint GW_HWNDPREV = 3;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOSIZE = 0x0001;

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;
        }

        public OverlayManager(Action onToggleRequested)
        {
            _onToggleRequested = onToggleRequested;
            _isLocked = UpdateEngine.IsLocked;

            _uiDispatcher = new Control();
            var _d = _uiDispatcher.Handle;

            EnsureFormsAlive();

            // Fast 30ms Win32 position sync (0% CPU, smooth window dragging, instant hide on minimize/close)
            _fastTrackTimer = new System.Windows.Forms.Timer { Interval = 30 };
            _fastTrackTimer.Tick += FastTrackTimer_Tick;
            _fastTrackTimer.Start();

            // Background UI Automation scan (finds Check for updates button & verifies active page)
            _uiaScanTimer = new System.Windows.Forms.Timer { Interval = 320 };
            _uiaScanTimer.Tick += UiaScanTimer_Tick;
            _uiaScanTimer.Start();
        }

        private void EnsureFormsAlive()
        {
            if (_buttonForm == null || _buttonForm.IsDisposed)
            {
                _buttonForm = new OverlayButtonForm();
                _buttonForm.Clicked += OnOverlayButtonClicked;
                var _ = _buttonForm.Handle;
                _buttonForm.UpdateVisualState(_isLocked, _isBusy);
            }
            if (_shieldForm == null || _shieldForm.IsDisposed)
            {
                _shieldForm = new ClickShieldForm();
                _shieldForm.BlockedClick += OnBlockedUpdateClick;
                var _ = _shieldForm.Handle;
            }
            if (_toastForm == null || _toastForm.IsDisposed)
            {
                _toastForm = new ToastForm();
                var _ = _toastForm.Handle;
            }
        }

        public void SetState(bool isLocked, bool isBusy)
        {
            _isLocked = isLocked;
            _isBusy = isBusy;
            SafeInvoke(() =>
            {
                EnsureFormsAlive();
                _buttonForm.UpdateVisualState(isLocked, isBusy);
                if (_buttonForm.Visible && !_lastTargetRect.IsEmpty && _ownedSettingsHwnd != IntPtr.Zero)
                {
                    PositionAndShowOverlays(_ownedSettingsHwnd, _lastTargetRect, _lastTargetIsFallback);
                }
            });
        }

        private void OnOverlayButtonClicked(object sender, EventArgs e)
        {
            if (_isBusy) return;
            if (_onToggleRequested != null)
                _onToggleRequested();
        }

        private void OnBlockedUpdateClick(object sender, EventArgs e)
        {
            if (_lastTargetRect.IsEmpty) return;
            _toastForm.AttachOwner(_ownedSettingsHwnd);
            _toastForm.ShowMessage(
                "Windows Update is LOCKED — Click 'Update: OFF' to unlock first.",
                _buttonForm.Bounds,
                _lastTargetRect);
        }

        private void FastTrackTimer_Tick(object sender, EventArgs e)
        {
            if (_disposed) return;
            if (_ownedSettingsHwnd == IntPtr.Zero || _buttonForm == null || _buttonForm.IsDisposed || !_buttonForm.Visible) return;

            if (!IsWindow(_ownedSettingsHwnd) || !IsWindowVisible(_ownedSettingsHwnd) ||
                IsIconic(_ownedSettingsHwnd) || IsWindowCloaked(_ownedSettingsHwnd))
            {
                HideOverlays();
                return;
            }

            RECT wr;
            if (!GetWindowRect(_ownedSettingsHwnd, out wr)) return;
            Rectangle currentWinRect = Rectangle.FromLTRB(wr.Left, wr.Top, wr.Right, wr.Bottom);

            if (!_lastSettingsWinRect.IsEmpty && currentWinRect != _lastSettingsWinRect)
            {
                // If window simply moved (same width/height), shift overlays smoothly right away
                if (currentWinRect.Width == _lastSettingsWinRect.Width &&
                    currentWinRect.Height == _lastSettingsWinRect.Height)
                {
                    int dx = currentWinRect.Left - _lastSettingsWinRect.Left;
                    int dy = currentWinRect.Top - _lastSettingsWinRect.Top;
                    _lastTargetRect.Offset(dx, dy);
                    _lastSettingsWinRect = currentWinRect;
                    PositionAndShowOverlays(_ownedSettingsHwnd, _lastTargetRect, _lastTargetIsFallback);
                }
                else
                {
                    _lastSettingsWinRect = currentWinRect;
                }
            }
            else
            {
                // Keep Z-order glued directly above Settings (and below any window in front of Settings)
                SyncZOrder(_ownedSettingsHwnd);
            }
        }

        private void UiaScanTimer_Tick(object sender, EventArgs e)
        {
            if (_disposed || _isScanning) return;

            IntPtr settingsHwnd = FindVisibleSettingsWindow();
            if (settingsHwnd == IntPtr.Zero)
            {
                _consecutiveMisses = 0;
                HideOverlays();
                _uiaScanTimer.Interval = 500;
                return;
            }

            _uiaScanTimer.Interval = 320;
            _isScanning = true;

            Task.Run(() =>
            {
                try
                {
                    RECT wr;
                    if (!GetWindowRect(settingsHwnd, out wr))
                        return;

                    Rectangle winRect = Rectangle.FromLTRB(wr.Left, wr.Top, wr.Right, wr.Bottom);
                    bool isFallback;
                    Rectangle targetRect = FindUpdateAnchorRect(settingsHwnd, winRect, out isFallback);

                    if (_disposed) return;

                    SafeInvoke(() =>
                    {
                        if (targetRect.IsEmpty)
                        {
                            _consecutiveMisses++;
                            // Anti-blink: require 2 consecutive misses before hiding
                            if (_consecutiveMisses >= 2)
                            {
                                HideOverlays();
                            }
                        }
                        else
                        {
                            _consecutiveMisses = 0;
                            _ownedSettingsHwnd = settingsHwnd;
                            _lastSettingsWinRect = winRect;
                            _lastTargetRect = targetRect;
                            _lastTargetIsFallback = isFallback;
                            PositionAndShowOverlays(settingsHwnd, targetRect, isFallback);
                        }
                    });
                }
                catch
                {
                    // Do not blink/hide on transient UIA exceptions
                }
                finally
                {
                    _isScanning = false;
                }
            });
        }

        private IntPtr FindVisibleSettingsWindow()
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((hWnd, lParam) =>
            {
                if (!IsWindowVisible(hWnd) || IsIconic(hWnd))
                    return true;

                var cls = new StringBuilder(128);
                GetClassName(hWnd, cls, cls.Capacity);
                if (!string.Equals(cls.ToString(), "ApplicationFrameWindow", StringComparison.OrdinalIgnoreCase))
                    return true;

                var title = new StringBuilder(256);
                GetWindowText(hWnd, title, title.Capacity);
                if (title.ToString().IndexOf("Settings", StringComparison.OrdinalIgnoreCase) < 0)
                    return true;

                if (IsWindowCloaked(hWnd))
                    return true;

                found = hWnd;
                return false; // Stop enumerating
            }, IntPtr.Zero);

            return found;
        }

        private static bool IsWindowCloaked(IntPtr hWnd)
        {
            try
            {
                int cloaked = 0;
                const int DWMWA_CLOAKED = 14;
                if (DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0)
                    return cloaked != 0;
            }
            catch { }
            return false;
        }

        private Rectangle FindUpdateAnchorRect(IntPtr settingsHwnd, Rectangle settingsBounds, out bool isFallback)
        {
            isFallback = false;

            AutomationElement root = AutomationElement.FromHandle(settingsHwnd);
            if (root == null) return Rectangle.Empty;

            var btnCondition = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
            AutomationElementCollection buttons = root.FindAll(TreeScope.Descendants, btnCondition);
            AutomationElement match = null;

            if (buttons != null)
            {
                // Pass 1: Official Windows 11 Windows Update AutomationId
                foreach (AutomationElement btn in buttons)
                {
                    try
                    {
                        string autoId = btn.Current.AutomationId ?? "";
                        if (autoId.IndexOf("MusUpdate_UpdateActionButton", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            autoId.IndexOf("MusUpdate_CheckForUpdates", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            match = btn;
                            break;
                        }
                    }
                    catch { }
                }

                // Pass 2: Fallback by button text
                if (match == null)
                {
                    string[] knownNames = new[]
                    {
                        "Check for updates",
                        "Retry",
                        "Resume updates",
                        "Download & install",
                        "Download & install all",
                        "Install now",
                        "Download now",
                        "Check again"
                    };

                    foreach (AutomationElement btn in buttons)
                    {
                        try
                        {
                            string name = (btn.Current.Name ?? "").Trim();
                            foreach (string kn in knownNames)
                            {
                                if (string.Equals(name, kn, StringComparison.OrdinalIgnoreCase))
                                {
                                    match = btn;
                                    break;
                                }
                            }
                            if (match != null) break;
                        }
                        catch { }
                    }
                }
            }

            if (match != null)
            {
                System.Windows.Rect r = match.Current.BoundingRectangle;
                if (!r.IsEmpty && r.Width >= 40 && r.Height >= 20)
                {
                    Rectangle rect = new Rectangle((int)Math.Round(r.Left), (int)Math.Round(r.Top),
                                                   (int)Math.Round(r.Width), (int)Math.Round(r.Height));

                    if (rect.Top >= settingsBounds.Top + 32 && rect.Bottom <= settingsBounds.Bottom - 8 &&
                        rect.Left >= settingsBounds.Left + 100 && rect.Right <= settingsBounds.Right)
                    {
                        return rect;
                    }
                }
            }

            // Pass 3: Fallback anchor on the "Windows Update" page heading
            var textCondition = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text);
            AutomationElementCollection texts = root.FindAll(TreeScope.Descendants, textCondition);
            if (texts != null)
            {
                foreach (AutomationElement txt in texts)
                {
                    try
                    {
                        string name = (txt.Current.Name ?? "").Trim();
                        if (string.Equals(name, "Windows Update", StringComparison.OrdinalIgnoreCase))
                        {
                            System.Windows.Rect tr = txt.Current.BoundingRectangle;
                            if (!tr.IsEmpty && tr.Height >= 26 &&
                                tr.Left > settingsBounds.Left + 200 &&
                                tr.Top >= settingsBounds.Top + 32 &&
                                tr.Top < settingsBounds.Top + 180)
                            {
                                isFallback = true;
                                int btnH = Math.Max(32, Math.Min(40, (int)Math.Round(tr.Height * 0.9)));
                                int rightEdge = settingsBounds.Right - 48;
                                return new Rectangle(rightEdge, (int)Math.Round(tr.Top + (tr.Height - btnH) / 2.0), 0, btnH);
                            }
                        }
                    }
                    catch { }
                }
            }

            return Rectangle.Empty;
        }

        private IntPtr GetInsertAfterAboveSettings(IntPtr settingsHwnd)
        {
            // Find the window immediately above settingsHwnd in Z-order (skipping our own overlays)
            IntPtr prev = GetWindow(settingsHwnd, GW_HWNDPREV);
            int guard = 0;
            while (prev != IntPtr.Zero && guard++ < 12 &&
                   ((_buttonForm != null && !_buttonForm.IsDisposed && prev == _buttonForm.Handle) ||
                    (_shieldForm != null && !_shieldForm.IsDisposed && prev == _shieldForm.Handle) ||
                    (_toastForm != null && !_toastForm.IsDisposed && prev == _toastForm.Handle)))
            {
                prev = GetWindow(prev, GW_HWNDPREV);
            }
            return prev; // IntPtr.Zero == HWND_TOP
        }

        private void SyncZOrder(IntPtr settingsHwnd)
        {
            if (settingsHwnd == IntPtr.Zero) return;
            IntPtr insertAfter = GetInsertAfterAboveSettings(settingsHwnd);
            if (_buttonForm != null && !_buttonForm.IsDisposed && _buttonForm.Visible)
            {
                // Only call SetWindowPos if Z-order actually drifted (zero jitter)
                if (GetWindow(_buttonForm.Handle, GW_HWNDPREV) != insertAfter)
                    SetWindowPos(_buttonForm.Handle, insertAfter, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
            if (_shieldForm != null && !_shieldForm.IsDisposed && _shieldForm.Visible)
            {
                IntPtr prevOfShield = GetWindow(_shieldForm.Handle, GW_HWNDPREV);
                if (prevOfShield != insertAfter && (_buttonForm == null || prevOfShield != _buttonForm.Handle))
                    SetWindowPos(_shieldForm.Handle, insertAfter, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
            if (_toastForm != null && !_toastForm.IsDisposed && _toastForm.Visible)
            {
                SetWindowPos(_toastForm.Handle, insertAfter, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
        }

        private void PositionAndShowOverlays(IntPtr settingsHwnd, Rectangle checkUpdatesRect, bool isFallback)
        {
            EnsureFormsAlive();

            _buttonForm.UpdateVisualState(_isLocked, _isBusy);

            int btnHeight = checkUpdatesRect.Height;
            // Exact Windows 11 Settings button proportions (matches "Check for updates" height & 8px gap)
            int btnWidth = Math.Max(124, (int)Math.Round(btnHeight * 3.85));
            int gap = isFallback ? 0 : Math.Max(8, (int)Math.Round(btnHeight * 0.25));

            // Keep right-side button footprint 100% fixed whether locked or unlocked so UI NEVER shifts
            Rectangle shieldRect = checkUpdatesRect;
            int minCheckWidth = Math.Max(136, (int)Math.Round(btnHeight * 4.2));
            if (!isFallback && shieldRect.Width < minCheckWidth)
            {
                int diff = minCheckWidth - shieldRect.Width;
                shieldRect = new Rectangle(shieldRect.Left - diff, shieldRect.Top, minCheckWidth, shieldRect.Height);
            }

            int anchorLeft = isFallback ? checkUpdatesRect.Left : shieldRect.Left;
            int btnX = anchorLeft - gap - btnWidth;
            int btnY = checkUpdatesRect.Top;

            IntPtr insertAfter = GetInsertAfterAboveSettings(settingsHwnd);

            Rectangle desiredBtnBounds = new Rectangle(btnX, btnY, btnWidth, btnHeight);
            bool btnMoved = (_buttonForm.Bounds != desiredBtnBounds);
            if (btnMoved)
            {
                _buttonForm.SetBounds(btnX, btnY, btnWidth, btnHeight);
            }
            if (!_buttonForm.Visible)
            {
                _buttonForm.ShowNoActivate();
                SetWindowPos(_buttonForm.Handle, insertAfter, btnX, btnY, btnWidth, btnHeight, SWP_NOACTIVATE | SWP_SHOWWINDOW);
            }
            else if (btnMoved || GetWindow(_buttonForm.Handle, GW_HWNDPREV) != insertAfter)
            {
                SetWindowPos(_buttonForm.Handle, insertAfter, btnX, btnY, btnWidth, btnHeight, SWP_NOACTIVATE);
            }

            if (_isLocked && !isFallback)
            {
                bool shieldMoved = (_shieldForm.Bounds != shieldRect);
                _shieldForm.PositionOver(shieldRect);
                if (!_shieldForm.Visible)
                {
                    _shieldForm.ShowNoActivate();
                    SetWindowPos(_shieldForm.Handle, insertAfter, shieldRect.Left, shieldRect.Top, shieldRect.Width, shieldRect.Height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
                }
                else if (shieldMoved)
                {
                    SetWindowPos(_shieldForm.Handle, insertAfter, shieldRect.Left, shieldRect.Top, shieldRect.Width, shieldRect.Height, SWP_NOACTIVATE);
                }
            }
            else
            {
                if (_shieldForm.Visible)
                    _shieldForm.Hide();
            }
        }

        private void HideOverlays()
        {
            _lastTargetRect = Rectangle.Empty;
            _lastSettingsWinRect = Rectangle.Empty;
            _ownedSettingsHwnd = IntPtr.Zero;
            if (_buttonForm != null && !_buttonForm.IsDisposed)
            {
                _buttonForm.DetachOwner();
                if (_buttonForm.Visible) _buttonForm.Hide();
            }
            if (_shieldForm != null && !_shieldForm.IsDisposed)
            {
                _shieldForm.DetachOwner();
                if (_shieldForm.Visible) _shieldForm.Hide();
            }
            if (_toastForm != null && !_toastForm.IsDisposed)
            {
                _toastForm.DetachOwner();
                if (_toastForm.Visible) _toastForm.Hide();
            }
        }

        private void SafeInvoke(Action action)
        {
            if (_disposed) return;
            try
            {
                if (_uiDispatcher.IsHandleCreated && _uiDispatcher.InvokeRequired)
                    _uiDispatcher.BeginInvoke(action);
                else
                    action();
            }
            catch { }
        }

        public void Dispose()
        {
            _disposed = true;
            try { _fastTrackTimer.Stop(); _fastTrackTimer.Dispose(); } catch { }
            try { _uiaScanTimer.Stop(); _uiaScanTimer.Dispose(); } catch { }
            try { if (_buttonForm != null && !_buttonForm.IsDisposed) _buttonForm.Dispose(); } catch { }
            try { if (_shieldForm != null && !_shieldForm.IsDisposed) _shieldForm.Dispose(); } catch { }
            try { if (_toastForm != null && !_toastForm.IsDisposed) _toastForm.Dispose(); } catch { }
            try { _uiDispatcher.Dispose(); } catch { }
        }
    }

    internal abstract class OwnedOverlayForm : Form
    {
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        private const int SW_SHOWNOACTIVATE = 4;

        protected OwnedOverlayForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = false; // Owned by Settings window directly — stays glued to Settings in Z-order!
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
                cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW
                return cp;
            }
        }

        public void AttachOwner(IntPtr ownerHwnd)
        {
            // No-op: Z-order is managed cleanly via SetWindowPos(GW_HWNDPREV) to avoid UWP/UIPI cross-process ownership issues
        }

        public void DetachOwner()
        {
            // No-op
        }

        public void ShowNoActivate()
        {
            ShowWindow(Handle, SW_SHOWNOACTIVATE);
            Visible = true;
        }
    }

    internal class OverlayButtonForm : OwnedOverlayForm
    {
        private bool _isLocked = true;
        private bool _isBusy = false;
        private bool _isHovered = false;
        private bool _isPressed = false;
        private Size _lastRegionSize = Size.Empty;

        public event EventHandler Clicked;

        public OverlayButtonForm()
        {
            Cursor = Cursors.Hand;
            BackColor = Color.FromArgb(92, 27, 34);
        }

        public void UpdateVisualState(bool isLocked, bool isBusy)
        {
            if (_isLocked == isLocked && _isBusy == isBusy) return;
            _isLocked = isLocked;
            _isBusy = isBusy;
            Invalidate();
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            UpdateRoundedRegion();
        }

        private static Font CreateWin11Font(float sizePt, FontStyle style)
        {
            // Use Windows 11's exact default system UI font ("Segoe UI Variable Text"), falling back to "Segoe UI"
            try
            {
                var f = new Font("Segoe UI Variable Text", sizePt, style, GraphicsUnit.Point);
                if (f.Name.IndexOf("Segoe UI Variable", StringComparison.OrdinalIgnoreCase) >= 0)
                    return f;
                f.Dispose();
            }
            catch { }
            return new Font("Segoe UI", sizePt, style, GraphicsUnit.Point);
        }

        private void UpdateRoundedRegion()
        {
            if (Width <= 0 || Height <= 0 || Size == _lastRegionSize) return;
            _lastRegionSize = Size;
            // Exact Windows 11 WinUI 3 standard button corner radius (~4px at 100% DPI)
            int radius = Math.Max(4, (int)Math.Round(Height * 0.13));
            using (GraphicsPath path = CreateRoundedRect(new Rectangle(0, 0, Width, Height), radius))
            {
                Region = new Region(path);
            }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            _isHovered = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _isHovered = false;
            _isPressed = false;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                _isPressed = true;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left && _isPressed)
            {
                _isPressed = false;
                Invalidate();
                if (ClientRectangle.Contains(e.Location) && Clicked != null)
                    Clicked(this, EventArgs.Empty);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            Color bg, border, topHighlight;
            string label;

            // Exact Windows 11 Fluent Dark Mode button palette & elevation borders
            if (_isBusy)
            {
                bg = Color.FromArgb(45, 45, 45);
                border = Color.FromArgb(62, 62, 62);
                topHighlight = Color.FromArgb(72, 72, 72);
                label = _isLocked ? "Unlocking..." : "Locking...";
            }
            else if (_isLocked)
            {
                // Native WinUI 3 dark critical surface (matches Windows 11 Fluent dark theme seamlessly)
                bg = _isPressed ? Color.FromArgb(62, 26, 29)
                   : _isHovered ? Color.FromArgb(98, 34, 40)
                   : Color.FromArgb(78, 28, 33);
                border = Color.FromArgb(128, 52, 60);
                topHighlight = Color.FromArgb(158, 72, 80);
                label = "Update: OFF";
            }
            else
            {
                // Native WinUI 3 dark success surface
                bg = _isPressed ? Color.FromArgb(20, 56, 39)
                   : _isHovered ? Color.FromArgb(30, 88, 60)
                   : Color.FromArgb(24, 72, 49);
                border = Color.FromArgb(46, 120, 84);
                topHighlight = Color.FromArgb(68, 148, 108);
                label = "Update: ON";
            }

            int radius = Math.Max(4, (int)Math.Round(Height * 0.13));
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);

            using (GraphicsPath path = CreateRoundedRect(rect, radius))
            using (SolidBrush brush = new SolidBrush(bg))
            using (Pen borderPen = new Pen(border, 1f))
            using (Pen topPen = new Pen(topHighlight, 1f))
            {
                g.FillPath(brush, path);
                g.DrawPath(borderPen, path);
                // Windows 11 Fluent ControlElevationBorderBrush subtle top-edge sheen
                g.DrawLine(topPen, radius, 0.5f, Width - 1 - radius, 0.5f);
            }

            float fontSize = Math.Max(8.5f, Height * 0.29f);
            using (Font font = CreateWin11Font(fontSize, FontStyle.Regular))
            using (SolidBrush textBrush = new SolidBrush(Color.White))
            {
                SizeF textSize = g.MeasureString(label, font);
                float iconSize = Height * 0.38f;
                float spacing = Height * 0.18f;
                float totalWidth = iconSize + spacing + textSize.Width;

                float startX = (Width - totalWidth) / 2f;
                float iconY = (Height - iconSize) / 2f;
                float textX = startX + iconSize + spacing;
                float textY = (Height - textSize.Height) / 2f;

                DrawPadlockIcon(g, startX, iconY, iconSize, _isLocked);
                g.DrawString(label, font, textBrush, textX, textY);
            }
        }

        private void DrawPadlockIcon(Graphics g, float x, float y, float size, bool locked)
        {
            using (Pen pen = new Pen(Color.White, Math.Max(1.3f, size * 0.11f)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;

                float bodyW = size * 0.78f;
                float bodyH = size * 0.54f;
                float bodyX = x + (size - bodyW) / 2f;
                float bodyY = y + size * 0.44f;

                using (GraphicsPath bodyPath = CreateRoundedRect(
                    new Rectangle((int)bodyX, (int)bodyY, (int)bodyW, (int)bodyH), 2))
                {
                    g.DrawPath(pen, bodyPath);
                }

                float shackleW = bodyW * 0.56f;
                float shackleH = size * 0.42f;
                float shackleX = x + (size - shackleW) / 2f;
                float shackleY = y + size * 0.08f;

                if (locked)
                {
                    g.DrawArc(pen, shackleX, shackleY, shackleW, shackleH, 180, 180);
                    g.DrawLine(pen, shackleX, shackleY + shackleH / 2f, shackleX, bodyY);
                    g.DrawLine(pen, shackleX + shackleW, shackleY + shackleH / 2f, shackleX + shackleW, bodyY);
                }
                else
                {
                    g.DrawArc(pen, shackleX, shackleY, shackleW, shackleH, 180, 145);
                    g.DrawLine(pen, shackleX, shackleY + shackleH / 2f, shackleX, bodyY);
                }

                float dotR = Math.Max(1.2f, size * 0.08f);
                using (SolidBrush dotBrush = new SolidBrush(Color.White))
                {
                    g.FillEllipse(dotBrush,
                        bodyX + bodyW / 2f - dotR,
                        bodyY + bodyH / 2f - dotR,
                        dotR * 2f, dotR * 2f);
                }
            }
        }

        private static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
        {
            int d = radius * 2;
            GraphicsPath path = new GraphicsPath();
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    internal class ClickShieldForm : OwnedOverlayForm
    {
        private Size _lastRegionSize = Size.Empty;
        public event EventHandler BlockedClick;

        public ClickShieldForm()
        {
            BackColor = Color.FromArgb(45, 45, 50);
            Opacity = 1.0;
            Cursor = Cursors.No;
        }

        public void PositionOver(Rectangle target)
        {
            if (Bounds != target)
            {
                SetBounds(target.Left, target.Top, target.Width, target.Height);
            }
            if (Size != _lastRegionSize && Width > 0 && Height > 0)
            {
                _lastRegionSize = Size;
                int radius = Math.Max(4, (int)Math.Round(target.Height * 0.13));
                int d = radius * 2;
                using (GraphicsPath path = new GraphicsPath())
                {
                    path.AddArc(0, 0, d, d, 180, 90);
                    path.AddArc(Width - d, 0, d, d, 270, 90);
                    path.AddArc(Width - d, Height - d, d, d, 0, 90);
                    path.AddArc(0, Height - d, d, d, 90, 90);
                    path.CloseFigure();
                    Region = new Region(path);
                }
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            // Exact Windows 11 Dark Mode Disabled Standard Button style (#2A2A2A fill, #383838 border, #7A7A7A text)
            int radius = Math.Max(4, (int)Math.Round(Height * 0.13));
            int d = radius * 2;
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);

            using (GraphicsPath path = new GraphicsPath())
            {
                path.AddArc(rect.X, rect.Y, d, d, 180, 90);
                path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
                path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
                path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
                path.CloseFigure();

                using (SolidBrush bg = new SolidBrush(Color.FromArgb(42, 42, 42)))
                using (Pen border = new Pen(Color.FromArgb(56, 56, 56), 1f))
                {
                    g.FillPath(bg, path);
                    g.DrawPath(border, path);
                }
            }

            string label = "Check for updates";
            float fontSize = Math.Max(8.5f, Height * 0.29f);
            Font font;
            try
            {
                font = new Font("Segoe UI Variable Text", fontSize, FontStyle.Regular, GraphicsUnit.Point);
                if (font.Name.IndexOf("Segoe UI Variable", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    font.Dispose();
                    font = new Font("Segoe UI", fontSize, FontStyle.Regular, GraphicsUnit.Point);
                }
            }
            catch
            {
                font = new Font("Segoe UI", fontSize, FontStyle.Regular, GraphicsUnit.Point);
            }

            using (font)
            using (SolidBrush textBrush = new SolidBrush(Color.FromArgb(122, 122, 122)))
            {
                SizeF sz = g.MeasureString(label, font);
                g.DrawString(label, font, textBrush, (Width - sz.Width) / 2f, (Height - sz.Height) / 2f);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (BlockedClick != null)
                BlockedClick(this, EventArgs.Empty);
        }
    }

    internal class ToastForm : OwnedOverlayForm
    {
        private string _message = "";
        private readonly System.Windows.Forms.Timer _hideTimer;

        public ToastForm()
        {
            BackColor = Color.FromArgb(40, 20, 24);
            _hideTimer = new System.Windows.Forms.Timer();
            _hideTimer.Interval = 2800;
            _hideTimer.Tick += (s, e) => { _hideTimer.Stop(); Hide(); };
        }

        public void ShowMessage(string message, Rectangle buttonRect, Rectangle targetRect)
        {
            _message = message;
            using (Graphics g = CreateGraphics())
            using (Font f = new Font("Segoe UI", 9f, FontStyle.Regular))
            {
                SizeF sz = g.MeasureString(_message, f);
                int w = (int)Math.Ceiling(sz.Width) + 28;
                int h = (int)Math.Ceiling(sz.Height) + 16;
                int x = Math.Max(10, targetRect.Right - w);
                int y = targetRect.Bottom + 8;
                SetBounds(x, y, w, h);
            }

            int d = 12;
            using (GraphicsPath path = new GraphicsPath())
            {
                path.AddArc(0, 0, d, d, 180, 90);
                path.AddArc(Width - d, 0, d, d, 270, 90);
                path.AddArc(Width - d, Height - d, d, d, 0, 90);
                path.AddArc(0, Height - d, d, d, 90, 90);
                path.CloseFigure();
                Region = new Region(path);
            }

            Invalidate();
            ShowNoActivate();
            _hideTimer.Stop();
            _hideTimer.Start();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using (Pen p = new Pen(Color.FromArgb(190, 75, 88), 1.2f))
            {
                e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
            }
            using (Font f = new Font("Segoe UI", 9f, FontStyle.Regular))
            using (SolidBrush b = new SolidBrush(Color.White))
            {
                e.Graphics.DrawString(_message, f, b, 14, 8);
            }
        }
    }
}
