using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace GoldTicker
{
    internal sealed class FloatingWindow : IDisposable
    {
        public const string WindowClassName = "GoldTickerFloatingWindow_v1";
        public const string WindowTitle = "GoldTicker 实时金价";

        private const int LogicalDualWidth = 238;
        private const int LogicalDualHeight = 96;
        private const int LogicalCompactWidth = 200;
        private const int LogicalCompactHeight = 38;
        private const int LogicalTrendSectionHeight = 42; // 双行模式下内嵌“今日走势”行的高度（仅分隔线 + 迷你图，无行头）
        private const int LogicalShadowPad = 6;
        private const int SnapEdgeDistance = 12;

        private static readonly IntPtr TimerFlashId = new IntPtr(101);
        private static readonly IntPtr TimerTrimId = new IntPtr(102);
        private static readonly IntPtr TimerTrendRefreshId = new IntPtr(103); // 走势数据周期拉取（30s）

        // Native menu command IDs
        private const uint CmdInstBase = 1000;      // 1000..1005
        private const uint CmdModeDual = 1100;
        private const uint CmdModeCompact = 1101;
        private const uint CmdThemeBase = 1200;     // 1200..1202
        private const uint CmdColorRedUp = 1300;
        private const uint CmdColorGreenUp = 1301;
        private const uint CmdOpacity100 = 1400;
        private const uint CmdOpacity90 = 1401;
        private const uint CmdOpacity80 = 1402;
        private const uint CmdOpacity65 = 1403;
        private const uint CmdOpacity50 = 1404;
        private const uint CmdRefresh3 = 1500;
        private const uint CmdRefresh5 = 1501;
        private const uint CmdRefresh10 = 1502;
        private const uint CmdRefresh30 = 1503;
        private const uint CmdToggleTopMost = 1600;
        private const uint CmdToggleClickThrough = 1601;
        private const uint CmdToggleAutoStart = 1602;
        private const uint CmdToggleChart = 1120;
        private const uint CmdRefreshNow = 1700;
        private const uint CmdToggleVisible = 1701;
        private const uint CmdResetPosition = 1702;
        private const uint CmdExit = 1999;

        private readonly AppConfig _config;
        private readonly GoldDataService _service;
        private readonly Action _onRequestRefresh;
        private readonly Action<int> _onIntervalChanged;
        private readonly NativeMethods.WndProcDelegate _wndProcKeepAlive;
        private readonly uint _taskbarCreatedMsg;

        private IntPtr _hwnd;
        private IntPtr _trayIconHandle;
        private bool _trayAdded;
        private bool _isVisible = true;
        private bool _isHover;
        private bool _trackingLeave;
        private bool _isDragging;
        private bool _dragMoved;
        private NativeMethods.POINT _dragStartCursor;
        private NativeMethods.POINT _dragStartWindow;

        private int _dpi = 96;
        private int _winX;
        private int _winY;
        private int _winWidth;
        private int _winHeight;

        private int _flashDirection;
        private GoldSnapshot _snapshot;
        private readonly object _snapshotLock = new object();
        private GoldSnapshot _pendingSnapshot;

        // 今日分时走势（内嵌行）
        private IntradayTrend _trend;
        private string _trendError;
        private bool _trendLoading;
        private GoldInstrument _trendInstrument = (GoldInstrument)(-1);
        private int _trendLastFetchTick = -100000;
        private int _trendFetching;
        private readonly object _trendPendingLock = new object();
        private IntradayTrend _trendPending;
        private string _trendPendingError;
        private GoldInstrument _trendPendingInstrument;
        private int _trendHoverIndex = -1;
        private RectangleF _trendPlotRect; // 逻辑坐标（窗口位图基准），渲染时刷新
        private bool _trendPlotValid;
        private double _trendYMin;
        private double _trendYMax;
        private bool _trendHasScale;

        // Native EDIT control: caret, arrow keys, selection highlight, Enter/Esc handled natively
        private const string GramsEditClassName = "GoldTickerGramsEdit_v1";
        private IntPtr _editHolder;
        private IntPtr _editBox;
        private IntPtr _editOldProc;
        private IntPtr _editBgBrush;
        private IntPtr _editBorderBrush;
        private IntPtr _editFont;
        private bool _editActive;
        private readonly NativeMethods.WndProcDelegate _editHolderProcKeepAlive;
        private readonly NativeMethods.WndProcDelegate _editBoxProcKeepAlive;

        // Cached fonts per DPI
        private int _cachedFontDpi;
        private Font _fontMainPrice;
        private Font _fontCompactPrice;
        private Font _fontBadge;
        private Font _fontSubPrice;
        private Font _fontLabel;
        private Font _fontTiny;
        private Font _fontMicro;

        private bool _disposed;

        public IntPtr Handle
        {
            get { return _hwnd; }
        }

        public FloatingWindow(AppConfig config, GoldDataService service, Action onRequestRefresh, Action<int> onIntervalChanged)
        {
            _config = config;
            _service = service;
            _onRequestRefresh = onRequestRefresh;
            _onIntervalChanged = onIntervalChanged;
            _wndProcKeepAlive = new NativeMethods.WndProcDelegate(WndProc);
            _editHolderProcKeepAlive = new NativeMethods.WndProcDelegate(GramsHolderProc);
            _editBoxProcKeepAlive = new NativeMethods.WndProcDelegate(GramsBoxProc);
            _taskbarCreatedMsg = NativeMethods.RegisterWindowMessage("TaskbarCreated");
            _snapshot = new GoldSnapshot();
        }

        public bool Create()
        {
            IntPtr hInstance = NativeMethods.GetModuleHandle(null);
            NativeMethods.WNDCLASSEX wc = new NativeMethods.WNDCLASSEX();
            wc.cbSize = (uint)Marshal.SizeOf(typeof(NativeMethods.WNDCLASSEX));
            wc.style = NativeMethods.CS_DBLCLKS;
            wc.lpfnWndProc = _wndProcKeepAlive;
            wc.hInstance = hInstance;
            wc.hCursor = NativeMethods.LoadCursor(IntPtr.Zero, new IntPtr(NativeMethods.IDC_ARROW));
            wc.lpszClassName = WindowClassName;

            ushort atom = NativeMethods.RegisterClassEx(ref wc);
            if (atom == 0)
            {
                return false;
            }

            uint exStyle = NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
            if (_config.AlwaysOnTop) exStyle |= NativeMethods.WS_EX_TOPMOST;
            if (_config.ClickThrough) exStyle |= NativeMethods.WS_EX_TRANSPARENT;

            _hwnd = NativeMethods.CreateWindowEx(
                exStyle,
                WindowClassName,
                WindowTitle,
                NativeMethods.WS_POPUP,
                0, 0, 250, 90,
                IntPtr.Zero,
                IntPtr.Zero,
                hInstance,
                IntPtr.Zero);

            if (_hwnd == IntPtr.Zero)
            {
                return false;
            }

            _dpi = NativeMethods.GetWindowDpi(_hwnd);
            RecalcWindowSize();
            InitWindowPosition();
            AddOrUpdateTrayIcon(true);
            Render();

            NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_SHOWNOACTIVATE);
            ApplyTopMostAndExStyles();
            NativeMethods.SetTimer(_hwnd, TimerTrimId, 2500, IntPtr.Zero);
            NativeMethods.SetTimer(_hwnd, TimerTrendRefreshId, 30000, IntPtr.Zero);
            BeginTrendFetch();
            return true;
        }

        public void PostSnapshotUpdate(GoldSnapshot snap)
        {
            if (_hwnd == IntPtr.Zero || snap == null) return;
            lock (_snapshotLock)
            {
                _pendingSnapshot = snap;
            }
            NativeMethods.PostMessage(_hwnd, NativeMethods.WM_APP_DATA_UPDATED, IntPtr.Zero, IntPtr.Zero);
        }

        private bool TrendWanted
        {
            get { return _config.ShowTrendChart && !_config.CompactMode; }
        }

        private void RecalcWindowSize()
        {
            float scale = _dpi / 96.0f;
            int cardW = _config.CompactMode ? LogicalCompactWidth : LogicalDualWidth;
            int cardH = _config.CompactMode
                ? LogicalCompactHeight
                : LogicalDualHeight + (TrendWanted ? LogicalTrendSectionHeight : 0);
            _winWidth = (int)Math.Round((cardW + LogicalShadowPad * 2) * scale);
            _winHeight = (int)Math.Round((cardH + LogicalShadowPad * 2) * scale);
        }

        private void InitWindowPosition()
        {
            NativeMethods.RECT work = GetWorkAreaForPoint(
                _config.HasSavedPosition ? new NativeMethods.POINT(_config.WindowX, _config.WindowY) : new NativeMethods.POINT(0, 0));

            if (_config.HasSavedPosition)
            {
                _winX = _config.WindowX;
                _winY = _config.WindowY;
                ClampPositionToWorkArea(work);
            }
            else
            {
                int margin = (int)Math.Round(18 * (_dpi / 96.0f));
                _winX = work.Right - _winWidth - margin;
                _winY = work.Top + margin;
            }
        }

        private void ResetWindowPosition()
        {
            NativeMethods.RECT work = GetWorkAreaForPoint(new NativeMethods.POINT(0, 0));
            int margin = (int)Math.Round(18 * (_dpi / 96.0f));
            _winX = work.Right - _winWidth - margin;
            _winY = work.Top + margin;
            _config.WindowX = _winX;
            _config.WindowY = _winY;
            _config.HasSavedPosition = true;
            _config.Save();
            Render();
        }

        private void ClampPositionToWorkArea(NativeMethods.RECT work)
        {
            int pad = (int)Math.Round(LogicalShadowPad * (_dpi / 96.0f));
            if (_winX + _winWidth - pad > work.Right) _winX = work.Right - _winWidth + pad;
            if (_winY + _winHeight - pad > work.Bottom) _winY = work.Bottom - _winHeight + pad;
            if (_winX + pad < work.Left) _winX = work.Left - pad;
            if (_winY + pad < work.Top) _winY = work.Top - pad;
        }

        private static NativeMethods.RECT GetWorkAreaForPoint(NativeMethods.POINT pt)
        {
            IntPtr hMon = NativeMethods.MonitorFromPoint(pt, NativeMethods.MONITOR_DEFAULTTONEAREST);
            NativeMethods.MONITORINFO mi = new NativeMethods.MONITORINFO();
            mi.cbSize = (uint)Marshal.SizeOf(typeof(NativeMethods.MONITORINFO));
            if (hMon != IntPtr.Zero && NativeMethods.GetMonitorInfo(hMon, ref mi))
            {
                return mi.rcWork;
            }
            NativeMethods.RECT fallback = new NativeMethods.RECT();
            fallback.Left = 0;
            fallback.Top = 0;
            fallback.Right = 1920;
            fallback.Bottom = 1040;
            return fallback;
        }

        private void ApplyTopMostAndExStyles()
        {
            if (_hwnd == IntPtr.Zero) return;
            long style = NativeMethods.GetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            style |= NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
            if (_config.ClickThrough)
            {
                style |= NativeMethods.WS_EX_TRANSPARENT;
            }
            else
            {
                style &= ~((long)NativeMethods.WS_EX_TRANSPARENT);
            }
            NativeMethods.SetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(style));

            IntPtr insertAfter = _config.AlwaysOnTop ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_NOTOPMOST;
            NativeMethods.SetWindowPos(
                _hwnd,
                insertAfter,
                _winX,
                _winY,
                _winWidth,
                _winHeight,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);
        }

        private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (_taskbarCreatedMsg != 0 && msg == _taskbarCreatedMsg)
            {
                _trayAdded = false;
                AddOrUpdateTrayIcon(true);
                return IntPtr.Zero;
            }

            switch (msg)
            {
                case NativeMethods.WM_ERASEBKGND:
                    return new IntPtr(1);

                case NativeMethods.WM_APP_DATA_UPDATED:
                    HandleDataUpdated();
                    return IntPtr.Zero;

                case NativeMethods.WM_APP_TREND_UPDATED:
                    ApplyTrendUpdate();
                    return IntPtr.Zero;

                case NativeMethods.WM_APP_SHOW_EXISTING:
                    ShowAndBringToFront();
                    return IntPtr.Zero;

                case NativeMethods.WM_APP_TRAY:
                    HandleTrayMessage((uint)lParam.ToInt64() & 0xFFFF);
                    return IntPtr.Zero;

                case NativeMethods.WM_LBUTTONDOWN:
                    if (!_config.ClickThrough)
                    {
                        if (_editActive)
                        {
                            if (TryHitHoldGramsArea())
                            {
                                return IntPtr.Zero; // 编辑中点击输入框区域：不提交、不拖动
                            }
                            CommitGrams();
                        }
                        NativeMethods.POINT pt;
                        NativeMethods.GetCursorPos(out pt);
                        _isDragging = true;
                        _dragMoved = false;
                        _dragStartCursor = pt;
                        _dragStartWindow = new NativeMethods.POINT(_winX, _winY);
                        NativeMethods.SetCapture(hWnd);
                    }
                    return IntPtr.Zero;

                case NativeMethods.WM_MOUSEMOVE:
                    if (_isDragging)
                    {
                        NativeMethods.POINT pt;
                        NativeMethods.GetCursorPos(out pt);
                        int dx = pt.X - _dragStartCursor.X;
                        int dy = pt.Y - _dragStartCursor.Y;
                        if (!_dragMoved && (Math.Abs(dx) > 3 || Math.Abs(dy) > 3))
                        {
                            _dragMoved = true;
                        }
                        if (_dragMoved)
                        {
                            MoveWithEdgeSnap(_dragStartWindow.X + dx, _dragStartWindow.Y + dy);
                        }
                    }
                    else
                    {
                        bool wasHover = _isHover;
                        if (!_trackingLeave)
                        {
                            _trackingLeave = true;
                            _isHover = true;
                            NativeMethods.TRACKMOUSEEVENT tme = new NativeMethods.TRACKMOUSEEVENT();
                            tme.cbSize = (uint)Marshal.SizeOf(typeof(NativeMethods.TRACKMOUSEEVENT));
                            tme.dwFlags = NativeMethods.TME_LEAVE;
                            tme.hwndTrack = hWnd;
                            NativeMethods.TrackMouseEvent(ref tme);
                        }
                        bool trendChanged = UpdateTrendHover();
                        if (!wasHover || trendChanged)
                        {
                            Render();
                        }
                    }
                    return IntPtr.Zero;

                case NativeMethods.WM_LBUTTONUP:
                    if (_isDragging)
                    {
                        _isDragging = false;
                        NativeMethods.ReleaseCapture();
                        if (_dragMoved)
                        {
                            _config.WindowX = _winX;
                            _config.WindowY = _winY;
                            _config.HasSavedPosition = true;
                            _config.Save();
                        }
                    }
                    return IntPtr.Zero;

                case NativeMethods.WM_LBUTTONDBLCLK:
                    if (!_config.ClickThrough)
                    {
                        if (TryHitHoldGramsArea())
                        {
                            if (_editActive) return IntPtr.Zero; // 已在编辑
                            _isDragging = false;
                            NativeMethods.ReleaseCapture();
                            BeginEditGrams(); // 双击克数区域进入编辑
                            return IntPtr.Zero;
                        }
                        ToggleCompactMode();
                    }
                    return IntPtr.Zero;

                case NativeMethods.WM_RBUTTONUP:
                    ShowContextMenu();
                    return IntPtr.Zero;

                case NativeMethods.WM_MOUSELEAVE:
                    _trackingLeave = false;
                    bool needRender = false;
                    if (_isHover)
                    {
                        _isHover = false;
                        needRender = true;
                    }
                    if (_trendHoverIndex != -1)
                    {
                        _trendHoverIndex = -1;
                        needRender = true;
                    }
                    if (needRender)
                    {
                        Render();
                    }
                    return IntPtr.Zero;

                case NativeMethods.WM_TIMER:
                    if (wParam == TimerFlashId)
                    {
                        NativeMethods.KillTimer(hWnd, TimerFlashId);
                        if (_flashDirection != 0)
                        {
                            _flashDirection = 0;
                            Render();
                        }
                    }
                    else if (wParam == TimerTrimId)
                    {
                        NativeMethods.KillTimer(hWnd, TimerTrimId);
                        NativeMethods.TrimWorkingSet();
                    }
                    else if (wParam == TimerTrendRefreshId)
                    {
                        bool stale = (Environment.TickCount - _trendLastFetchTick) > 20000;
                        if (TrendWanted && !_trendLoading &&
                            (stale || _trendInstrument != _config.PrimaryInstrument || (_trend == null && _trendError != null)))
                        {
                            BeginTrendFetch();
                        }
                    }
                    return IntPtr.Zero;

                case NativeMethods.WM_DPICHANGED:
                    int newDpi = (int)(wParam.ToInt64() & 0xFFFF);
                    if (newDpi >= 72 && newDpi <= 480 && newDpi != _dpi)
                    {
                        _dpi = newDpi;
                        RecalcWindowSize();
                        ClampPositionToWorkArea(GetWorkAreaForPoint(new NativeMethods.POINT(_winX, _winY)));
                        ApplyTopMostAndExStyles();
                        Render();
                    }
                    return IntPtr.Zero;

                case NativeMethods.WM_DISPLAYCHANGE:
                    ClampPositionToWorkArea(GetWorkAreaForPoint(new NativeMethods.POINT(_winX, _winY)));
                    Render();
                    return IntPtr.Zero;

                case NativeMethods.WM_CLOSE:
                    NativeMethods.DestroyWindow(hWnd);
                    return IntPtr.Zero;

                case NativeMethods.WM_DESTROY:
                    DestroyGramsEditor();
                    RemoveTrayIcon();
                    NativeMethods.KillTimer(hWnd, TimerTrendRefreshId);
                    DisposeFonts();
                    NativeMethods.PostQuitMessage(0);
                    return IntPtr.Zero;
            }

            return NativeMethods.DefWindowProc(hWnd, msg, wParam, lParam);
        }

        private void MoveWithEdgeSnap(int rawX, int rawY)
        {
            int centerX = rawX + _winWidth / 2;
            int centerY = rawY + _winHeight / 2;
            NativeMethods.RECT work = GetWorkAreaForPoint(new NativeMethods.POINT(centerX, centerY));
            int pad = (int)Math.Round(LogicalShadowPad * (_dpi / 96.0f));
            int snap = (int)Math.Round(SnapEdgeDistance * (_dpi / 96.0f));

            int x = rawX;
            int y = rawY;

            if (Math.Abs((x + pad) - work.Left) <= snap) x = work.Left - pad;
            else if (Math.Abs((x + _winWidth - pad) - work.Right) <= snap) x = work.Right - _winWidth + pad;

            if (Math.Abs((y + pad) - work.Top) <= snap) y = work.Top - pad;
            else if (Math.Abs((y + _winHeight - pad) - work.Bottom) <= snap) y = work.Bottom - _winHeight + pad;

            _winX = x;
            _winY = y;
            NativeMethods.SetWindowPos(
                _hwnd,
                IntPtr.Zero,
                _winX,
                _winY,
                0,
                0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        }

        private void HandleDataUpdated()
        {
            GoldSnapshot incoming;
            lock (_snapshotLock)
            {
                incoming = _pendingSnapshot;
                _pendingSnapshot = null;
            }
            if (incoming == null) return;

            _snapshot = incoming;
            GoldQuote primary = _snapshot.GetQuote(_config.PrimaryInstrument);
            if (primary.IsValid && primary.TickDirection != 0)
            {
                _flashDirection = primary.TickDirection;
                NativeMethods.KillTimer(_hwnd, TimerFlashId);
                NativeMethods.SetTimer(_hwnd, TimerFlashId, 650, IntPtr.Zero);
            }

            AddOrUpdateTrayIcon(false);
            if (_isVisible)
            {
                Render();
            }
        }

        private void HandleTrayMessage(uint mouseMsg)
        {
            if (mouseMsg == NativeMethods.WM_RBUTTONUP)
            {
                ShowContextMenu();
            }
            else if (mouseMsg == NativeMethods.WM_LBUTTONUP || mouseMsg == NativeMethods.WM_LBUTTONDBLCLK)
            {
                ShowAndBringToFront();
            }
        }

        private void ShowAndBringToFront()
        {
            _isVisible = true;
            NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_SHOWNOACTIVATE);
            ApplyTopMostAndExStyles();
            Render();
        }

        private void ToggleCompactMode()
        {
            int oldRight = _winX + _winWidth;
            _config.CompactMode = !_config.CompactMode;
            RecalcWindowSize();
            // Keep right edge anchored if window is on the right half of the monitor
            NativeMethods.RECT work = GetWorkAreaForPoint(new NativeMethods.POINT(_winX, _winY));
            if (_winX + (_winWidth / 2) > (work.Left + work.Right) / 2)
            {
                _winX = oldRight - _winWidth;
            }
            ClampPositionToWorkArea(work);
            _config.WindowX = _winX;
            _config.WindowY = _winY;
            _config.HasSavedPosition = true;
            _config.Save();
            Render();
            BeginTrendFetch(); // 切回双行时若走势陈旧则拉取
        }

        private void ShowContextMenu()
        {
            IntPtr hMenu = NativeMethods.CreatePopupMenu();
            if (hMenu == IntPtr.Zero) return;

            IntPtr hSubInst = NativeMethods.CreatePopupMenu();
            IntPtr hSubTheme = NativeMethods.CreatePopupMenu();
            IntPtr hSubOpacity = NativeMethods.CreatePopupMenu();
            IntPtr hSubRefresh = NativeMethods.CreatePopupMenu();

            try
            {
                // Header status line
                string header = BuildMenuStatusHeader();
                NativeMethods.AppendMenu(hMenu, NativeMethods.MF_STRING | NativeMethods.MF_GRAYED, UIntPtr.Zero, header);
                NativeMethods.AppendMenu(hMenu, NativeMethods.MF_SEPARATOR, UIntPtr.Zero, null);

                // Instrument submenu
                AppendCheckItem(hSubInst, CmdInstBase + 0, "黄金9999 (Au99.99 · ¥/g)", _config.PrimaryInstrument == GoldInstrument.Au9999);
                AppendCheckItem(hSubInst, CmdInstBase + 1, "黄金T+D (Au(T+D) · ¥/g)", _config.PrimaryInstrument == GoldInstrument.AuTd);
                AppendCheckItem(hSubInst, CmdInstBase + 2, "沪金主连 (AU · ¥/g)", _config.PrimaryInstrument == GoldInstrument.ShfeAu);
                AppendCheckItem(hSubInst, CmdInstBase + 3, "国际伦敦金 (XAU/USD · $/oz)", _config.PrimaryInstrument == GoldInstrument.XauUsd);
                AppendCheckItem(hSubInst, CmdInstBase + 4, "国际折算金价 (24h · ¥/g)", _config.PrimaryInstrument == GoldInstrument.XauCnyGram);
                AppendCheckItem(hSubInst, CmdInstBase + 5, "COMEX 黄金期货 ($/oz)", _config.PrimaryInstrument == GoldInstrument.ComexGc);
                NativeMethods.AppendMenu(hMenu, NativeMethods.MF_POPUP, (UIntPtr)(ulong)hSubInst.ToInt64(), "显示品种");

                // 今日走势行
                AppendCheckItem(hMenu, CmdToggleChart, "今日走势（悬浮看价格）", _config.ShowTrendChart);

                // Mode
                AppendCheckItem(hMenu, CmdModeDual, "双行模式（国内+国际）", !_config.CompactMode);
                AppendCheckItem(hMenu, CmdModeCompact, "极简胶囊（双击可切换）", _config.CompactMode);
                NativeMethods.AppendMenu(hMenu, NativeMethods.MF_SEPARATOR, UIntPtr.Zero, null);

                // Theme submenu
                AppendCheckItem(hSubTheme, CmdThemeBase + 0, "深色磨砂", _config.Theme == WidgetTheme.DarkFrost);
                AppendCheckItem(hSubTheme, CmdThemeBase + 1, "黑金典雅", _config.Theme == WidgetTheme.BlackGold);
                AppendCheckItem(hSubTheme, CmdThemeBase + 2, "浅色简约", _config.Theme == WidgetTheme.LightClean);
                NativeMethods.AppendMenu(hMenu, NativeMethods.MF_POPUP, (UIntPtr)(ulong)hSubTheme.ToInt64(), "外观主题");

                // Color convention
                AppendCheckItem(hMenu, CmdColorRedUp, "红涨绿跌（国内习惯）", _config.RedUpGreenDown);
                AppendCheckItem(hMenu, CmdColorGreenUp, "绿涨红跌（国际习惯）", !_config.RedUpGreenDown);

                // Opacity submenu
                AppendCheckItem(hSubOpacity, CmdOpacity100, "100%（不透明）", _config.Opacity >= 250);
                AppendCheckItem(hSubOpacity, CmdOpacity90, "92%（推荐）", _config.Opacity >= 220 && _config.Opacity < 250);
                AppendCheckItem(hSubOpacity, CmdOpacity80, "80%", _config.Opacity >= 190 && _config.Opacity < 220);
                AppendCheckItem(hSubOpacity, CmdOpacity65, "65%", _config.Opacity >= 150 && _config.Opacity < 190);
                AppendCheckItem(hSubOpacity, CmdOpacity50, "50%", _config.Opacity < 150);
                NativeMethods.AppendMenu(hMenu, NativeMethods.MF_POPUP, (UIntPtr)(ulong)hSubOpacity.ToInt64(), "不透明度");

                // Refresh submenu
                AppendCheckItem(hSubRefresh, CmdRefresh3, "每 3 秒", _config.RefreshSeconds == 3);
                AppendCheckItem(hSubRefresh, CmdRefresh5, "每 5 秒（默认）", _config.RefreshSeconds == 5);
                AppendCheckItem(hSubRefresh, CmdRefresh10, "每 10 秒", _config.RefreshSeconds == 10);
                AppendCheckItem(hSubRefresh, CmdRefresh30, "每 30 秒", _config.RefreshSeconds == 30);
                NativeMethods.AppendMenu(hMenu, NativeMethods.MF_POPUP, (UIntPtr)(ulong)hSubRefresh.ToInt64(), "刷新频率");

                NativeMethods.AppendMenu(hMenu, NativeMethods.MF_SEPARATOR, UIntPtr.Zero, null);

                AppendCheckItem(hMenu, CmdToggleTopMost, "窗口始终置顶", _config.AlwaysOnTop);
                AppendCheckItem(hMenu, CmdToggleClickThrough, "鼠标穿透（可从托盘关闭）", _config.ClickThrough);
                AppendCheckItem(hMenu, CmdToggleAutoStart, "开机自动启动", AppConfig.IsAutoStartEnabled());

                NativeMethods.AppendMenu(hMenu, NativeMethods.MF_SEPARATOR, UIntPtr.Zero, null);
                NativeMethods.AppendMenu(hMenu, NativeMethods.MF_STRING, new UIntPtr(CmdRefreshNow), "立即刷新行情");
                NativeMethods.AppendMenu(hMenu, NativeMethods.MF_STRING, new UIntPtr(CmdToggleVisible), _isVisible ? "隐藏悬浮窗" : "显示悬浮窗");
                NativeMethods.AppendMenu(hMenu, NativeMethods.MF_STRING, new UIntPtr(CmdResetPosition), "重置到右上角");
                NativeMethods.AppendMenu(hMenu, NativeMethods.MF_SEPARATOR, UIntPtr.Zero, null);
                NativeMethods.AppendMenu(hMenu, NativeMethods.MF_STRING, new UIntPtr(CmdExit), "退出 GoldTicker");

                NativeMethods.POINT pt;
                NativeMethods.GetCursorPos(out pt);
                NativeMethods.SetForegroundWindow(_hwnd);
                uint cmd = NativeMethods.TrackPopupMenuEx(
                    hMenu,
                    NativeMethods.TPM_RIGHTBUTTON | NativeMethods.TPM_RETURNCMD | NativeMethods.TPM_NONOTIFY,
                    pt.X,
                    pt.Y,
                    _hwnd,
                    IntPtr.Zero);
                NativeMethods.PostMessage(_hwnd, 0, IntPtr.Zero, IntPtr.Zero);

                if (cmd != 0)
                {
                    ExecuteMenuCommand(cmd);
                }
            }
            finally
            {
                NativeMethods.DestroyMenu(hMenu);
            }
        }

        private string BuildMenuStatusHeader()
        {
            if (_snapshot == null || _snapshot.Health == DataHealth.Connecting)
            {
                return "正在连接实时金价数据源...";
            }
            string timeText = _snapshot.UpdatedAt != DateTime.MinValue ? _snapshot.UpdatedAt.ToString("HH:mm:ss") : "--:--:--";
            if (_snapshot.Health == DataHealth.Offline)
            {
                return "离线重试中 · 上次更新 " + timeText;
            }
            string src = string.IsNullOrEmpty(_snapshot.SourceName) ? "实时源" : _snapshot.SourceName;
            return string.Format("数据源: {0} · 更新 {1}", src, timeText);
        }

        private static void AppendCheckItem(IntPtr hMenu, uint cmdId, string text, bool isChecked)
        {
            uint flags = NativeMethods.MF_STRING | (isChecked ? NativeMethods.MF_CHECKED : NativeMethods.MF_UNCHECKED);
            NativeMethods.AppendMenu(hMenu, flags, new UIntPtr(cmdId), text);
        }

        private void ExecuteMenuCommand(uint cmd)
        {
            if (cmd >= CmdInstBase && cmd <= CmdInstBase + 5)
            {
                _config.PrimaryInstrument = (GoldInstrument)(int)(cmd - CmdInstBase);
                _config.Save();
                AddOrUpdateTrayIcon(false);
                Render();
                BeginTrendFetch();
                return;
            }

            if (cmd >= CmdThemeBase && cmd <= CmdThemeBase + 2)
            {
                _config.Theme = (WidgetTheme)(int)(cmd - CmdThemeBase);
                _config.Save();
                Render();
                return;
            }

            switch (cmd)
            {
                case CmdModeDual:
                    if (_config.CompactMode) ToggleCompactMode();
                    break;
                case CmdModeCompact:
                    if (!_config.CompactMode) ToggleCompactMode();
                    break;
                case CmdToggleChart:
                    _config.ShowTrendChart = !_config.ShowTrendChart;
                    _config.Save();
                    RecalcWindowSize();
                    ClampPositionToWorkArea(GetWorkAreaForPoint(new NativeMethods.POINT(_winX, _winY)));
                    ApplyTopMostAndExStyles();
                    Render();
                    BeginTrendFetch();
                    break;
                case CmdColorRedUp:
                    _config.RedUpGreenDown = true;
                    _config.Save();
                    Render();
                    break;
                case CmdColorGreenUp:
                    _config.RedUpGreenDown = false;
                    _config.Save();
                    Render();
                    break;
                case CmdOpacity100: SetOpacity(255); break;
                case CmdOpacity90: SetOpacity(235); break;
                case CmdOpacity80: SetOpacity(204); break;
                case CmdOpacity65: SetOpacity(166); break;
                case CmdOpacity50: SetOpacity(128); break;
                case CmdRefresh3: SetRefreshInterval(3); break;
                case CmdRefresh5: SetRefreshInterval(5); break;
                case CmdRefresh10: SetRefreshInterval(10); break;
                case CmdRefresh30: SetRefreshInterval(30); break;
                case CmdToggleTopMost:
                    _config.AlwaysOnTop = !_config.AlwaysOnTop;
                    _config.Save();
                    ApplyTopMostAndExStyles();
                    break;
                case CmdToggleClickThrough:
                    _config.ClickThrough = !_config.ClickThrough;
                    _config.Save();
                    ApplyTopMostAndExStyles();
                    Render();
                    break;
                case CmdToggleAutoStart:
                    AppConfig.SetAutoStart(!AppConfig.IsAutoStartEnabled());
                    break;
                case CmdRefreshNow:
                    if (_onRequestRefresh != null) _onRequestRefresh();
                    BeginTrendFetch();
                    break;
                case CmdToggleVisible:
                    _isVisible = !_isVisible;
                    NativeMethods.ShowWindow(_hwnd, _isVisible ? NativeMethods.SW_SHOWNOACTIVATE : NativeMethods.SW_HIDE);
                    if (_isVisible) Render();
                    break;
                case CmdResetPosition:
                    ResetWindowPosition();
                    break;
                case CmdExit:
                    NativeMethods.DestroyWindow(_hwnd);
                    break;
            }
        }

        private bool TryHitHoldGramsArea()
        {
            if (_config.CompactMode || _hwnd == IntPtr.Zero) return false;

            NativeMethods.POINT pt;
            NativeMethods.GetCursorPos(out pt);
            float s = _dpi / 96.0f;
            int relX = pt.X - _winX;
            int relY = pt.Y - _winY;

            float x0 = (LogicalShadowPad + 13.0f) * s;
            float x1 = (LogicalShadowPad + 13.0f + 128.0f) * s;
            float y0 = (LogicalShadowPad + 74.5f) * s;
            float y1 = (LogicalShadowPad + 91.5f) * s;

            return relX >= x0 && relX <= x1 && relY >= y0 && relY <= y1;
        }

        private void BeginEditGrams()
        {
            if (_editActive) return;
            EnsureGramsEditor();
            if (_editHolder == IntPtr.Zero || _editBox == IntPtr.Zero) return;

            _editActive = true;
            RecreateGramsBrushes();
            EnsureEditFont();

            float s = _dpi / 96.0f;
            int ex = _winX + (int)Math.Round((LogicalShadowPad + 12.0f) * s);
            int ey = _winY + (int)Math.Round((LogicalShadowPad + 72.5f) * s);
            int ew = (int)Math.Round(138.0f * s);
            int eh = (int)Math.Round(21.0f * s);
            NativeMethods.SetWindowPos(_editHolder, NativeMethods.HWND_TOPMOST, ex, ey, ew, eh, NativeMethods.SWP_NOACTIVATE);
            NativeMethods.SetWindowPos(_editBox, IntPtr.Zero, 2, 2, ew - 4, eh - 4, NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);

            NativeMethods.SetWindowText(_editBox, _config.HoldGrams > 0 ? FormatGrams(_config.HoldGrams) : "");
            NativeMethods.ShowWindow(_editHolder, NativeMethods.SW_SHOWNA);
            NativeMethods.SetForegroundWindow(_editHolder);
            NativeMethods.SetFocus(_editBox);
            NativeMethods.SendMessage(_editBox, NativeMethods.EM_SETSEL, IntPtr.Zero, (IntPtr)(-1)); // select all
        }

        private void EnsureGramsEditor()
        {
            if (_editHolder != IntPtr.Zero) return;
            IntPtr hInstance = NativeMethods.GetModuleHandle(null);
            NativeMethods.WNDCLASSEX wc = new NativeMethods.WNDCLASSEX();
            wc.cbSize = (uint)Marshal.SizeOf(typeof(NativeMethods.WNDCLASSEX));
            wc.lpfnWndProc = _editHolderProcKeepAlive;
            wc.hInstance = hInstance;
            wc.hCursor = NativeMethods.LoadCursor(IntPtr.Zero, new IntPtr(NativeMethods.IDC_ARROW));
            wc.lpszClassName = GramsEditClassName;
            NativeMethods.RegisterClassEx(ref wc);

            _editHolder = NativeMethods.CreateWindowEx(
                NativeMethods.WS_EX_TOPMOST | NativeMethods.WS_EX_TOOLWINDOW,
                GramsEditClassName,
                "",
                NativeMethods.WS_POPUP,
                0, 0, 10, 10,
                IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);
            if (_editHolder == IntPtr.Zero) return;

            uint editStyle = (uint)(NativeMethods.WS_CHILD | NativeMethods.ES_AUTOHSCROLL) | NativeMethods.WS_VISIBLE;
            // 用 ANSI 版创建：内容仅为数字（ASCII），与委托 thunk 的 ANSI 语义一致，避免 WM_GETTEXT 的 A/W 转换丢字符
            _editBox = NativeMethods.CreateWindowExA(
                0,
                "EDIT",
                "",
                editStyle,
                2, 2, 6, 6,
                _editHolder,
                new IntPtr(1),
                hInstance,
                IntPtr.Zero);
            if (_editBox == IntPtr.Zero) return;

            _editOldProc = NativeMethods.GetWindowLongPtr(_editBox, NativeMethods.GWL_WNDPROC);
            NativeMethods.SetWindowLongPtr(_editBox, NativeMethods.GWL_WNDPROC, Marshal.GetFunctionPointerForDelegate(_editBoxProcKeepAlive));

            // 纯数字输入，禁用 IME 组字（中文输入法会截获数字键导致输入丢失）
            NativeMethods.ImmAssociateContext(_editBox, IntPtr.Zero);
        }

        private void RecreateGramsBrushes()
        {
            if (_editBgBrush != IntPtr.Zero) NativeMethods.DeleteObject(_editBgBrush);
            if (_editBorderBrush != IntPtr.Zero) NativeMethods.DeleteObject(_editBorderBrush);
            ThemePalette pal = ThemePalette.Get(_config.Theme, false);
            _editBgBrush = NativeMethods.CreateSolidBrush(ColorRef(pal.BgTop));
            _editBorderBrush = NativeMethods.CreateSolidBrush(ColorRef(pal.GoldAccent));
        }

        private void EnsureEditFont()
        {
            if (_editFont != IntPtr.Zero) NativeMethods.DeleteObject(_editFont);
            _editFont = _fontSubPrice.ToHfont();
            NativeMethods.SendMessage(_editBox, NativeMethods.WM_SETFONT, _editFont, IntPtr.Zero);
        }

        private IntPtr GramsHolderProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            switch (msg)
            {
                case NativeMethods.WM_CTLCOLOREDIT:
                    ThemePalette pal = ThemePalette.Get(_config.Theme, false);
                    NativeMethods.SetTextColor(lParam, ColorRef(pal.PrimaryText));
                    NativeMethods.SetBkColor(lParam, ColorRef(pal.BgTop));
                    return _editBgBrush;

                case NativeMethods.WM_COMMAND:
                    // HIWORD(wParam) = notification code (EN_KILLFOCUS 等)；lParam 是控件句柄，不可用来取通知码
                    int note = (int)((wParam.ToInt64() >> 16) & 0xFFFF);
                    if (note == NativeMethods.EN_KILLFOCUS)
                    {
                        CommitGrams();
                    }
                    return IntPtr.Zero;

                case NativeMethods.WM_ERASEBKGND:
                    return new IntPtr(1);

                case NativeMethods.WM_PAINT:
                    {
                        NativeMethods.PAINTSTRUCT ps = new NativeMethods.PAINTSTRUCT();
                        IntPtr hdc = NativeMethods.BeginPaint(hWnd, ref ps);
                        if (hdc != IntPtr.Zero)
                        {
                            NativeMethods.RECT rc;
                            NativeMethods.GetClientRect(hWnd, out rc);
                            if (_editBgBrush != IntPtr.Zero) NativeMethods.FillRect(hdc, ref rc, _editBgBrush);
                            if (_editBorderBrush != IntPtr.Zero) NativeMethods.FrameRect(hdc, ref rc, _editBorderBrush);
                            NativeMethods.EndPaint(hWnd, ref ps);
                        }
                        return IntPtr.Zero;
                    }
            }
            return NativeMethods.DefWindowProc(hWnd, msg, wParam, lParam);
        }

        private IntPtr GramsBoxProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            switch (msg)
            {
                case NativeMethods.WM_GETTEXT:
                    IntPtr r = NativeMethods.CallWindowProc(_editOldProc, hWnd, msg, wParam, lParam);
                    return r;
                case NativeMethods.WM_GETTEXTLENGTH:
                    IntPtr rl = NativeMethods.CallWindowProc(_editOldProc, hWnd, msg, wParam, lParam);
                    return rl;
                case NativeMethods.WM_KEYDOWN:
                    int vk = (int)wParam.ToInt64();
                    if (vk == NativeMethods.VK_RETURN)
                    {
                        CommitGrams();
                        return IntPtr.Zero;
                    }
                    if (vk == NativeMethods.VK_ESCAPE)
                    {
                        CancelGrams();
                        return IntPtr.Zero;
                    }
                    break;
                case NativeMethods.WM_CHAR:
                    int c = (int)wParam.ToInt64();
                    if (c == 13 || c == 27) return IntPtr.Zero;
                    break;
            }
            return NativeMethods.CallWindowProc(_editOldProc, hWnd, msg, wParam, lParam);
        }

        private void CommitGrams()
        {
            if (!_editActive) return;
            _editActive = false;
            int len = (int)NativeMethods.SendMessage(_editBox, NativeMethods.WM_GETTEXTLENGTH, IntPtr.Zero, IntPtr.Zero).ToInt32();
            IntPtr pText = Marshal.AllocHGlobal(len + 8);
            string raw;
            try
            {
                IntPtr copied = NativeMethods.SendMessage(_editBox, NativeMethods.WM_GETTEXT, (IntPtr)(len + 8), pText);
                raw = Marshal.PtrToStringUni(pText);
                byte[] bytes = new byte[len + 8];
                Marshal.Copy(pText, bytes, 0, len + 8);
            }
            finally
            {
                Marshal.FreeHGlobal(pText);
            }
            string trimmed = (raw ?? "").Trim();
            NativeMethods.ShowWindow(_editHolder, NativeMethods.SW_HIDE);

            double grams;
            if (trimmed.Length == 0)
            {
                grams = 0;
            }
            else if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out grams) ||
                     double.TryParse(trimmed, NumberStyles.Float, CultureInfo.CurrentCulture, out grams))
            {
                if (grams < 0) grams = 0;
                grams = Math.Round(grams, 3);
            }
            else
            {
                grams = _config.HoldGrams; // keep old value on invalid input
            }

            _config.HoldGrams = grams;
            _config.Save();
            AddOrUpdateTrayIcon(false);
            Render();
        }

        private void CancelGrams()
        {
            if (!_editActive) return;
            _editActive = false;
            NativeMethods.ShowWindow(_editHolder, NativeMethods.SW_HIDE);
            Render();
        }

        private void DestroyGramsEditor()
        {
            if (_editHolder != IntPtr.Zero)
            {
                NativeMethods.DestroyWindow(_editHolder);
                _editHolder = IntPtr.Zero;
                _editBox = IntPtr.Zero;
            }
            if (_editBgBrush != IntPtr.Zero) { NativeMethods.DeleteObject(_editBgBrush); _editBgBrush = IntPtr.Zero; }
            if (_editBorderBrush != IntPtr.Zero) { NativeMethods.DeleteObject(_editBorderBrush); _editBorderBrush = IntPtr.Zero; }
            if (_editFont != IntPtr.Zero) { NativeMethods.DeleteObject(_editFont); _editFont = IntPtr.Zero; }
        }

        private static uint ColorRef(Color c)
        {
            return (uint)(c.R | (c.G << 8) | (c.B << 16));
        }

        private GoldQuote GetGramPriceQuote()
        {
            switch (_config.PrimaryInstrument)
            {
                case GoldInstrument.XauUsd:
                case GoldInstrument.ComexGc:
                    return _snapshot.GetQuote(GoldInstrument.XauCnyGram);
                default:
                    return _snapshot.GetQuote(_config.PrimaryInstrument);
            }
        }

        private static string FormatGrams(double grams)
        {
            return grams.ToString("0.###", CultureInfo.InvariantCulture);
        }

        private static string FormatAsset(double value)
        {
            if (value >= 100000000.0)
            {
                return "¥" + (value / 100000000.0).ToString("0.00", CultureInfo.InvariantCulture) + "亿";
            }
            return "¥" + value.ToString("N2", CultureInfo.InvariantCulture);
        }

        private void SetOpacity(byte opacity)
        {
            _config.Opacity = opacity;
            _config.Save();
            Render();
        }

        private void SetRefreshInterval(int seconds)
        {
            _config.RefreshSeconds = seconds;
            _config.Save();
            if (_onIntervalChanged != null) _onIntervalChanged(seconds);
        }

        private void EnsureFonts()
        {
            if (_cachedFontDpi == _dpi && _fontMainPrice != null)
            {
                return;
            }
            DisposeFonts();
            _cachedFontDpi = _dpi;
            float scale = _dpi / 96.0f;
            _fontMainPrice = new Font("Segoe UI", 20.0f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            _fontCompactPrice = new Font("Segoe UI", 15.5f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            _fontBadge = new Font("Segoe UI", 11.5f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            _fontSubPrice = new Font("Segoe UI", 12.5f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            _fontLabel = new Font("Microsoft YaHei UI", 11.0f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
            _fontTiny = new Font("Segoe UI", 10.0f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
            _fontMicro = new Font("Segoe UI", 8.5f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        }

        private void DisposeFonts()
        {
            if (_fontMainPrice != null) { _fontMainPrice.Dispose(); _fontMainPrice = null; }
            if (_fontCompactPrice != null) { _fontCompactPrice.Dispose(); _fontCompactPrice = null; }
            if (_fontBadge != null) { _fontBadge.Dispose(); _fontBadge = null; }
            if (_fontSubPrice != null) { _fontSubPrice.Dispose(); _fontSubPrice = null; }
            if (_fontLabel != null) { _fontLabel.Dispose(); _fontLabel = null; }
            if (_fontTiny != null) { _fontTiny.Dispose(); _fontTiny = null; }
            if (_fontMicro != null) { _fontMicro.Dispose(); _fontMicro = null; }
            _cachedFontDpi = 0;
        }

        private void Render()
        {
            if (_hwnd == IntPtr.Zero || _winWidth <= 0 || _winHeight <= 0) return;
            EnsureFonts();

            using (Bitmap bmp = new Bitmap(_winWidth, _winHeight, PixelFormat.Format32bppPArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.Transparent);

                    DrawWidget(g);
                }

                CommitLayeredBitmap(bmp);
            }
        }

        private void DrawWidget(Graphics g)
        {
            float s = _dpi / 96.0f;
            float pad = LogicalShadowPad * s;
            RectangleF cardRect = new RectangleF(pad, pad, _winWidth - pad * 2, _winHeight - pad * 2);
            float radius = _config.CompactMode ? (cardRect.Height / 2.0f) : (12.0f * s);

            // Theme palette (shared with trend chart window)
            ThemePalette pal = ThemePalette.Get(_config.Theme, _isHover);
            bool isLight = ThemePalette.IsLight(_config.Theme);
            Color bgTop = pal.BgTop;
            Color bgBottom = pal.BgBottom;
            Color borderColor = pal.BorderColor(_isHover);
            Color primaryText = pal.PrimaryText;
            Color secondaryText = pal.SecondaryText;
            Color mutedText = pal.MutedText;
            Color dividerColor = pal.Divider;
            Color goldAccent = pal.GoldAccent;

            // Soft multi-layer outer shadow
            for (int i = 3; i >= 1; i--)
            {
                float expand = i * 1.4f * s;
                RectangleF sh = new RectangleF(
                    cardRect.X - expand * 0.5f,
                    cardRect.Y + i * 0.7f * s,
                    cardRect.Width + expand,
                    cardRect.Height + expand * 0.6f);
                using (GraphicsPath shPath = CreateRoundedRectPath(sh, radius + expand * 0.4f))
                using (SolidBrush shBrush = new SolidBrush(Color.FromArgb(isLight ? 16 : 32, 0, 0, 0)))
                {
                    g.FillPath(shBrush, shPath);
                }
            }

            // Main card fill
            using (GraphicsPath cardPath = CreateRoundedRectPath(cardRect, radius))
            using (LinearGradientBrush bgBrush = new LinearGradientBrush(cardRect, bgTop, bgBottom, LinearGradientMode.Vertical))
            {
                g.FillPath(bgBrush, cardPath);

                // Subtle tick flash tint overlay
                if (_flashDirection != 0)
                {
                    Color flashColor = GetDirectionColor(_flashDirection, isLight);
                    using (SolidBrush flashBrush = new SolidBrush(Color.FromArgb(24, flashColor.R, flashColor.G, flashColor.B)))
                    {
                        g.FillPath(flashBrush, cardPath);
                    }
                }

                using (Pen borderPen = new Pen(borderColor, Math.Max(1.0f, 1.0f * s)))
                {
                    g.DrawPath(borderPen, cardPath);
                }
            }

            GoldQuote primary = _snapshot.GetQuote(_config.PrimaryInstrument);
            Color statusColor = GetHealthColor(_snapshot.Health);

            if (_config.CompactMode)
            {
                DrawCompactContent(g, cardRect, s, primary, isLight, primaryText, mutedText, goldAccent, statusColor);
            }
            else
            {
                GoldInstrument secInst = AppConfig.GetSecondaryInstrument(_config.PrimaryInstrument);
                GoldQuote secondary = _snapshot.GetQuote(secInst);
                DrawDualContent(g, cardRect, s, primary, secInst, secondary, isLight, primaryText, secondaryText, mutedText, dividerColor, goldAccent, statusColor);
            }
        }

        private void DrawCompactContent(
            Graphics g,
            RectangleF card,
            float s,
            GoldQuote primary,
            bool isLight,
            Color primaryText,
            Color mutedText,
            Color goldAccent,
            Color statusColor)
        {
            float cy = card.Y + card.Height * 0.5f;

            // Status dot
            float dotSize = 6.0f * s;
            using (SolidBrush dotBrush = new SolidBrush(statusColor))
            {
                g.FillEllipse(dotBrush, card.X + 12f * s, cy - dotSize * 0.5f, dotSize, dotSize);
            }

            // Short tag
            string shortTag = GetCompactTag(_config.PrimaryInstrument);
            using (SolidBrush tagBrush = new SolidBrush(goldAccent))
            using (StringFormat sfLeft = CreateStringFormat(StringAlignment.Near, StringAlignment.Center))
            {
                RectangleF tagRect = new RectangleF(card.X + 22f * s, card.Y, 34f * s, card.Height);
                g.DrawString(shortTag, _fontLabel, tagBrush, tagRect, sfLeft);
            }

            // Main price
            string priceStr = primary.IsValid
                ? FormatPrice(_config.PrimaryInstrument, primary.Price)
                : "--.--";

            Color priceColor = _flashDirection != 0 ? GetDirectionColor(_flashDirection, isLight) : primaryText;
            using (SolidBrush pBrush = new SolidBrush(priceColor))
            using (StringFormat sfLeft = CreateStringFormat(StringAlignment.Near, StringAlignment.Center))
            {
                RectangleF pRect = new RectangleF(card.X + 55f * s, card.Y - 0.5f * s, 90f * s, card.Height);
                g.DrawString(priceStr, _fontCompactPrice, pBrush, pRect, sfLeft);
            }

            // Change percent on right
            string pctStr = primary.IsValid ? FormatPercent(primary.ChangePercent) : "...";
            Color chgColor = primary.IsValid ? GetChangeColor(primary.ChangePercent, isLight) : mutedText;
            using (SolidBrush cBrush = new SolidBrush(chgColor))
            using (StringFormat sfRight = CreateStringFormat(StringAlignment.Far, StringAlignment.Center))
            {
                RectangleF cRect = new RectangleF(card.X + 128f * s, card.Y, card.Width - 140f * s, card.Height);
                g.DrawString(pctStr, _fontBadge, cBrush, cRect, sfRight);
            }
        }

        private void DrawDualContent(
            Graphics g,
            RectangleF card,
            float s,
            GoldQuote primary,
            GoldInstrument secInst,
            GoldQuote secondary,
            bool isLight,
            Color primaryText,
            Color secondaryText,
            Color mutedText,
            Color dividerColor,
            Color goldAccent,
            Color statusColor)
        {
            float leftX = card.X + 13f * s;
            float rightX = card.Right - 13f * s;

            // Left gold accent bar in primary band
            RectangleF accentBar = new RectangleF(card.X + 4.5f * s, card.Y + 10f * s, 2.8f * s, 32f * s);
            using (GraphicsPath barPath = CreateRoundedRectPath(accentBar, 1.4f * s))
            using (SolidBrush barBrush = new SolidBrush(goldAccent))
            {
                g.FillPath(barBrush, barPath);
            }

            // Row 1 top meta: status dot + instrument name + unit, right side timestamp
            float dotSize = 5.8f * s;
            using (SolidBrush dotBrush = new SolidBrush(statusColor))
            {
                g.FillEllipse(dotBrush, leftX, card.Y + 10.5f * s, dotSize, dotSize);
            }

            string titleText = AppConfig.GetInstrumentShortLabel(_config.PrimaryInstrument) + " · " + AppConfig.GetInstrumentUnit(_config.PrimaryInstrument);
            using (SolidBrush lblBrush = new SolidBrush(mutedText))
            using (StringFormat sfLeft = CreateStringFormat(StringAlignment.Near, StringAlignment.Center))
            {
                RectangleF titleRect = new RectangleF(leftX + 9.5f * s, card.Y + 6f * s, 140f * s, 15f * s);
                g.DrawString(titleText, _fontLabel, lblBrush, titleRect, sfLeft);
            }

            string timeText;
            if (_snapshot.Health == DataHealth.Connecting) timeText = "连接中";
            else if (_snapshot.Health == DataHealth.Offline) timeText = "离线";
            else timeText = _snapshot.UpdatedAt.ToString("HH:mm:ss");

            if (_config.ClickThrough)
            {
                timeText = "穿透 · " + timeText;
            }

            using (SolidBrush tBrush = new SolidBrush(mutedText))
            using (StringFormat sfRight = CreateStringFormat(StringAlignment.Far, StringAlignment.Center))
            {
                RectangleF tRect = new RectangleF(card.X + 125f * s, card.Y + 6f * s, rightX - (card.X + 125f * s), 15f * s);
                g.DrawString(timeText, _fontTiny, tBrush, tRect, sfRight);
            }

            // Row 1 main price + tick arrow + change badge
            string priceStr = primary.IsValid
                ? FormatPrice(_config.PrimaryInstrument, primary.Price)
                : "--.--";
            if (primary.IsValid && _flashDirection != 0)
            {
                priceStr = priceStr + (_flashDirection > 0 ? " ▲" : " ▼");
            }

            Color mainPriceColor = _flashDirection != 0 ? GetDirectionColor(_flashDirection, isLight) : primaryText;
            using (SolidBrush priceBrush = new SolidBrush(mainPriceColor))
            using (StringFormat sfLeft = CreateStringFormat(StringAlignment.Near, StringAlignment.Center))
            {
                RectangleF priceRect = new RectangleF(leftX - 1f * s, card.Y + 21f * s, 146f * s, 25f * s);
                g.DrawString(priceStr, _fontMainPrice, priceBrush, priceRect, sfLeft);
            }

            // Change% pill badge on right
            string pctText = primary.IsValid ? FormatPercent(primary.ChangePercent) : "--";
            Color badgeFg = primary.IsValid ? GetChangeColor(primary.ChangePercent, isLight) : mutedText;
            Color badgeBg = primary.IsValid
                ? Color.FromArgb(isLight ? 28 : 38, badgeFg.R, badgeFg.G, badgeFg.B)
                : Color.FromArgb(24, 148, 163, 184);

            SizeF pctMeasured = g.MeasureString(pctText, _fontBadge);
            float badgeW = Math.Max(54f * s, pctMeasured.Width + 10f * s);
            float badgeH = 20f * s;
            RectangleF badgeRect = new RectangleF(rightX - badgeW, card.Y + 23.5f * s, badgeW, badgeH);

            using (GraphicsPath badgePath = CreateRoundedRectPath(badgeRect, 6f * s))
            using (SolidBrush badgeBgBrush = new SolidBrush(badgeBg))
            using (SolidBrush badgeFgBrush = new SolidBrush(badgeFg))
            using (StringFormat sfCenter = CreateStringFormat(StringAlignment.Center, StringAlignment.Center))
            {
                g.FillPath(badgeBgBrush, badgePath);
                g.DrawString(pctText, _fontBadge, badgeFgBrush, badgeRect, sfCenter);
            }

            // Divider line
            float divY = card.Y + 49.5f * s;
            using (Pen divPen = new Pen(dividerColor, Math.Max(1.0f, 1.0f * s)))
            {
                g.DrawLine(divPen, leftX, divY, rightX, divY);
            }

            // Row 2 secondary instrument
            float row2Y = card.Y + 52.5f * s;
            float row2H = 19f * s;
            string secLabel = AppConfig.GetInstrumentShortLabel(secInst);
            string secPrice = secondary.IsValid ? FormatPrice(secInst, secondary.Price) : "--.--";
            string secPct = secondary.IsValid ? FormatPercent(secondary.ChangePercent) : "--";
            Color secPctColor = secondary.IsValid ? GetChangeColor(secondary.ChangePercent, isLight) : mutedText;

            using (SolidBrush lblBrush = new SolidBrush(mutedText))
            using (SolidBrush valBrush = new SolidBrush(secondaryText))
            using (SolidBrush pctBrush = new SolidBrush(secPctColor))
            using (StringFormat sfLeft = CreateStringFormat(StringAlignment.Near, StringAlignment.Center))
            using (StringFormat sfRight = CreateStringFormat(StringAlignment.Far, StringAlignment.Center))
            {
                g.DrawString(secLabel, _fontLabel, lblBrush, new RectangleF(leftX, row2Y, 56f * s, row2H), sfLeft);
                g.DrawString(secPrice, _fontSubPrice, valBrush, new RectangleF(leftX + 54f * s, row2Y, 96f * s, row2H), sfLeft);
                g.DrawString(secPct, _fontBadge, pctBrush, new RectangleF(rightX - 66f * s, row2Y, 66f * s, row2H), sfRight);
            }

            // Row 3: 持有资产（点击左侧克数区域可直接编辑）
            {
                float divY2 = card.Y + 72.0f * s;
                using (Pen divPen2 = new Pen(dividerColor, Math.Max(1.0f, 1.0f * s)))
                {
                    g.DrawLine(divPen2, leftX, divY2, rightX, divY2);
                }

                float row3Y = card.Y + 74.5f * s;
                float row3H = 17f * s;

                string leftText;
                Color leftColor;
                if (_config.HoldGrams > 0)
                {
                    leftText = "持有 " + FormatGrams(_config.HoldGrams) + " g";
                    leftColor = mutedText;
                }
                else
                {
                    leftText = "双击输入克数";
                    leftColor = mutedText;
                }

                double previewGrams = _config.HoldGrams;
                GoldQuote gramQuote = GetGramPriceQuote();
                string assetText = (previewGrams > 0 && gramQuote.IsValid)
                    ? FormatAsset(previewGrams * gramQuote.Price)
                    : "--";

                using (SolidBrush holdBrush = new SolidBrush(leftColor))
                using (SolidBrush assetBrush = new SolidBrush(goldAccent))
                using (StringFormat sfLeft3 = CreateStringFormat(StringAlignment.Near, StringAlignment.Center))
                using (StringFormat sfRight3 = CreateStringFormat(StringAlignment.Far, StringAlignment.Center))
                {
                    g.DrawString(leftText, _fontLabel, holdBrush, new RectangleF(leftX, row3Y, 128f * s, row3H), sfLeft3);
                    g.DrawString(assetText, _fontBadge, assetBrush, new RectangleF(rightX - 128f * s, row3Y, 128f * s, row3H), sfRight3);
                }
            }

            // 第 4 行：今日分时走势（内嵌迷你图，悬浮显示该时刻价格）
            if (_config.ShowTrendChart)
            {
                DrawTrendSection(g, card, s, ThemePalette.Get(_config.Theme, _isHover), isLight, primary, _config.PrimaryInstrument);
            }
        }

        // ---------------- 今日分时走势（内嵌行） ----------------

        private void BeginTrendFetch()
        {
            if (_hwnd == IntPtr.Zero || !TrendWanted) return;
            if (Interlocked.CompareExchange(ref _trendFetching, 1, 0) != 0) return;

            _trendLoading = true;
            _trendLastFetchTick = Environment.TickCount;
            GoldInstrument inst = _config.PrimaryInstrument;

            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                string err = null;
                IntradayTrend result = null;
                try
                {
                    result = _service.FetchIntradayTrend(inst, out err);
                }
                catch (Exception ex)
                {
                    err = ex.Message;
                    result = null;
                }
                finally
                {
                    Interlocked.Exchange(ref _trendFetching, 0);
                }

                lock (_trendPendingLock)
                {
                    _trendPending = result;
                    _trendPendingError = err;
                    _trendPendingInstrument = inst;
                }
                if (_hwnd != IntPtr.Zero)
                {
                    NativeMethods.PostMessage(_hwnd, NativeMethods.WM_APP_TREND_UPDATED, IntPtr.Zero, IntPtr.Zero);
                }
            });
        }

        private void ApplyTrendUpdate()
        {
            IntradayTrend trend;
            string error;
            GoldInstrument inst;
            lock (_trendPendingLock)
            {
                trend = _trendPending;
                error = _trendPendingError;
                inst = _trendPendingInstrument;
                _trendPending = null;
                _trendPendingError = null;
            }

            _trendLoading = false;
            if (trend != null)
            {
                _trend = trend;
                _trendInstrument = inst;
                _trendError = null;
                NativeMethods.KillTimer(_hwnd, TimerTrimId);
                NativeMethods.SetTimer(_hwnd, TimerTrimId, 2500, IntPtr.Zero); // 渲染后裁剪工作集
            }
            else
            {
                _trendError = string.IsNullOrEmpty(error) ? "数据源不可用" : error;
            }

            _trendHoverIndex = -1;
            if (_isVisible)
            {
                Render();
            }
        }

        /// <summary>鼠标移入走势区时定位最近分钟点；返回是否有变化。</summary>
        private bool UpdateTrendHover()
        {
            int newIdx = -1;
            if (TrendWanted && _trendPlotValid && _trendHasScale &&
                _trend != null && _trend.Points != null && _trend.Points.Count > 0)
            {
                NativeMethods.POINT pt;
                NativeMethods.GetCursorPos(out pt);
                float s = _dpi / 96.0f;
                float cx = (pt.X - _winX) / s;
                float cy = (pt.Y - _winY) / s;

                if (cx >= _trendPlotRect.Left && cx <= _trendPlotRect.Right &&
                    cy >= _trendPlotRect.Top - 3f && cy <= _trendPlotRect.Bottom + 10f)
                {
                    double targetMinute = (cx - _trendPlotRect.Left) / _trendPlotRect.Width * 1440.0;
                    int lo = 0;
                    int hi = _trend.Points.Count - 1;
                    while (lo < hi)
                    {
                        int mid = (lo + hi) >> 1;
                        if (_trend.Points[mid].MinuteOfDay < targetMinute) lo = mid + 1;
                        else hi = mid;
                    }
                    newIdx = lo;
                    if (lo > 0 &&
                        Math.Abs(_trend.Points[lo - 1].MinuteOfDay - targetMinute) <
                        Math.Abs(_trend.Points[lo].MinuteOfDay - targetMinute))
                    {
                        newIdx = lo - 1;
                    }
                }
            }

            if (newIdx != _trendHoverIndex)
            {
                _trendHoverIndex = newIdx;
                return true;
            }
            return false;
        }

        private static float TrendXOf(int minuteOfDay, RectangleF plot)
        {
            float m = minuteOfDay;
            if (m < 0) m = 0;
            if (m > 1440) m = 1440;
            return plot.Left + m / 1440f * plot.Width;
        }

        private static float TrendYOf(double value, RectangleF plot, double yMin, double yMax)
        {
            double span = yMax - yMin;
            if (span <= 0.0001) span = 1;
            double rel = (value - yMin) / span;
            if (rel < 0) rel = 0;
            if (rel > 1) rel = 1;
            return (float)(plot.Bottom - rel * plot.Height);
        }

        private void DrawTrendSection(
            Graphics g,
            RectangleF card,
            float s,
            ThemePalette pal,
            bool isLight,
            GoldQuote primary,
            GoldInstrument inst)
        {
            // 分隔线
            float divY3 = card.Y + 94f * s;
            using (Pen divPen3 = new Pen(pal.Divider, Math.Max(1.0f, 1.0f * s)))
            {
                g.DrawLine(divPen3, card.X + 13f * s, divY3, card.Right - 13f * s, divY3);
            }

            IntradayTrend trend = _trend;
            bool haveData = trend != null && trend.Points != null && trend.Points.Count > 0;

            // 绘图区（X 轴 0 → 24 时，无行头，最紧凑）
            RectangleF plot = new RectangleF(
                card.X + 6f * s,
                card.Y + 96f * s,
                card.Width - 12f * s,
                38f * s);
            _trendPlotRect = plot;
            _trendPlotValid = true;

            double yMin = 0;
            double yMax = 1;
            if (haveData)
            {
                double min = trend.Low;
                double max = trend.High;
                if (trend.PrevClose > 0)
                {
                    if (trend.PrevClose < min) min = trend.PrevClose;
                    if (trend.PrevClose > max) max = trend.PrevClose;
                }
                double range = max - min;
                if (range < 0.0001) range = Math.Max(1.0, Math.Abs(max) * 0.002);
                double padV = range * 0.12;
                yMin = min - padV;
                yMax = max + padV;
                _trendYMin = yMin;
                _trendYMax = yMax;
                _trendHasScale = true;
            }
            else
            {
                _trendHasScale = false;
            }

            Color gridColor = isLight
                ? Color.FromArgb(22, 15, 23, 42)
                : Color.FromArgb(24, 255, 255, 255);

            // 纵向淡网格（0/6/12/18/24 时）
            using (Pen vp = new Pen(gridColor, 1f))
            {
                for (int t = 360; t <= 1080; t += 360)
                {
                    float x = TrendXOf(t, plot);
                    g.DrawLine(vp, x, plot.Top, x, plot.Bottom);
                }
            }

            // 昨收基准虚线
            if (haveData && trend.PrevClose > 0 && trend.PrevClose >= yMin && trend.PrevClose <= yMax)
            {
                float yb = TrendYOf(trend.PrevClose, plot, yMin, yMax);
                using (Pen bp = new Pen(
                    Color.FromArgb(130, pal.GoldAccent.R, pal.GoldAccent.G, pal.GoldAccent.B), 1f))
                {
                    bp.DashStyle = DashStyle.Dash;
                    g.DrawLine(bp, plot.Left, yb, plot.Right, yb);
                }
            }

            if (haveData)
            {
                int n = trend.Points.Count;
                TrendPoint lastPoint = trend.Points[n - 1];
                double diff = trend.PrevClose > 0 ? lastPoint.Price - trend.PrevClose : 0;
                int dir = diff > 0.0001 ? 1 : (diff < -0.0001 ? -1 : 0);
                Color lineColor = dir == 0
                    ? pal.GoldAccent
                    : ThemePalette.GetDirectionColor(dir, isLight, _config.RedUpGreenDown);

                PointF[] pts = new PointF[n];
                for (int i = 0; i < n; i++)
                {
                    TrendPoint p = trend.Points[i];
                    pts[i] = new PointF(TrendXOf(p.MinuteOfDay, plot), TrendYOf(p.Price, plot, yMin, yMax));
                }

                // 曲线下渐变填充
                using (GraphicsPath fillPath = new GraphicsPath())
                {
                    fillPath.AddLines(pts);
                    fillPath.AddLine(pts[n - 1].X, pts[n - 1].Y, pts[n - 1].X, plot.Bottom);
                    fillPath.AddLine(pts[n - 1].X, plot.Bottom, pts[0].X, plot.Bottom);
                    fillPath.AddLine(pts[0].X, plot.Bottom, pts[0].X, pts[0].Y);
                    fillPath.CloseFigure();
                    using (LinearGradientBrush fillBrush = new LinearGradientBrush(
                        plot,
                        Color.FromArgb(isLight ? 52 : 64, lineColor.R, lineColor.G, lineColor.B),
                        Color.FromArgb(8, lineColor.R, lineColor.G, lineColor.B),
                        LinearGradientMode.Vertical))
                    {
                        g.FillPath(fillBrush, fillPath);
                    }
                }

                // 分时折线
                using (Pen linePen = new Pen(lineColor, 1.4f * s))
                {
                    linePen.LineJoin = LineJoin.Round;
                    if (n > 1) g.DrawLines(linePen, pts);
                }

                // 收盘点光晕 + 实心圆
                float lx = pts[n - 1].X;
                float ly = pts[n - 1].Y;
                float haloR = 4.5f * s;
                using (SolidBrush halo = new SolidBrush(Color.FromArgb(60, lineColor.R, lineColor.G, lineColor.B)))
                {
                    g.FillEllipse(halo, lx - haloR, ly - haloR, haloR * 2, haloR * 2);
                }
                float coreR = 2.2f * s;
                using (SolidBrush core = new SolidBrush(lineColor))
                {
                    g.FillEllipse(core, lx - coreR, ly - coreR, coreR * 2, coreR * 2);
                }

                // 悬浮十字线 + 圆点 + 提示框
                if (_trendHoverIndex >= 0 && _trendHoverIndex < n)
                {
                    DrawTrendHover(g, card, plot, trend, pal, isLight, s, inst, lineColor);
                }
            }
            else
            {
                string centerText = _trendLoading
                    ? "正在加载今日分时..."
                    : (_trend == null ? "暂无走势数据（自动重试中）" : "今日暂无分时数据（休市中）");
                using (SolidBrush cb = new SolidBrush(Color.FromArgb(190, 148, 163, 184)))
                using (StringFormat sfC = CreateStringFormat(StringAlignment.Center, StringAlignment.Center))
                {
                    g.DrawString(centerText, _fontMicro, cb, plot, sfC);
                }
            }

            // X 轴刻度：叠加在绘图区底部（零额外高度）
            using (SolidBrush tb = new SolidBrush(Color.FromArgb(170, pal.MutedText.R, pal.MutedText.G, pal.MutedText.B)))
            using (StringFormat sfL2 = CreateStringFormat(StringAlignment.Near, StringAlignment.Center))
            using (StringFormat sfC2 = CreateStringFormat(StringAlignment.Center, StringAlignment.Center))
            using (StringFormat sfR2 = CreateStringFormat(StringAlignment.Far, StringAlignment.Center))
            {
                float labelY = plot.Bottom - 10f * s;
                g.DrawString("00:00", _fontMicro, tb, new RectangleF(plot.Left + 1f * s, labelY, 40f * s, 9f * s), sfL2);
                g.DrawString("12:00", _fontMicro, tb, new RectangleF(plot.Left + plot.Width * 0.5f - 20f * s, labelY, 40f * s, 9f * s), sfC2);
                g.DrawString("24:00", _fontMicro, tb, new RectangleF(plot.Right - 41f * s, labelY, 40f * s, 9f * s), sfR2);
            }
        }

        private void DrawTrendHover(
            Graphics g,
            RectangleF card,
            RectangleF plot,
            IntradayTrend trend,
            ThemePalette pal,
            bool isLight,
            float s,
            GoldInstrument inst,
            Color lineColor)
        {
            TrendPoint hp = trend.Points[_trendHoverIndex];
            float hx = TrendXOf(hp.MinuteOfDay, plot);
            float hy = TrendYOf(hp.Price, plot, _trendYMin, _trendYMax);

            double prev = trend.PrevClose;
            double diff = prev > 0 ? hp.Price - prev : 0;
            double pct = prev > 0 ? diff / prev * 100.0 : 0;
            Color dirColor = ThemePalette.GetDirectionColor(
                diff > 0.0001 ? 1 : (diff < -0.0001 ? -1 : 0), isLight, _config.RedUpGreenDown);

            // 十字虚线（仅竖线，横线过短省略）
            using (Pen cp = new Pen(Color.FromArgb(150, dirColor.R, dirColor.G, dirColor.B), 1f))
            {
                cp.DashStyle = DashStyle.Dash;
                g.DrawLine(cp, hx, plot.Top, hx, plot.Bottom);
            }

            // 数据点
            float dotR = 2.6f * s;
            using (SolidBrush dotBrush = new SolidBrush(dirColor))
            {
                g.FillEllipse(dotBrush, hx - dotR, hy - dotR, dotR * 2, dotR * 2);
            }
            using (Pen ring = new Pen(Color.FromArgb(200, pal.PrimaryText.R, pal.PrimaryText.G, pal.PrimaryText.B), 1f * s))
            {
                g.DrawEllipse(ring, hx - dotR - 1f * s, hy - dotR - 1f * s, (dotR + 1f * s) * 2, (dotR + 1f * s) * 2);
            }

            // 提示框：时间 + 涨跌% / 价格 / 今日高低
            string tTime = (hp.MinuteOfDay / 60).ToString("00", CultureInfo.InvariantCulture) + ":" +
                           (hp.MinuteOfDay % 60).ToString("00", CultureInfo.InvariantCulture);
            string tPrice = Fmt.Price(inst, hp.Price);
            string tPct = prev > 0 ? Fmt.Percent(pct) : "--";
            string tHL = prev > 0
                ? "高 " + Fmt.Axis(trend.High, trend.High - trend.Low) + " · 低 " + Fmt.Axis(trend.Low, trend.High - trend.Low)
                : "";

            float boxW = 112f * s;
            float boxH = (tHL.Length > 0 ? 47f : 32f) * s;
            float bx = hx + 10f * s;
            if (bx + boxW > card.Right - 6f * s) bx = hx - 10f * s - boxW;
            if (bx < card.X + 4f * s) bx = card.X + 4f * s;
            float by = hy - boxH - 8f * s;
            if (by < card.Y + 60f * s) by = hy + 8f * s;
            if (by + boxH > card.Bottom - 2f * s) by = card.Bottom - boxH - 2f * s;

            RectangleF boxRect = new RectangleF(bx, by, boxW, boxH);
            using (GraphicsPath boxPath = CreateRoundedRectPath(boxRect, 5f * s))
            {
                using (SolidBrush bg = new SolidBrush(Color.FromArgb(isLight ? 250 : 246, pal.BgTop.R, pal.BgTop.G, pal.BgTop.B)))
                {
                    g.FillPath(bg, boxPath);
                }
                using (Pen border = new Pen(Color.FromArgb(150, pal.GoldAccent.R, pal.GoldAccent.G, pal.GoldAccent.B), 1f))
                {
                    g.DrawPath(border, boxPath);
                }
            }

            using (StringFormat sfL = CreateStringFormat(StringAlignment.Near, StringAlignment.Center))
            using (StringFormat sfR = CreateStringFormat(StringAlignment.Far, StringAlignment.Center))
            {
                using (SolidBrush tb = new SolidBrush(pal.MutedText))
                {
                    g.DrawString(tTime, _fontMicro, tb, new RectangleF(bx + 7f * s, by + 3.5f * s, 46f * s, 12f * s), sfL);
                    if (tHL.Length > 0)
                    {
                        g.DrawString(tHL, _fontMicro, tb, new RectangleF(bx + 7f * s, by + boxH - 13.5f * s, boxW - 14f * s, 11f * s), sfL);
                    }
                }
                using (SolidBrush pb = new SolidBrush(dirColor))
                {
                    g.DrawString(tPct, _fontBadge, pb, new RectangleF(bx + boxW - 52f * s, by + 2.5f * s, 45f * s, 13f * s), sfR);
                    float priceY = tHL.Length > 0 ? 15f : 15.5f;
                    g.DrawString(tPrice, _fontSubPrice, pb, new RectangleF(bx + 7f * s, by + priceY * s, boxW - 14f * s, 15f * s), sfL);
                }
            }
        }

        private Color GetChangeColor(double changePct, bool isLight)
        {
            return ThemePalette.GetChangeColor(changePct, isLight, _config.RedUpGreenDown);
        }

        private Color GetDirectionColor(int dir, bool isLight)
        {
            return ThemePalette.GetDirectionColor(dir, isLight, _config.RedUpGreenDown);
        }

        private static Color GetHealthColor(DataHealth health)
        {
            return ThemePalette.GetHealthColor(health);
        }

        private static string GetCompactTag(GoldInstrument inst)
        {
            switch (inst)
            {
                case GoldInstrument.Au9999: return "金99";
                case GoldInstrument.AuTd: return "T+D";
                case GoldInstrument.ShfeAu: return "沪金";
                case GoldInstrument.XauUsd: return "XAU";
                case GoldInstrument.XauCnyGram: return "折算";
                case GoldInstrument.ComexGc: return "COMEX";
                default: return "黄金";
            }
        }

        private static string FormatPrice(GoldInstrument inst, double price)
        {
            return Fmt.Price(inst, price);
        }

        private static string FormatPercent(double pct)
        {
            return Fmt.Percent(pct);
        }

        private static StringFormat CreateStringFormat(StringAlignment horiz, StringAlignment vert)
        {
            StringFormat sf = new StringFormat(StringFormatFlags.NoWrap);
            sf.Alignment = horiz;
            sf.LineAlignment = vert;
            sf.Trimming = StringTrimming.EllipsisCharacter;
            return sf;
        }

        private static GraphicsPath CreateRoundedRectPath(RectangleF rect, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float r = Math.Min(radius, Math.Min(rect.Width, rect.Height) * 0.5f);
            if (r <= 0.5f)
            {
                path.AddRectangle(rect);
                return path;
            }
            float d = r * 2.0f;
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private void CommitLayeredBitmap(Bitmap bmp)
        {
            IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return;

            IntPtr memDc = IntPtr.Zero;
            IntPtr hBitmap = IntPtr.Zero;
            IntPtr oldBitmap = IntPtr.Zero;

            try
            {
                memDc = NativeMethods.CreateCompatibleDC(screenDc);
                hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
                oldBitmap = NativeMethods.SelectObject(memDc, hBitmap);

                NativeMethods.POINT ptDst = new NativeMethods.POINT(_winX, _winY);
                NativeMethods.SIZE size = new NativeMethods.SIZE(_winWidth, _winHeight);
                NativeMethods.POINT ptSrc = new NativeMethods.POINT(0, 0);
                NativeMethods.BLENDFUNCTION blend = new NativeMethods.BLENDFUNCTION();
                blend.BlendOp = NativeMethods.AC_SRC_OVER;
                blend.BlendFlags = 0;
                blend.SourceConstantAlpha = _config.Opacity;
                blend.AlphaFormat = NativeMethods.AC_SRC_ALPHA;

                NativeMethods.UpdateLayeredWindow(
                    _hwnd,
                    screenDc,
                    ref ptDst,
                    ref size,
                    memDc,
                    ref ptSrc,
                    0,
                    ref blend,
                    NativeMethods.ULW_ALPHA);
            }
            finally
            {
                if (oldBitmap != IntPtr.Zero && memDc != IntPtr.Zero)
                {
                    NativeMethods.SelectObject(memDc, oldBitmap);
                }
                if (hBitmap != IntPtr.Zero)
                {
                    NativeMethods.DeleteObject(hBitmap);
                }
                if (memDc != IntPtr.Zero)
                {
                    NativeMethods.DeleteDC(memDc);
                }
                NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        private IntPtr CreateGoldTrayIcon()
        {
            using (Bitmap bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                RectangleF outer = new RectangleF(2, 2, 28, 28);
                using (LinearGradientBrush bg = new LinearGradientBrush(
                    outer,
                    Color.FromArgb(255, 250, 214, 98),
                    Color.FromArgb(255, 198, 134, 18),
                    LinearGradientMode.ForwardDiagonal))
                using (Pen rim = new Pen(Color.FromArgb(255, 138, 88, 6), 1.5f))
                {
                    g.FillEllipse(bg, outer);
                    g.DrawEllipse(rim, outer);
                }

                using (Font f = new Font("Segoe UI", 12.5f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (SolidBrush fg = new SolidBrush(Color.FromArgb(255, 42, 28, 4)))
                using (StringFormat sf = CreateStringFormat(StringAlignment.Center, StringAlignment.Center))
                {
                    g.DrawString("Au", f, fg, new RectangleF(1, 2, 30, 28), sf);
                }

                return bmp.GetHicon();
            }
        }

        private void AddOrUpdateTrayIcon(bool forceAdd)
        {
            if (_hwnd == IntPtr.Zero) return;

            if (_trayIconHandle == IntPtr.Zero)
            {
                _trayIconHandle = CreateGoldTrayIcon();
            }

            NativeMethods.NOTIFYICONDATA nid = new NativeMethods.NOTIFYICONDATA();
            nid.cbSize = (uint)Marshal.SizeOf(typeof(NativeMethods.NOTIFYICONDATA));
            nid.hWnd = _hwnd;
            nid.uID = 1;
            nid.uFlags = NativeMethods.NIF_MESSAGE | NativeMethods.NIF_ICON | NativeMethods.NIF_TIP;
            nid.uCallbackMessage = NativeMethods.WM_APP_TRAY;
            nid.hIcon = _trayIconHandle;
            nid.szTip = BuildTrayTooltip();

            if (!_trayAdded || forceAdd)
            {
                if (NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_ADD, ref nid))
                {
                    _trayAdded = true;
                }
            }
            else
            {
                NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_MODIFY, ref nid);
            }
        }

        private string BuildTrayTooltip()
        {
            GoldQuote p = _snapshot.GetQuote(_config.PrimaryInstrument);
            GoldInstrument secInst = AppConfig.GetSecondaryInstrument(_config.PrimaryInstrument);
            GoldQuote s = _snapshot.GetQuote(secInst);

            if (!p.IsValid)
            {
                return "GoldTicker 实时金价 - 正在加载...";
            }

            string tip = string.Format(
                "{0}: {1} ({2})",
                AppConfig.GetInstrumentShortLabel(_config.PrimaryInstrument),
                FormatPrice(_config.PrimaryInstrument, p.Price),
                FormatPercent(p.ChangePercent));

            if (s.IsValid)
            {
                tip = tip + string.Format(
                    "\n{0}: {1} ({2})",
                    AppConfig.GetInstrumentShortLabel(secInst),
                    FormatPrice(secInst, s.Price),
                    FormatPercent(s.ChangePercent));
            }

            if (_config.HoldGrams > 0)
            {
                GoldQuote gramQuote = GetGramPriceQuote();
                if (gramQuote.IsValid)
                {
                    tip = tip + string.Format(
                        "\n持有 {0}g · {1}",
                        FormatGrams(_config.HoldGrams),
                        FormatAsset(_config.HoldGrams * gramQuote.Price));
                }
            }

            if (tip.Length > 160) tip = tip.Substring(0, 160);
            return tip;
        }

        private void RemoveTrayIcon()
        {
            if (_trayAdded && _hwnd != IntPtr.Zero)
            {
                NativeMethods.NOTIFYICONDATA nid = new NativeMethods.NOTIFYICONDATA();
                nid.cbSize = (uint)Marshal.SizeOf(typeof(NativeMethods.NOTIFYICONDATA));
                nid.hWnd = _hwnd;
                nid.uID = 1;
                NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_DELETE, ref nid);
                _trayAdded = false;
            }
            if (_trayIconHandle != IntPtr.Zero)
            {
                NativeMethods.DestroyIcon(_trayIconHandle);
                _trayIconHandle = IntPtr.Zero;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            RemoveTrayIcon();
            DisposeFonts();
        }
    }
}
