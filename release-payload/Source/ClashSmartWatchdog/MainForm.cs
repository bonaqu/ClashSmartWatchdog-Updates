using System.Diagnostics;
using System.Text;
using System.ComponentModel;
using System.Globalization;

namespace ClashSmartWatchdog;

internal sealed partial class MainForm : Form
{
    private readonly WatchdogEngine _engine;
    private readonly AppLog _log;
    private readonly UiPreferences _uiPrefs;
    private readonly ToolTip _tips = new();
    private readonly System.Windows.Forms.Timer _gridTipTimer = new() { Interval = 750 };
    private DataGridView? _gridTipTarget;
    private string _gridTipText = "";
    private int _gridTipRow, _gridTipColumn;
    private bool _gridTipVisible;
    // WM_DESTROY may dispatch DataGridView mouse-leave while child HWNDs die.
    // Never create or mutate tooltip native handles during real shutdown.
    private bool _toolTipsShuttingDown;
    private readonly UiHangMonitor _uiHang = new();

    private readonly NotifyIcon _tray = new();
    private readonly ContextMenuStrip _trayMenu = new();
    private readonly Dictionary<string, ToolStripMenuItem> _trayRouteItems = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ToolStripMenuItem> _trayPresetItems = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<UiMode, ToolStripMenuItem> _trayModeItems = new();
    private ToolStripLabel? _trayStatusHeader;
    private ToolStripLabel? _trayNetworkHeader;
    private ToolStripMenuItem? _trayUnmatched;

    private readonly System.Windows.Forms.Timer _uiTimer = new();
    // Debounce page-only preference writes; rapid navigation must never
    // synchronously rewrite JSON on the UI message loop for every click.
    private readonly System.Windows.Forms.Timer _pagePreferenceSaveTimer = new() { Interval = 650 };
    // Typing in Settings must not rebuild two DataGridViews on every key.
    private readonly System.Windows.Forms.Timer _settingsFilterTimer = new() { Interval = 160 };
    private readonly System.Windows.Forms.Timer _logFilterTimer = new() { Interval = 150 };
    // Restore updates run after the first paint, not inside NotifyIcon's click handler.
    private readonly System.Windows.Forms.Timer _trayRestoreRefreshTimer = new() { Interval = 180 };
    private readonly System.Windows.Forms.Timer _chartTimer = new();
    private readonly System.Windows.Forms.Timer _uiHeartbeatTimer = new();
    private readonly System.Windows.Forms.Timer _updateCheckTimer = new() { Interval = 60000 };
    private bool _updateCheckBusy;

    private readonly TableLayoutPanel _fullView = new BufferedUiTableLayoutPanel();
    private readonly Panel _header = new BufferedUiPanel();
    private readonly TableLayoutPanel _body = new BufferedUiTableLayoutPanel();
    private readonly Panel _sidebar = new BufferedUiPanel();
    private readonly TableLayoutPanel _sideLayout = new BufferedUiTableLayoutPanel();
    private readonly Panel _brandBlock = new BufferedUiPanel();
    private readonly TableLayoutPanel _modePanel = new BufferedUiTableLayoutPanel();
    private readonly Panel _sidebarQuickHost = new SurfaceCardPanel();
    private readonly Panel _sidebarQuickTilesHost = new BufferedUiPanel();
    private readonly Label _sidebarQuickPageTitle = new();
    private readonly Label _sidebarQuickStatus = new();
    private readonly List<FlowLayoutPanel> _sidebarQuickPages = new();
    private readonly Dictionary<string, Button> _sidebarRouteTiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Button> _sidebarPresetTiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<bool, Button> _sidebarTrafficTiles = new();
    private int _sidebarQuickPage;
    private string _sidebarPresetFeedback = "";
    private DateTime _sidebarPresetFeedbackUntilUtc = DateTime.MinValue;
    private string _sidebarRouteFeedback = "";
    private DateTime _sidebarRouteFeedbackUntilUtc = DateTime.MinValue;
    private readonly FlowLayoutPanel _nav = new();
    private readonly Panel _pageHost = new BufferedUiPanel();
    private readonly Panel _compactView = new BufferedUiPanel();
    private readonly Dictionary<string, Panel> _pages = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Button> _navButtons = new(StringComparer.Ordinal);
    private readonly Dictionary<UiMode, Button> _uiModeButtons = new();

    private readonly Label _status = new();
    private readonly Label _route = new();
    private readonly Label _headerSummary = new();
    private readonly Label _operationProgress = new();
    private readonly ProgressBar _progress = new();
    private readonly Label _programBadge = new OutlinedUiLabel();
    private readonly Label _networkBadge = new OutlinedUiLabel();
    private readonly Label _confidenceBadge = new OutlinedUiLabel();
    private readonly DarkOptionComboBox _routeCombo = new();
    private readonly DarkOptionComboBox _preset = new();
    private readonly DarkOptionComboBox _unmatchedCombo = new();
    private readonly Label _unmatchedStateDot = new();
    private readonly Label _unmatchedStateText = new();
    private Button _diagnosticsQuick = new();
    private Button _openClashButton = new();

    private readonly Label _dashHeadline = new();
    private readonly Label _dashRoute = new();
    private readonly Label _dashLastSwitch = new();
    private readonly Label _whatHappening = new();
    private readonly Label _actionAdvice = new();
    private readonly Label _basicDetail = new();
    private readonly Panel _basicOverview = new();
    private readonly Panel _advancedOverview = new();
    private readonly Dictionary<string, Label> _cards = new();
    private readonly Dictionary<string, Label> _metricCaptions = new();
    private readonly Font _metricFontCompact = new("Segoe UI", 10f, FontStyle.Bold);
    private readonly Font _metricFontNormal = new("Segoe UI", 15f, FontStyle.Bold);

    private readonly SmoothDataGridView _nodes = new();
    private readonly Label _manualNodeStatus = new();
    private Panel? _manualStatusBanner;
    private bool _nodeCommandBusy;
    private CancellationTokenSource? _manualSpeedCancellation;
    private string _manualSpeedNode = "";
    private bool _settingsEditorOpen;
    private bool _pageRefreshQueued;
    private bool _rebuildingNodeRows;
    private string? _selectedNodeName;
    private Button? _pinNodeButton;
    private Button? _autoNodeButton;
    private Panel? _autoModeCard;
    private Panel? _manualModeCard;
    private Label? _autoModeMarker;
    private Label? _manualModeMarker;
    private bool _manualModeRequested;

    private readonly SmoothDataGridView _connections = new();
    private readonly Label _connectionsCount = new();
    private readonly Label _connectionsFreshness = new() { AutoSize = true, Margin = new Padding(12, 8, 0, 0) };
    private DateTime _lastSeenConnectionUtc;
    private long _observedConnectionEpoch;
    private bool _lastConnectionsFresh;
    private readonly InsetSearchTextBox _connectionsSearch = new();
    private const int MaxVisibleConnections = 350;
    private ConnectionInfo[] _visibleConnections = Array.Empty<ConnectionInfo>();
    private bool _connectionsRebinding;
    private int _connectionsRebindCount;
    private DateTime _lastConnectionsRefreshUtc = DateTime.MinValue;
    private readonly SmoothDataGridView _diagnostics = new();
    private readonly Label _diagnosticsSummary = new OutlinedUiLabel();
    private DarkTabHost? _diagnosticsTabs;
    private Button? _diagnosticsRunButton;
    private ToolStripMenuItem? _providerUpdateMenuItem;
    private Button? _connectionCloseButton;
    private ToolStripMenuItem? _connectionCloseMenuItem;
    private Button? _connectionCloseAllButton;
    private ToolStripMenuItem? _connectionCloseAllMenuItem;
    private Button? _connectionsActiveTab;
    private Button? _connectionsClosedTab;
    private bool _showClosedConnections;
    private bool _hasLiveConnectionBaseline;
    private Dictionary<string, ConnectionInfo> _previousLiveConnections = new(StringComparer.Ordinal);
    private readonly List<ConnectionInfo> _recentClosedConnections = new();
    private const int MaxRecentClosedConnections = 350;
    private bool _connectionCloseBusy;
    private CancellationTokenSource? _connectionCloseCancellation;
    private bool _diagnosticsBusy;
    private bool _diagnosticCancelled, _diagnosticFailed;
    private string? _completedDiagnosticReport;
    private const string DiagnosticStartTip = "Проверяет компоненты без изменения маршрутов. Повторное нажатие отменяет проверку.";
    private CancellationTokenSource? _diagnosticsCancellation;
    private bool _providerUpdateBusy;
    private CancellationTokenSource? _providerUpdateCancellation;
    private readonly SmoothDataGridView _diagNodes = new();
    private readonly SmoothDataGridView _settingsSummary = new();
    private readonly SmoothDataGridView _settingsAll = new();
    private readonly Label _settingsState = new();
    private readonly InsetSearchTextBox _settingsSearch = new();
    private readonly DarkOptionComboBox _settingsCategory = new();
    private readonly Label _settingsFilterCount = new();
    private readonly DarkCheckBox _logCollapseWs = new();
    private readonly InsetSearchTextBox _logSearch = new();
    private readonly Label _logViewCount = new();
    private readonly Label _logRange = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
    private readonly DarkOptionComboBox _logPeriod = new(), _logLevel = new();
    private CancellationTokenSource? _archiveSearch;
    private DateTime _archiveRefreshUtc;
    private string _lastRawLogTail = string.Empty;
    // Log I/O is never performed by the 500ms WinForms UI timer.
    // A single background read coalesces concurrent refresh requests.
    private bool _logReadInFlight;
    private bool _logViewDirty;
    // Kept on the Form, not as a local in BuildHeader: both settings and UI tests use it.
    private DarkTabHost? _settingsTabs;
    private TableLayoutPanel? _settingsLayout;
    private readonly DarkCheckBox _autostart = new() { Text = "Запускать Watchdog при входе в Windows", Dock = DockStyle.Fill, AutoEllipsis = true, Enabled = false };
    private readonly Label _autostartState = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleRight };
    private bool _autostartBusy;
    private Panel? _settingsScrollHost;
    private Panel? _proxyScrollHost;
    private TableLayoutPanel? _proxyLayout;
    private Control? _proxyIntro;
    private Label? _autoModeDescription;
    private Label? _manualModeDescription;
    private readonly DarkOptionComboBox _proxyRouteCombo = new();
    private Button? _proxyRefreshButton;
    private bool _layoutSelfTestActive;
    private readonly ListView _events = new();
    private readonly RichTextBox _logs = new();
    private readonly TimeSeriesPanel _latChart = new() { Caption = "Задержка", Unit = " ms", LineColor = Color.FromArgb(85, 169, 255) };
    private readonly TimeSeriesPanel _speedChart = new() { Caption = "Реальная скорость", Unit = " Mbps", LineColor = Color.FromArgb(76, 203, 118) };
    private readonly DarkOptionComboBox _historyRange = new();
    private readonly DarkOptionComboBox _historyNode = new();
    private readonly Label _historyLatencySummary = new();
    private readonly Label _historySpeedSummary = new();
    private readonly Label _historyScoreSummary = new();
    private readonly Label _historyPurpose = new();
    private HistoryTarget[]? _archiveTargets;
    private CancellationTokenSource? _archiveCancellation;
    private readonly TimeSeriesPanel _archiveChart = new() { Caption = "Старые снимки скорости · архив", Unit = " Mbps", LineColor = Color.SlateGray };
    private HistoryTarget? _dashboardChartTarget;
    private (HistoryTarget Target, TimeSpan Range)? _historyChartTarget;
    private const string HistoryLegend = "Задержка и оценка усреднены по снимкам. Скорость — по надёжным замерам. Наведите мышь на пунктир для просмотра причины переключения.";
    private TimeSeriesPanel _latChartClone = null!;
    private TimeSeriesPanel _speedChartClone = null!;
    private TimeSeriesPanel _scoreChartClone = null!;

    private readonly Label _compactStatus = new();
    private readonly Label _compactRoute = new();
    private readonly Label _compactNode = new();
    private readonly Label _compactLatency = new();
    private readonly Label _compactSpeed = new();
    private readonly Label _compactReliability = new();
    private readonly Label _compactNetwork = new();
    private readonly ProgressBar _compactProgress = new();
    private readonly DarkOptionComboBox _compactRouteCombo = new();
    private readonly DarkOptionComboBox _compactUnmatchedCombo = new();
    private readonly Label _compactUnmatchedStateDot = new();

    private readonly TableLayoutPanel _headerLayout = new BufferedUiTableLayoutPanel();
    private readonly TableLayoutPanel _headerQuick = new BufferedUiTableLayoutPanel();
    private readonly TableLayoutPanel _dashboardRoot = new BufferedUiTableLayoutPanel();
    private TableLayoutPanel? _dashboardSummary;
    private TableLayoutPanel? _dashboardMetrics;
    private readonly DarkOptionComboBox _dashboardPresetCombo = new();
    private readonly DarkOptionComboBox _dashboardNodeCombo = new();
    private readonly DarkOptionComboBox _dashboardTrafficCombo = new();
    private bool _dashboardPresetPending;
    private bool _dashboardTrafficPending;
    private string _dashboardNodesFingerprint = string.Empty;
    private readonly Panel _dashboardLower = new();

    private volatile EngineSnapshot _snap = new();
    // Stable shortcuts: everyday pages 1-4, advanced-only pages 5-8.
    private static readonly string[] KeyboardShortcutPages =
    {
        "dash", "nodes", "diag", "help",
        "history", "connections", "logs", "settings", "rules"
    };

    private bool _allowExit;
    private bool _hidingToTray;
    private bool _syncingControls;
    private Icon? _dynamicIcon;
    private TraySignalKind? _lastIconKind;
    private int _lastIconColorArgb;
    private int _lastIconCalDone = -1;
    private int _lastIconCalTotal = -1;
    private Rectangle _normalBounds;
    private string _currentPage = "dash";
    private bool _navigationStyleInitialized;
    private UiMode _appliedMode = (UiMode)(-1);
    private bool? _pendingUnmatchedVpn;
    // Multiple route selectors/tray commands share one underlying Mihomo
    // target; never let a slower earlier PUT overwrite a later UI choice.
    private bool _smartRouteCommandBusy;
    private bool _unmatchedCommandBusy;
    private DateTime _pendingUnmatchedSinceUtc;
    private DateTime _trafficFailureUntil;
    private MainTrafficRoute TrafficFor(EngineSnapshot state)
    {
        var observation = _engine.MainTraffic;
        // Offline publication invalidates the observation. A successful command
        // can subsequently confirm a route before the engine's next full tick.
        return observation.Current(state.ApiOnline || observation.ConfirmedUtc > _engine.LastPublishUtc,
            _engine.Config.LoopIntervalMs);
    }
    private string LastTrafficRead()
    {
        var stamp = _engine.MainTraffic.ConfirmedUtc;
        return stamp == default ? "Подтверждения ещё нет" : $"Последнее подтверждение · {stamp.ToLocalTime():dd.MM HH:mm:ss}";
    }
    private static string TrafficCaption(MainTrafficRoute route) => route switch
    {
        MainTrafficRoute.Direct => "напрямую",
        MainTrafficRoute.Vpn => "через VPN",
        MainTrafficRoute.Other => "другой маршрут",
        _ => "не проверено"
    };
    private void ReconcileTraffic()
    {
        if (_pendingUnmatchedVpn.HasValue && DateTime.UtcNow - _pendingUnmatchedSinceUtc > TimeSpan.FromSeconds(12))
        {
            _pendingUnmatchedVpn = null;
            _trafficFailureUntil = DateTime.UtcNow.AddSeconds(8);
        }
    }
    private bool _pendingBlink;
    private bool _loadingSettingsEditors;
    private readonly SettingsDraft _settingsDraft = new();
    private bool _settingsDirty => _settingsDraft.Count != 0;
    private Button? _discardSettings, _saveSettings;
    private bool _offerAllSettings;
    private string _speedSettingsHelp = "";
    private bool _settingsRestartRequired;
    private bool _transientUiActive;
    // Duplicate Resize/DPI notifications for identical geometry must not
    // force four nested layouts plus hundreds of grid column assignments.
    private (int Width, int Height, int Dpi, UiMode Mode)? _lastResponsiveLayout;
    private int _responsiveLayoutPassCount;
    internal int ResponsiveLayoutPassCount => _responsiveLayoutPassCount;
    private bool _firstRunTutorialPending;
    private bool _firstRunTutorialShowing;
    private long _uiPulseCount;
    private DateTime _lastUiHeartbeatAttemptUtc = DateTime.MinValue;
    private int _uiHeartbeatWritePending;
    private long _lastUiHeartbeatErrorLogTicks;
    private DateTime _lastUiRefreshErrorLogUtc = DateTime.MinValue;
    private DateTime _lastChartQueryErrorLogUtc = DateTime.MinValue;
    // Only one potentially expensive history scan at a time. Stale requests
    // are cancelled when the user switches node/range/page, preventing chart
    // results from updating a different selection after a slow SQLite read.
    private readonly SemaphoreSlim _chartQueryGate = new(1, 1);
    private CancellationTokenSource? _chartQueryCancellation;
    private (string Page, HistoryTarget Target, TimeSpan Range)? _activeChartRequest;
    private bool _updatingHistoryNodeList;
    private string _lastEventsSignature = string.Empty;
    private string _lastNodesSignature = string.Empty;
    private string _lastDiagnosticNodesSignature = string.Empty;
    // Stable node snapshots never cause scheduled full-grid rebuilds.
    // Quarantine countdown is included in NodeGridSignature instead.
    private long _uiHeartbeatSaved;
    private readonly Font _boldGridFont;
    private long _lastLogLength = -1;
    private DateTime _lastLogWriteUtc = DateTime.MinValue;

    // Visual system 2.0: consistent charcoal surfaces, a single blue accent,
    // readable text contrast and calm status cards (no layered opacity effects).
    private readonly Color Bg = DarkUiPalette.Bg;
    private readonly Color Surface = DarkUiPalette.Surface;
    private readonly Color Surface2 = DarkUiPalette.Surface2;
    private readonly Color CardBg = Color.FromArgb(16, 26, 42);
    private readonly Color Border = DarkUiPalette.Border;
    private readonly Color Accent = Color.FromArgb(61, 139, 255);
    private readonly Color TextColor = DarkUiPalette.Text;
    private readonly Color Muted = DarkUiPalette.Muted;

    public MainForm(WatchdogEngine engine, AppLog log, bool resetUi, bool startHidden = false, bool suppressTray = false)
    {
        _engine = engine;
        _log = log;
        _uiPrefs = UiPreferences.Load();

        Text = $"Clash Smart Watchdog V{BuildInfo.Version}";
        Icon = SystemIcons.Shield;
        BackColor = Bg;
        ForeColor = TextColor;
        DoubleBuffered = true;
        Font = new Font("Segoe UI", 9.5f);
        _boldGridFont = new Font(Font, FontStyle.Bold);
        AutoScaleMode = AutoScaleMode.Dpi;
        Size = new Size(1289, 936);
        MinimumSize = new Size(880, 580);
        StartPosition = FormStartPosition.CenterScreen;

        _tips.AutoPopDelay = 12000;
        _tips.InitialDelay = 750;
        _tips.ReshowDelay = 750;
        _tips.ShowAlways = false;
        _tips.BackColor = Surface2;
        _tips.ForeColor = TextColor;
        _tips.OwnerDraw = true;
        _tips.Popup += (_, e) =>
        {
            if (e.AssociatedControl is ComboBox { DroppedDown: true } ||
                e.AssociatedControl is DataGridView grid && IsGridListOpen(grid))
            {
                e.Cancel = true;
                return;
            }
            var text = ReferenceEquals(e.AssociatedControl, _gridTipTarget) && _gridTipVisible
                ? _gridTipText : e.AssociatedControl == null ? "" : _tips.GetToolTip(e.AssociatedControl);
            if (string.IsNullOrWhiteSpace(text))
            {
                e.ToolTipSize = new Size(Math.Clamp(e.ToolTipSize.Width + 12, 120, 520), Math.Max(30, e.ToolTipSize.Height + 8));
                return;
            }
            var measured = TextRenderer.MeasureText(
                text, Font, new Size(490, 1000),
                TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            e.ToolTipSize = new Size(Math.Clamp(measured.Width + 16, 120, 520), Math.Max(30, measured.Height + 10));
        };
        _tips.Draw += (_, e) =>
        {
            e.Graphics.Clear(Bg);
            UiCorners.Draw(e.Graphics, e.Bounds, LogicalToDeviceUnits(6), Color.FromArgb(31, 36, 45), Color.FromArgb(70, 81, 99));
            TextRenderer.DrawText(
                e.Graphics, e.ToolTipText, Font, Rectangle.Inflate(e.Bounds, -7, -4),
                Color.FromArgb(238, 241, 246),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        };
        _gridTipTimer.Tick += (_, _) => ShowScheduledGridTip();

        BuildUi();
        BuildTray(!suppressTray);
        WireEvents();
        _trayRestoreRefreshTimer.Tick += (_, _) =>
        {
            _trayRestoreRefreshTimer.Stop();
            if (IsDisposed || Disposing || !Visible || WindowState == FormWindowState.Minimized) return;
            try
            {
                RefreshUi();
                RefreshCharts();
                Invalidate(true);
            }
            catch (Exception ex)
            {
                _log.Error("UI-RESTORE", "Deferred restore refresh failed: " + ex);
            }
        };
        _pagePreferenceSaveTimer.Tick += (_, _) =>
        {
            _pagePreferenceSaveTimer.Stop();
            _uiPrefs.Save();
        };
        _settingsFilterTimer.Tick += (_, _) =>
        {
            _settingsFilterTimer.Stop();
            if (!IsDisposed && !Disposing) RefreshSettingsEditors();
        };
        _logFilterTimer.Tick += (_, _) =>
        {
            _logFilterTimer.Stop();
            if (IsDisposed || Disposing) return;
            if (_currentPage == "logs") ApplyLogView();
            else _logViewDirty = true;
        };

        if (!resetUi) LoadWindowState();
        _normalBounds = Bounds;

        var initialMode = _uiPrefs.CurrentMode;
        if (initialMode == UiMode.Compact && startHidden)
            initialMode = _uiPrefs.FullMode;
        // Persisted Compact must open as an actual compact window at startup,
        // not retain the 1289x936 full-mode constructor size.
        ApplyUiMode(initialMode, resizeWindow: initialMode == UiMode.Compact);
        ApplyResponsiveLayout();

        if (!string.IsNullOrWhiteSpace(_uiPrefs.LastPage) && _pages.ContainsKey(_uiPrefs.LastPage) && IsPageAllowed(_uiPrefs.LastPage))
            ShowPage(_uiPrefs.LastPage);
        else
            ShowPage("dash");

        if (startHidden)
        {
            // The application runs under a form-independent ApplicationContext.
            // Do NOT minimize/show/hide the main form during startup: the tray owns
            // the user's first interaction, and Form.Shown is not a startup barrier.
            ShowInTaskbar = false;
        }
        else if (!_uiPrefs.OnboardingCompleted)
        {
            // Shown may race with game activation; queue, but never force a
            // modal tutorial over a different foreground application.
            _firstRunTutorialPending = true;
            Shown += (_, _) => BeginInvoke((Action)TryShowFirstRunTutorial);
        }

        _uiTimer.Interval = Math.Max(500, _engine.Config.UiRefreshMs);
        _uiTimer.Tick += (_, _) =>
        {
            try { RefreshUi(); }
            catch (Exception ex)
            {
                var now = DateTime.UtcNow;
                if ((now - _lastUiRefreshErrorLogUtc).TotalSeconds >= 15)
                {
                    _lastUiRefreshErrorLogUtc = now;
                    _log.Error("UI-REFRESH", "Refresh failed; tray loop remains available: " + ex);
                }
            }
        };

        _chartTimer.Interval = 10000;
        _chartTimer.Tick += (_, _) =>
        {
            if (!Visible || WindowState == FormWindowState.Minimized) return;
            try { RefreshCharts(); }
            catch (Exception ex) { _log.Error("UI-CHART", "Chart refresh failed: " + ex); }
        };

        _updateCheckTimer.Tick += async (_, _) =>
        {
            if (_updateCheckBusy || _updateCenter?.BackgroundCheckDue != true) return;
            await NotifyAboutGitHubUpdateAsync();
        };

        // Lightweight UI-thread timer is independent of every grid/chart/telemetry refresh.
        // It only samples the message loop; persistence is dispatched off the UI thread.
        _uiHeartbeatTimer.Interval = 1000;
        _uiHeartbeatTimer.Tick += (_, _) => SampleUiHeartbeat();
        // Shown is not a reliable scheduler for --tray: a minimized/hidden Form may
        // never raise it. The owning UI message loop arms these timers explicitly.
        // See AppHost.SignalUiReadyFromMessageLoop / RunUiLoopSelfTest.InitialProbe.
    }

    internal bool TrayReady => _tray.Icon != null && _tray.ContextMenuStrip != null;

    internal long UiPulseCount => Interlocked.Read(ref _uiPulseCount);
    internal long UiHeartbeatSavedCount => Interlocked.Read(ref _uiHeartbeatSaved);

    internal bool UiHeartbeatArmed => _uiHeartbeatTimer.Enabled;

    internal void ArmUiTimersFromMessageLoop()
    {
        // Called only from BeginInvoke on the Form's STA thread, after handle creation.
        // Never gate core message processing or tray responsiveness on Form.Shown.
        if (IsDisposed || Disposing || !IsHandleCreated || InvokeRequired)
            throw new InvalidOperationException("UI timers must be armed on the live MainForm UI thread.");
        if (_uiHeartbeatTimer.Enabled) return;
        _uiHang.Start();
        _uiHeartbeatTimer.Start();
        _uiTimer.Start();
        _chartTimer.Start();
        _updateCheckTimer.Start();
        _log.Info("UI-LOOP", $"UI timers armed by live message-loop callback; refreshMs={_uiTimer.Interval}; heartbeatMs={_uiHeartbeatTimer.Interval}; handleCreated={IsHandleCreated}; visible={Visible}; windowState={WindowState}");
    }

    internal void OpenFromStartup() => ShowMonitor();

    internal bool ExerciseTrayOpenForSelfTest()
    {
        // Invoke the SAME context-menu command as a user (without injecting native
        // mouse input into a headless CI desktop). Never select a routing command.
        var open = _trayMenu.Items.OfType<ToolStripMenuItem>()
            .FirstOrDefault(item => item.Text == "Открыть Watchdog");
        if (open == null || !open.Enabled) return false;
        open.PerformClick();
        return Visible && WindowState == FormWindowState.Normal && ShowInTaskbar;
    }

    internal void HideAfterSelfTestOpen()
    {
        // Exercise the EXACT production hide path in the staged UI test, too.
        HideToTray();
    }

    internal void RequestSelfTestExit()
    {
        // The normal FormClosing policy intentionally turns Close into "hide to tray".
        // A staged lifecycle test must be able to terminate the real message loop cleanly,
        // so explicitly authorize this one controlled close instead of calling
        // Application.ExitThread(), which FormClosing would cancel.
        _allowExit = true;
        if (!IsDisposed && !Disposing) Close();
    }

    // Layout smoke for Windows CI: exercises minimum, normal and wide window sizes.
    // Does not impersonate a DPI change: real 100-200% and multi-monitor moves
    // require an interactive Windows desktop and are documented separately.
    internal string LastResponsiveLayoutFailure { get; private set; } = "";

    internal bool ExerciseResponsiveLayoutForSelfTest()
    {
        LastResponsiveLayoutFailure = "";
        bool LayoutFailure(int checkpoint)
        {
            LastResponsiveLayoutFailure =
                $"checkpoint={checkpoint}; page={_currentPage}; size={ClientSize.Width}x{ClientSize.Height}; " +
                $"proxyCombo={_proxyRouteCombo.Height}/{_proxyRouteCombo.PreferredHeight}; " +
                $"proxyRefresh={_proxyRefreshButton?.Height}; " +
                $"settings={_settingsSummary.ClientSize.Width}x{_settingsSummary.ClientSize.Height}; " +
                $"settingsScroll={_settingsSummary.ScrollBars}/{_settingsAll.ScrollBars}; " +
                $"connectionSearch={_connectionsSearch.Bounds}; close={_connectionCloseButton?.Bounds}; " +
                $"toolbar={_connectionsSearch.Parent?.ClientRectangle}";
            _log.Warn("UI-LAYOUT-SELFTEST", LastResponsiveLayoutFailure);
            return false;
        }
        // Exercise actual state icons on the Windows STA runner without showing balloons.
        if (!WatchdogEngine.RunVerifiedSwitchSelfTest())
        {
            _log.Error("UI-LAYOUT-SELFTEST", "Verified manual-safe Mihomo switching regression failed.");
            return LayoutFailure(1);
        }
        if (!WatchdogEngine.RunConnectionScopeSelfTest())
        {
            _log.Error("UI-LAYOUT-SELFTEST", "Exact Mihomo chain scope regression failed.");
            return LayoutFailure(1);
        }
        if (!SpeedProbeTransfer.RunSelfTest())
        {
            _log.Error("UI-LAYOUT-SELFTEST", "Cancellable bounded speed stream regression failed.");
            return LayoutFailure(1);
        }
        if (!WatchdogEngine.CanRestoreAfterRestart("Smart", "DIRECT", "DIRECT", new[] { "Smart" }, TimeSpan.FromSeconds(5), true) ||
            WatchdogEngine.CanRestoreAfterRestart("Smart", "Other", "DIRECT", new[] { "Smart" }, TimeSpan.FromSeconds(5), true) ||
            WatchdogEngine.CanRestoreAfterRestart("Smart", "DIRECT", "DIRECT", new[] { "Smart" }, TimeSpan.FromSeconds(61), true) ||
            WatchdogEngine.CanRestoreAfterRestart("Smart", "DIRECT", "DIRECT", new[] { "Smart" }, TimeSpan.FromSeconds(5), false) ||
            WatchdogEngine.CanRestoreAfterRestart("Smart", "DIRECT", "DIRECT", Array.Empty<string>(), TimeSpan.FromSeconds(5), true) ||
            !AppConfig.RunFastFailoverMigrationSelfTest() || !SettingsDraft.RunSelfTest() || !SpeedExplanationSelfTest() ||
            !_engine.ExerciseBalancedRankingForSelfTest() ||
            !EngineHeartbeatSupervisor.RunSelfTest() ||
            !AppLog.RunSelfTest() || !MihomoLiveLog.RunSelfTest() ||
            !WebSocketReconnectPolicy.RunSelfTest() ||
            !StatusPresentation.RunSelfTest() || !DashboardEventDisplay.RunSelfTest() ||
            !LogViewFormatter.RunSelfTest() || !LogTextViewport.RunSelfTest() ||
            !UiWindowPlacement.RunSelfTest() || !ChartCoalescingRunSelfTest() ||
            !NodeGridSignatureSelfTest())
            return LayoutFailure(1);
        if (!Visible || InvokeRequired) return LayoutFailure(2);
        // Normal operation has one stable desktop geometry. Narrow sizes below
        // are intentionally exercised only while UI self-testing is active.
        if (_appliedMode != UiMode.Compact &&
            (Size != new Size(LogicalToDeviceUnits(1289), LogicalToDeviceUnits(936)) ||
             MinimumSize != MaximumSize || MaximizeBox))
            return LayoutFailure(33);
        var previousBounds = Bounds;
        var previousNormalBounds = _normalBounds;
        var previousPage = _currentPage;
        var previousMode = _appliedMode;
        var previousQuickPage = _sidebarQuickPage;
        _layoutSelfTestActive = true;
        ApplyWindowSizeConstraints(_appliedMode);
        try
        {
            if (_appliedMode != UiMode.Advanced)
                ApplyUiMode(UiMode.Advanced, resizeWindow: false);
            // Check EACH page at EACH window size, not just the last (widest)
            // size. Previously the 880x580 test covered only the shell while
            // Proxy/Settings were inspected after the form reached 1600x900.
            foreach (var logical in new[] { new Size(880, 580), new Size(1040, 700), new Size(1280, 840), new Size(1600, 900) })
            {
                Size = new Size(LogicalToDeviceUnits(logical.Width), LogicalToDeviceUnits(logical.Height));
                ApplyResponsiveLayout();
                // A redundant native Resize event at the identical size
                // must not repeat expensive full responsive layout passes.
                var layoutPasses = ResponsiveLayoutPassCount;
                ApplyResponsiveLayout();
                if (ResponsiveLayoutPassCount != layoutPasses)
                    return LayoutFailure(21);
                PerformLayout();
                if (_pageHost.Width <= 0 || _pageHost.Height <= 0 || _header.Height <= 0 || _sidebar.Width <= 0 ||
                    _fullView.GetRowSpan(_sidebar) != 2 || _header.Bounds.IntersectsWith(_sidebar.Bounds) ||
                    _dashboardRoot.RowCount != 4 ||
                    _unmatchedCombo.Items.Count != 2 ||
                    !string.Equals(_unmatchedCombo.Items[0]?.ToString(), "Напрямую", StringComparison.Ordinal) ||
                    _dashboardPresetCombo.Parent is null ||
                    _dashboardNodeCombo.Parent is null || _dashboardTrafficCombo.Parent is null)
                    return LayoutFailure(3);

                // Prove the pinned three-page quick settings are available at
                // every viewport, independent of navigation scroll position.
                if (_sideLayout.GetRow(_sidebarQuickHost) != 2 ||
                    _sideLayout.GetRow(_modePanel) != 3 ||
                    _sidebarQuickPages.Count != 4 ||
                    _sidebarRouteTiles.Count != UiText.RouteOptions.Length ||
                    UiText.RouteOptions.Length != 11 ||
                    _sidebarPresetTiles.Count != _engine.Config.Presets.Count ||
                    _sidebarTrafficTiles.Count != 2 ||
                    _sidebarQuickHost.Height <= 0)
                    return LayoutFailure(22);
                foreach (var quickPage in new[] { 0, 1, 2, 3 })
                {
                    ShowSidebarQuickPage(quickPage);
                    _sidebarQuickTilesHost.PerformLayout();
                    if (_sidebarQuickPages.Count(page => page.Visible) != 1 ||
                        !_sidebarQuickPages[quickPage].Visible ||
                        string.IsNullOrWhiteSpace(_sidebarQuickStatus.Text))
                        return LayoutFailure(23);
                    var tilePage = _sidebarQuickPages[quickPage];
                    tilePage.PerformLayout();
                    // The page can be wider than the outer padded sidebar.
                    // Assert against ancestor clipping, not only the page itself.
                    var visibleSidebar = _sidebarQuickHost.RectangleToScreen(_sidebarQuickHost.ClientRectangle);
                    var visibleTilesHost = _sidebarQuickTilesHost.RectangleToScreen(_sidebarQuickTilesHost.ClientRectangle);
                    foreach (Control tile in tilePage.Controls)
                    {
                        var tileScreen = tile.RectangleToScreen(tile.ClientRectangle);
                        if (quickPage == 0 && tile is DarkTileButton routeTile && !routeTile.LabelFitsForSelfTest())
                        {
                            _log.Warn("UI-LAYOUT-SELFTEST", $"Route label clipped: {routeTile.Text}; bounds={routeTile.Bounds}; font={routeTile.Font.Size}");
                            return LayoutFailure(38);
                        }
                        if (!tile.Visible && tile == _sidebarRouteTiles["Relay-WARP-Smart"]) continue;
                        if (!tile.Visible || tile.Width <= 0 ||
                            tile.Parent != tilePage || !tilePage.ClientRectangle.Contains(tile.Bounds) ||
                            !visibleSidebar.Contains(tileScreen) || !visibleTilesHost.Contains(tileScreen))
                            return LayoutFailure(24);
                        for (Control? parent = tilePage.Parent; parent is not null; parent = parent.Parent)
                            if (!parent.RectangleToScreen(parent.ClientRectangle).Contains(tileScreen))
                                return LayoutFailure(24);
                    }
                }
                // All mode selectors must remain inside their 128/114px footer;
                // WinForms used to crop their 34px MinimumSize in 29px rows.
                foreach (var button in _uiModeButtons.Values)
                    if (button.Parent is null ||
                        !button.Parent.ClientRectangle.Contains(button.Bounds))
                        return LayoutFailure(34);

                if (_brandBlock.Controls.OfType<WatchdogBrandMark>().SingleOrDefault() is not { } brand ||
                    !brand.WordmarkFits)
                    return LayoutFailure(35);

                // Button.PerformClick exercises actual navigation handlers without
                // Windows mouse injection or any real Mihomo routing operation.
                foreach (var key in new[] { "dash", "nodes", "settings", "connections", "history", "diag", "logs", "help" })
                {
                    if (!_navButtons.TryGetValue(key, out var button) || !button.Enabled)
                        return LayoutFailure(4);
                    button.PerformClick();
                    if (_currentPage != key) return LayoutFailure(5);
                    // Inspect the real native WinForms tree after every
                    // transition at every viewport size. The old implementation
                    // hid all eight pages and exposed intermediate blank frames.
                    if (!_pages[key].Visible ||
                        _pages.Values.Count(page => page.Visible) != 1 ||
                        _pageHost.Controls.GetChildIndex(_pages[key]) != 0)
                        return LayoutFailure(19);
                    // Clicking the same tab again must not trigger another
                    // full page swap, lose the visible page or reorder Z-index.
                    button.PerformClick();
                    if (_pages.Values.Count(page => page.Visible) != 1 ||
                        !_pages[key].Visible ||
                        _pageHost.Controls.GetChildIndex(_pages[key]) != 0)
                        return LayoutFailure(20);

                    if (key == "dash")
                    {
                        // Buttons must be entirely visible, including their bottom border.
                        if (_diagnosticsQuick.Parent is null || _openClashButton.Parent is null ||
                            !_diagnosticsQuick.Parent.ClientRectangle.Contains(_diagnosticsQuick.Bounds) ||
                            !_openClashButton.Parent.ClientRectangle.Contains(_openClashButton.Bounds))
                            return LayoutFailure(36);

                        // Test the actual native selector viewport, not only
                        // the logical header row. WinForms ComboBox has a
                        // minimum native height and used to be cropped.
                        foreach (var combo in new[] { _routeCombo, _preset, _unmatchedCombo })
                        {
                            var holder = combo.Parent;
                            if (holder is null ||
                                holder.ClientSize.Height < LogicalToDeviceUnits(28) ||
                                combo.Bottom > holder.ClientSize.Height + LogicalToDeviceUnits(2))
                                return LayoutFailure(16);
                        }
                        // All three controls occupy the same width and baseline;
                        // the traffic status must not steal space from its selector.
                        var routeTop = _routeCombo.PointToScreen(Point.Empty).Y;
                        if (new[] { _preset, _unmatchedCombo }.Any(combo =>
                            Math.Abs(combo.Width - _routeCombo.Width) > LogicalToDeviceUnits(2) ||
                            combo.PointToScreen(Point.Empty).Y != routeTop))
                            return LayoutFailure(39);
                        if (_dashboardSummary is null || _dashboardMetrics is null ||
                            _dashboardRoot.GetRow(_dashboardMetrics) != 0 ||
                            _dashboardRoot.GetRow(_dashboardLower) != 1 ||
                            _dashboardRoot.GetRow(_dashboardSummary) != 2)
                            return LayoutFailure(13);
                        // Long Russian diagnostics should not be clipped by
                        // the old fixed-height summary row in Advanced mode.
                        if (_dashboardRoot.RowStyles[2].Height < LogicalToDeviceUnits(186))
                            return LayoutFailure(14);
                        // Geometry regression: both real GDI chart surfaces
                        // must occupy their allocated grid cell, not their
                        // small constructor DefaultSize (200x100).
                        if (_latChart.Parent is not TableLayoutPanel charts ||
                            _speedChart.Parent != charts ||
                            _latChart.Dock != DockStyle.Fill ||
                            _speedChart.Dock != DockStyle.Fill)
                            return LayoutFailure(11);
                        charts.PerformLayout();
                        var widths = charts.GetColumnWidths();
                        if (widths.Length < 2 ||
                            _latChart.Width < widths[0] - LogicalToDeviceUnits(24) ||
                            _speedChart.Width < widths[1] - LogicalToDeviceUnits(24) ||
                            _latChart.Bounds.IntersectsWith(_speedChart.Bounds))
                            return LayoutFailure(12);
                    }

                    if (key == "connections" &&
                        (_connectionCloseButton is null ||
                         Math.Abs(_connectionsSearch.Height - _connectionCloseButton.Height) > 1 ||
                         _connectionsSearch.Parent is null ||
                         !_connectionsSearch.Parent.ClientRectangle.Contains(_connectionsSearch.Bounds)))
                        return LayoutFailure(37);

                    if (key == "diag" && (_diagnosticsSummary.Parent is null ||
                        !_diagnosticsSummary.Parent.ClientRectangle.Contains(_diagnosticsSummary.Bounds) ||
                        _diagnostics.Height < LogicalToDeviceUnits(80) ||
                        TextRenderer.MeasureText("Пропуск", _diagnostics.Font).Width > _diagnostics.Columns[0].Width - LogicalToDeviceUnits(4)))
                        return LayoutFailure(40);

                    if (key == "nodes")
                    {
                        if (_proxyRefreshButton is null ||
                            _proxyRefreshButton.Text != ProfileUpdateCaption ||
                            TextRenderer.MeasureText(ProfileUpdateCaption, _proxyRefreshButton.Font).Width +
                                _proxyRefreshButton.Padding.Horizontal > _proxyRefreshButton.ClientSize.Width ||
                            Math.Abs(_proxyRouteCombo.Height - _proxyRefreshButton.Height) > LogicalToDeviceUnits(2) ||
                            Math.Abs(_proxyRouteCombo.PointToScreen(Point.Empty).Y - _proxyRefreshButton.PointToScreen(Point.Empty).Y) > LogicalToDeviceUnits(1) ||
                            _proxyRouteCombo.Height < LogicalToDeviceUnits(28))
                            return LayoutFailure(25);
                        if (_proxyScrollHost is null || _proxyLayout is null ||
                            !_proxyScrollHost.AutoScroll ||
                            !ReferenceEquals(_proxyLayout.Parent, _proxyScrollHost) ||
                            _proxyLayout.Height < LogicalToDeviceUnits(690) ||
                            _pinNodeButton is null || _autoNodeButton is null)
                            return LayoutFailure(6);

                        // The manual buttons are intentionally below the fold in
                        // small windows. Verify BOTH become physically visible when
                        // the scroll host reaches its bottom. Otherwise AutoScroll
                        // can look enabled while its action row is unreachable.
                        _proxyScrollHost.AutoScrollPosition = new Point(0, _proxyLayout.Height);
                        _proxyScrollHost.PerformLayout();
                        _proxyLayout.PerformLayout();
                        var viewport = new Rectangle(Point.Empty, _proxyScrollHost.ClientSize);
                        var pinRect = _proxyScrollHost.RectangleToClient(
                            _pinNodeButton.RectangleToScreen(_pinNodeButton.ClientRectangle));
                        var autoRect = _proxyScrollHost.RectangleToClient(
                            _autoNodeButton.RectangleToScreen(_autoNodeButton.ClientRectangle));
                        if (!viewport.IntersectsWith(pinRect) || !viewport.IntersectsWith(autoRect))
                            return LayoutFailure(7);
                        _proxyScrollHost.AutoScrollPosition = Point.Empty;
                        // The 880px WinApp capture previously showed only
                        // explanatory cards, with the node table below the fold.
                        // Assert an actual visible part of its data grid remains.
                        if (logical.Width == 880)
                        {
                            if (_headerQuick.Visible ||
                                _proxyLayout.RowStyles[0].Height > LogicalToDeviceUnits(1) ||
                                !_proxyRouteCombo.Visible ||
                                _proxyRouteCombo.Parent is null)
                                return LayoutFailure(17);
                            _proxyScrollHost.PerformLayout();
                            _proxyLayout.PerformLayout();
                            var nodeArea = _proxyScrollHost.RectangleToClient(
                                _nodes.RectangleToScreen(_nodes.ClientRectangle));
                            if (nodeArea.Top >= _proxyScrollHost.ClientSize.Height - LogicalToDeviceUnits(84))
                                return LayoutFailure(18);
                        }
                    }

                    if (key == "settings")
                    {
                        // On narrow windows the secondary page gets its space
                        // back while Overview and Proxy keep global controls.
                        if (logical.Width == 880 && _headerQuick.Visible)
                            return LayoutFailure(10);
                        if (_settingsTabs is null || _settingsLayout is null ||
                            _settingsLayout.RowStyles.Count < 3 ||
                            _settingsLayout.RowStyles[2].Height < LogicalToDeviceUnits(56) ||
                            _settingsScrollHost is null || !_settingsScrollHost.AutoScroll ||
                            !ReferenceEquals(_settingsLayout.Parent, _settingsScrollHost) ||
                            _settingsLayout.Height < LogicalToDeviceUnits(510) ||
                            _settingsSummary.Parent is null || _settingsAll.Parent is null ||
                            _settingsSummary.ScrollBars != ScrollBars.None ||
                            _settingsAll.ScrollBars != ScrollBars.None ||
                            _settingsSummary.Parent is not DarkGridHost ||
                            _settingsAll.Parent is not DarkGridHost)
                            return LayoutFailure(8);

                        // Verify that the first editable grid really becomes
                        // reachable after scrolling the short settings page.
                        _settingsScrollHost.AutoScrollPosition = new Point(0, _settingsLayout.Height);
                        _settingsScrollHost.PerformLayout();
                        _settingsLayout.PerformLayout();
                        var settingsViewport = new Rectangle(Point.Empty, _settingsScrollHost.ClientSize);
                        var gridRect = _settingsScrollHost.RectangleToClient(
                            _settingsSummary.RectangleToScreen(_settingsSummary.ClientRectangle));
                        if (!settingsViewport.IntersectsWith(gridRect))
                            return LayoutFailure(9);
                        if (logical.Width == 880 && !ExerciseSettingsFiltersForSelfTest())
                            return LayoutFailure(15);
                        _settingsScrollHost.AutoScrollPosition = Point.Empty;
                    }
                }
            }
            // The Basic mode has a smaller allowed page set: verify ALL of
            // its destinations at narrow and full window sizes as well.
            ApplyUiMode(UiMode.Basic, resizeWindow: false);
            foreach (var logical in new[] { new Size(880, 580), new Size(1280, 840) })
            {
                Size = new Size(LogicalToDeviceUnits(logical.Width), LogicalToDeviceUnits(logical.Height));
                ApplyResponsiveLayout();
                PerformLayout();
                foreach (var key in new[] { "dash", "nodes", "diag", "help" })
                {
                    if (!_navButtons.TryGetValue(key, out var button) || !button.Enabled || !button.Visible)
                        return LayoutFailure(26);
                    button.PerformClick();
                    if (_currentPage != key ||
                        _pages.Values.Count(page => page.Visible) != 1 ||
                        !_pages[key].Visible)
                        return LayoutFailure(27);
                }
                if (_navButtons["settings"].Visible || _navButtons["history"].Visible ||
                    _navButtons["connections"].Visible || _navButtons["logs"].Visible)
                    return LayoutFailure(28);
            }
            // Compact uses a completely separate live native control tree.
            ApplyUiMode(UiMode.Compact, resizeWindow: true);
            PerformLayout();
            if (!_compactView.Visible || _fullView.Visible ||
                _compactRouteCombo.Parent is null ||
                _compactUnmatchedCombo.Parent is null ||
                !_compactRouteCombo.Visible || !_compactUnmatchedCombo.Visible ||
                _compactView.ClientSize.Width <= 0 || _compactView.ClientSize.Height <= 0)
                return LayoutFailure(29);
            ApplyUiMode(UiMode.Advanced, resizeWindow: false);
            if (_fullView.Visible == false || _compactView.Visible)
                return LayoutFailure(30);
            // Simulate a live root selector outside all Smart presets. The
            // three route dropdowns must not stay blank or stale, and must
            // remove the synthetic option when Smart mode resumes.
            foreach (var combo in new[] { _routeCombo, _compactRouteCombo, _proxyRouteCombo })
            {
                SelectRouteOption(combo, "CI-Manual-Route");
                if (combo.SelectedItem is not UiOption external ||
                    !string.Equals(external.Key, "CI-Manual-Route", StringComparison.Ordinal) ||
                    !external.Label.StartsWith("Вне Smart:", StringComparison.Ordinal))
                    return LayoutFailure(31);
                SelectRouteOption(combo, UiText.RouteOptions[0].Key);
                if (combo.SelectedItem is not UiOption known ||
                    known.Key != UiText.RouteOptions[0].Key ||
                    combo.Items.Cast<UiOption>().Any(x => x.Key == "CI-Manual-Route"))
                    return LayoutFailure(32);
            }
            return true;
        }
        finally
        {
            _layoutSelfTestActive = false;
            SyncSelectors(_snap);
            ShowSidebarQuickPage(previousQuickPage);
            if (_appliedMode != previousMode && previousMode != (UiMode)(-1))
                ApplyUiMode(previousMode, resizeWindow: false);
            ApplyWindowSizeConstraints(previousMode);
            Bounds = previousBounds;
            _normalBounds = previousNormalBounds;
            ShowPage(previousPage);
            ApplyResponsiveLayout();
        }
    }

    // Exercise the production ShowDialog lifecycle under a live STA message loop.
    // The same editor is used by double-click and the Edit button. A test-only
    // Shown callback cancels it without saving settings or touching Mihomo.
    internal bool ExerciseSettingsEditorCancelForSelfTest()
    {
        if (!Visible || InvokeRequired || _settingsEditorOpen ||
            _settingsTabs is null || _settingsSummary.IsDisposed)
        {
            _log.Warn("UI-SELFTEST", "Settings modal precondition failed: " +
                $"visible={Visible}, wrongThread={InvokeRequired}, editorOpen={_settingsEditorOpen}, " +
                $"tabsReady={_settingsTabs is not null}, disposed={_settingsSummary.IsDisposed}");
            return false;
        }

        var originalPreset = _engine.Config.Preset;
        var originalDirty = _settingsDirty;
        var previousPage = _currentPage;
        var previousQuery = _settingsSearch.Text;
        var previousCategory = _settingsCategory.SelectedIndex;
        var previousTab = _settingsTabs.SelectedIndex;
        var editorShown = false;
        var cancelAvailable = false;
        try
        {
            // The responsive/filter tests just before this test can leave a
            // transient filtered grid. Locate the Preset row only AFTER
            // opening the actual settings page and resetting those filters.
            // Restore every user-facing choice in finally.
            ShowPage("settings");
            _settingsSearch.Clear();
            _settingsCategory.SelectedIndex = 0;
            _settingsTabs.SelectTab(0);
            RefreshSettingsEditors();
            var rowIndex = -1;
            for (var i = 0; i < _settingsSummary.Rows.Count; i++)
                if (string.Equals(_settingsSummary.Rows[i].Tag as string, "Preset", StringComparison.Ordinal))
                {
                    rowIndex = i;
                    break;
                }
            if (rowIndex < 0)
            {
                _log.Warn("UI-SELFTEST", $"Settings Preset row missing after filter reset: rows={_settingsSummary.Rows.Count}, search={_settingsSearch.Text}");
                return false;
            }
            _settingsSummary.CurrentCell = _settingsSummary.Rows[rowIndex].Cells[1];
            OpenSettingEditor(_settingsSummary, rowIndex, 1, 1, modal =>
            {
                // Checking actual Shown guarantees that the modal Windows form,
                // its action buttons and its message loop were constructed.
                editorShown = true;
                cancelAvailable = modal.CancelButton is Button button &&
                    button.Enabled && modal.ClientSize.Width > 0 && modal.ClientSize.Height > 0;
                modal.BeginInvoke((Action)(() =>
                {
                    if (modal.IsDisposed) return;
                    modal.DialogResult = DialogResult.Cancel;
                    modal.Close();
                }));
            });
            var passed = editorShown && cancelAvailable && !_settingsEditorOpen &&
                originalDirty == _settingsDirty &&
                string.Equals(originalPreset, _engine.Config.Preset, StringComparison.Ordinal);
            if (!passed)
                _log.Warn("UI-SELFTEST", $"Settings modal cancel: shown={editorShown}, cancel={cancelAvailable}, dirty={originalDirty == _settingsDirty}, preset={originalPreset == _engine.Config.Preset}, editorFlag={_settingsEditorOpen}");
            return passed;
        }
        catch (Exception ex)
        {
            _log.Error("UI-SELFTEST", "Settings modal regression: " + ex);
            return false;
        }
        finally
        {
            // Reset the test's temporary view state even if a modal fails.
            _settingsCategory.SelectedIndex = previousCategory < 0 ? 0 : previousCategory;
            _settingsSearch.Text = previousQuery;
            _settingsTabs.SelectTab(previousTab);
            ShowPage(previousPage);
        }
    }

    // Exercise the actual inline controls on the Windows STA message loop
    // without modifying any user settings or writing config.json.
    internal bool ExerciseQuickSettingsInlineForSelfTest()
    {
        if (!Visible || InvokeRequired || _settingsTabs is null || _settingsSummary.IsDisposed)
            return false;
        var previousPage = _currentPage;
        var previousMode = _appliedMode;
        var previousQuery = _settingsSearch.Text;
        var previousCategory = _settingsCategory.SelectedIndex;
        var previousTab = _settingsTabs.SelectedIndex;
        var initialPreset = _engine.Config.Preset;
        var initialDirty = _settingsDirty;
        try
        {
            // Settings are intentionally hidden in Basic mode. Exercise their
            // native editors in the same mode that exposes them to the user.
            ApplyUiMode(UiMode.Advanced, resizeWindow: false);
            ShowPage("settings");
            _settingsTabs.SelectTab(0);
            _settingsSearch.Clear();
            _settingsCategory.SelectedIndex = 0;
            RefreshSettingsEditors();
            if (_settingsSummary.ReadOnly || !_settingsSummary.Visible)
            {
                _log.Warn("UI-SELFTEST", $"Inline grid unavailable: readOnly={_settingsSummary.ReadOnly}; visible={_settingsSummary.Visible}; mode={_appliedMode}");
                return false;
            }
            var presetRow = _settingsSummary.Rows.Cast<DataGridViewRow>()
                .FirstOrDefault(row => string.Equals(row.Tag as string, "Preset", StringComparison.Ordinal));
            var boolRow = _settingsSummary.Rows.Cast<DataGridViewRow>()
                .FirstOrDefault(row => string.Equals(row.Tag as string, "SpeedTestEnabled", StringComparison.Ordinal));
            var numericRow = _settingsSummary.Rows.Cast<DataGridViewRow>()
                .FirstOrDefault(row => string.Equals(row.Tag as string, "FailScansToSwitch", StringComparison.Ordinal));
            if (presetRow is null || boolRow is null || numericRow is null ||
                presetRow.Cells[1] is not DataGridViewComboBoxCell presetCell ||
                boolRow.Cells[1] is not DataGridViewComboBoxCell boolCell ||
                numericRow.Cells[1] is not DataGridViewTextBoxCell ||
                !boolCell.Items.Contains("Включено") || !boolCell.Items.Contains("Выключено") ||
                !presetCell.Items.Contains(UiText.FriendlyPreset(initialPreset)))
            {
                _log.Warn("UI-SELFTEST", "Inline row definitions missing or invalid");
                return false;
            }

            BeginInlineSettingEdit(_settingsSummary, presetRow.Index, 1);
            var presetOpened = _settingsSummary.IsCurrentCellInEditMode &&
                _settingsSummary.EditingControl is ComboBox presetEditor &&
                presetEditor.DrawMode == DrawMode.OwnerDrawFixed &&
                presetEditor.BackColor.ToArgb() == DarkUiPalette.Surface2.ToArgb() &&
                presetEditor.ForeColor.ToArgb() == DarkUiPalette.Text.ToArgb();
            if (!presetOpened)
                _log.Warn("UI-SELFTEST", $"Preset editor: editing={_settingsSummary.IsCurrentCellInEditMode}; type={_settingsSummary.EditingControl?.GetType().Name}; draw={(_settingsSummary.EditingControl as ComboBox)?.DrawMode}; back={_settingsSummary.EditingControl?.BackColor}; fore={_settingsSummary.EditingControl?.ForeColor}");
            _settingsSummary.CancelEdit();

            BeginInlineSettingEdit(_settingsSummary, numericRow.Index, 1);
            var numericOpened = _settingsSummary.IsCurrentCellInEditMode &&
                _settingsSummary.EditingControl is TextBox numericEditor &&
                numericEditor.BackColor.ToArgb() == DarkUiPalette.Surface2.ToArgb() &&
                numericEditor.ForeColor.ToArgb() == DarkUiPalette.Text.ToArgb();
            if (!numericOpened)
                _log.Warn("UI-SELFTEST", $"Numeric editor: editing={_settingsSummary.IsCurrentCellInEditMode}; type={_settingsSummary.EditingControl?.GetType().Name}; back={_settingsSummary.EditingControl?.BackColor}; fore={_settingsSummary.EditingControl?.ForeColor}");
            _settingsSummary.CancelEdit();
            return presetOpened && numericOpened && _settingsDirty == initialDirty &&
                string.Equals(initialPreset, _engine.Config.Preset, StringComparison.Ordinal);
        }
        catch (Exception ex)
        {
            _log.Error("UI-SELFTEST", "Quick settings in-cell editor regression: " + ex);
            return false;
        }
        finally
        {
            _settingsSearch.Text = previousQuery;
            _settingsCategory.SelectedIndex = Math.Max(0, previousCategory);
            _settingsTabs.SelectTab(previousTab);
            ApplyUiMode(previousMode, resizeWindow: false);
            ShowPage(previousPage);
        }
    }

    internal bool ExerciseUiPolishForSelfTest()
    {
        var originalMode = _appliedMode;
        var originalPage = _currentPage;
        var originalTab = _settingsTabs!.SelectedIndex;
        var originalQuery = _settingsSearch.Text;
        var originalCategory = _settingsCategory.SelectedIndex;
        var originalDirty = _settingsDirty;
        var originalSpeed = _engine.Config.SpeedTestEnabled;
        var originalPreset = _engine.Config.Preset;
        bool Fail(string detail)
        {
            _log.Warn("UI-POLISH-SELFTEST", detail);
            return false;
        }
        void Capture(string name, Control? control = null)
        {
            // Opt-in render evidence for local QA. No cursor/input injection,
            // desktop capture or production data is involved.
            var directory = Environment.GetEnvironmentVariable("WATCHDOG_UI_CAPTURE_DIR");
            if (string.IsNullOrWhiteSpace(directory)) return;
            Directory.CreateDirectory(directory);
            var source = control ?? this;
            using var bitmap = new Bitmap(source.Width, source.Height);
            source.DrawToBitmap(bitmap, new Rectangle(Point.Empty, source.Size));
            bitmap.Save(Path.Combine(directory, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        static IEnumerable<Control> Descendants(Control root)
        {
            foreach (Control child in root.Controls)
            {
                yield return child;
                foreach (var nested in Descendants(child)) yield return nested;
            }
        }
        try
        {
            var missingHelp = Descendants(this).OfType<Button>().Where(button => button.Text.Length > 0 &&
                string.IsNullOrWhiteSpace(_tips.GetToolTip(button))).Select(button => button.Text).ToArray();
            if (missingHelp.Length > 0) return Fail("Buttons without help: " + string.Join(", ", missingHelp));
            var beforeNode = new NodeStats { Name = "Тестовый сервер A", Alive = true, TotalSuccess = 18,
                EwmaLatency = 25, LastLatency = 25, JitterEwma = 18, SpeedEwmaMbps = 82 };
            var afterNode = new NodeStats { Name = "Тестовый сервер B", Alive = true, TotalSuccess = 20,
                EwmaLatency = 31, LastLatency = 31, JitterEwma = 2, SpeedEwmaMbps = 105 };
            using (var decisionDialog = new NodeDecisionForm(new EngineSnapshot
            {
                ApiOnline = true, Status = EngineStatus.Cooldown, CurrentNode = afterNode.Name, Nodes = [beforeNode, afterNode],
                SpeedCoverage = new SpeedCoverage(400, 390, 34, 24, 21, 200, 120, 36, 1, 1, true),
                DecisionText = "Watchdog выдерживает паузу после подтверждённой смены.",
                ProfileSwitch = new("Smart", "Gaming", beforeNode, afterNode, false, DateTime.UtcNow)
            }, "Gaming"))
            {
                decisionDialog.Show(this);
                decisionDialog.PerformLayout();
                var labels = Descendants(decisionDialog).OfType<Label>().ToArray();
                if (!labels.Any(label => label.Text.StartsWith("Подтверждённая смена", StringComparison.Ordinal)) ||
                    !labels.Any(label => label.Text == "61 мс") || !labels.Any(label => label.Text == "35 мс"))
                    return Fail("Decision comparison does not show verified gaming values");
                if (!labels.Any(label => label.Text.Contains("доступны 390 из 400", StringComparison.Ordinal) &&
                    label.Text.Contains("сопоставимые — 24", StringComparison.Ordinal)))
                    return Fail("Decision comparison does not show speed coverage");
                Capture("node-decision", decisionDialog);
                decisionDialog.Close();
            }
            ApplyUiMode(UiMode.Advanced, resizeWindow: true);
            ShowPage("dash");
            PerformLayout();
            foreach (var control in new Control[] { _sidebar, _sideLayout, _nav, _navButtons["dash"], _sidebarQuickHost })
                _log.Info("UI-GEOMETRY", $"{control.GetType().Name}/{control.Name}: bounds={control.Bounds}; client={control.ClientRectangle}; display={control.DisplayRectangle}; parent={control.Parent?.ClientRectangle}");
            if (_dashboardSummary is null || _dashboardRoot.Parent is not Control viewport)
                return Fail("Overview summary not constructed");
            var summary = _dashboardSummary.RectangleToScreen(_dashboardSummary.ClientRectangle);
            var visibleOverview = viewport.RectangleToScreen(viewport.ClientRectangle);
            if (!visibleOverview.Contains(summary))
                return Fail($"Overview status/guidance clipped: {summary}; viewport={viewport.RectangleToScreen(viewport.ClientRectangle)}");
            var quickSettings = Descendants(_dashboardRoot).First(c => c.Name == "overview-quick-settings");
            if (visibleOverview.IntersectsWith(quickSettings.RectangleToScreen(quickSettings.ClientRectangle)))
                return Fail($"Overview quick settings peek above the fold: quick={quickSettings.RectangleToScreen(quickSettings.ClientRectangle)}; viewport={visibleOverview}; root={_dashboardRoot.Bounds}; margin={quickSettings.Margin}; rows={string.Join(',', _dashboardRoot.RowStyles.Cast<RowStyle>().Select(r => r.Height))}");
            var summaryCards = _dashboardSummary.Controls.Cast<Control>().ToArray();
            if (Math.Abs(summaryCards[0].Width - summaryCards[1].Width) > 1)
                return Fail("Overview peer cards have different widths");
            var metricWidths = _dashboardMetrics!.Controls.Cast<Control>().Select(c => c.Width).ToArray();
            if (metricWidths.Max() - metricWidths.Min() > 1)
                return Fail("Overview metrics have different widths");
            Capture("overview");
            if (_brandBlock.Controls.OfType<WatchdogBrandMark>().SingleOrDefault()?.ExerciseRenderingForSelfTest() != true)
                return Fail("Logo paint did not clear its full background");
            foreach (var button in _navButtons.Values)
            {
                var bounds = button.RectangleToScreen(button.ClientRectangle);
                for (Control? ancestor = button.Parent; ancestor is not null && ancestor != this; ancestor = ancestor.Parent)
                    if (!ancestor.RectangleToScreen(ancestor.ClientRectangle).Contains(bounds))
                        return Fail($"Navigation border clipped by {ancestor.GetType().Name}: {button.Text}; {button.Bounds}");
                using var bitmap = new Bitmap(button.Width, button.Height);
                button.DrawToBitmap(bitmap, button.ClientRectangle);
                if (bitmap.GetPixel(button.Width - 1, button.Height / 2).ToArgb() != button.FlatAppearance.BorderColor.ToArgb())
                    return Fail($"Navigation right edge is not painted: {button.Text}");
                if (bitmap.GetPixel(0, 0).ToArgb() != (button.Parent?.BackColor ?? DarkUiPalette.Bg).ToArgb())
                    return Fail($"Navigation corner is not rounded: {button.Text}");
            }
            if (viewport is ScrollableControl overviewScroll)
            {
                overviewScroll.AutoScrollPosition = new Point(0, _dashboardRoot.Height);
                overviewScroll.PerformLayout();
                var actions = Descendants(_dashboardRoot).OfType<Button>()
                    .Where(button => button.Name.StartsWith("overview-", StringComparison.Ordinal)).ToArray();
                if (actions.Length != 4) return Fail("Overview actions incomplete");
                foreach (var button in actions)
                {
                    var bounds = button.RectangleToScreen(button.ClientRectangle);
                    for (Control? ancestor = button.Parent; ancestor is not null && ancestor != this; ancestor = ancestor.Parent)
                        if (!ancestor.RectangleToScreen(ancestor.ClientRectangle).Contains(bounds))
                            return Fail($"Overview action clipped: {button.Name}; bounds={bounds}; ancestor={ancestor.GetType().Name}");
                }
                overviewScroll.AutoScrollPosition = Point.Empty;
            }


            foreach (var page in new[] { "nodes", "connections", "diag", "logs", "settings", "history", "help", "rules" })
            {
                if (page == "rules") PrepareRulesUiFixtureForSelfTest();
                ShowPage(page);
                _pages[page].PerformLayout();
                if (page == "diag")
                {
                    var diagnosticSnapshot = new EngineSnapshot
                    {
                        CurrentNode = "test", Nodes = [new NodeStats { Name = "test", Alive = true }]
                    };
                    _diagnosticsTabs!.SelectTab(0);
                    _lastDiagnosticNodesSignature = string.Empty;
                    RefreshDiagnosticNodes(diagnosticSnapshot);
                    if (_lastDiagnosticNodesSignature.Length != 0) return Fail("Hidden diagnostic grid was refreshed");
                    _diagnosticsTabs.SelectTab(1);
                    RefreshDiagnosticNodes(diagnosticSnapshot);
                    if (_diagNodes.Rows.Count != 1) return Fail("Visible diagnostic grid was not refreshed");
                    RefreshDiagnosticNodes(_snap);
                    var unsafeResult = new DiagnosticResult { Name = "https://secret.test/group", Details = @"C:\secret\10.1.1.3", Status = "FAIL" };
                    var safeReport = DiagnosticPresentation.CompletedReport([unsafeResult,
                        new DiagnosticResult { Name = "Gemini DNS", Status = "SKIP", ErrorCode = "API_OFFLINE" }], DateTime.UtcNow);
                    unsafeResult.Status = "OK";
                    if (!DiagnosticPresentation.ShareReport(null, false, false).Contains("не запускалась") ||
                        !DiagnosticPresentation.ShareReport(null, true, false).Contains("пока нет") ||
                        !DiagnosticPresentation.ShareReport(safeReport, true, false).Contains("выполняется") ||
                        !DiagnosticPresentation.ShareReport(safeReport, false, true).Contains("отменена") ||
                        !DiagnosticPresentation.ShareReport(safeReport, false, false, true).Contains("из-за ошибки") ||
                        !safeReport.Contains("ошибки 1") || !safeReport.Contains("пропуски 1") ||
                        !safeReport.Contains("зависит от API") || safeReport.Contains("secret") || safeReport.Contains("10.1.1.3"))
                        return Fail("Diagnostic report used raw or in-progress data.");
                    ShowDiagnosticProgress("Проверка", "Тестовый запуск");
                    if (_diagnosticsTabs.SelectedIndex != 0) return Fail("Diagnostic result tab was not opened");
                    ShowDiagnosticResults([
                        new DiagnosticResult { Name = "Mihomo API", Status = "FAIL", Details = "Нет ответа от локального API." },
                        new DiagnosticResult { Name = "Главная группа", Status = "FAIL", Details = "Запрос не выполнен." },
                        new DiagnosticResult { Name = "Телеметрия /traffic", Status = "SKIP", Details = "WebSocket выключен в настройках." },
                        new DiagnosticResult { Name = "SQLite-история", Status = "OK", Details = "ok" }
                    ]);
                    if (!_diagnosticsSummary.Text.Contains("Ошибок: 2", StringComparison.Ordinal) ||
                        !_diagnosticsSummary.Text.Contains("Не проверено: 1", StringComparison.Ordinal) ||
                        !Equals(_diagnostics.Rows[0].Cells[0].Value, "Ошибка") ||
                        !Equals(_diagnostics.Rows[2].Cells[0].Value, "Пропуск") ||
                        !Convert.ToString(_diagnostics.Rows[1].Cells[2].Value)!.Contains("зависит от Mihomo API", StringComparison.Ordinal) ||
                        !Convert.ToString(_diagnostics.Rows[2].Cells[2].Value)!.Contains("настройки телеметрии", StringComparison.OrdinalIgnoreCase) ||
                        Convert.ToString(_diagnostics.Rows[3].Cells[2].Value)!.Contains("Что делать", StringComparison.Ordinal) ||
                        DiagnosticPresentation.NextStep(new DiagnosticResult { Name = "Главная группа", Status = "FAIL" }, false).Contains("зависит", StringComparison.Ordinal) ||
                        !DiagnosticPresentation.NextStep(new DiagnosticResult { Name = "SQLite-история", Status = "WARN" }, false).Contains("резервную копию", StringComparison.Ordinal))
                        return Fail("Diagnostic guidance or summary is inconsistent");
                }
                Capture(page);
                if (page == "nodes")
                    foreach (var index in new[] { 2, 12 })
                    {
                        var column = _nodes.Columns[index];
                        if (column.Visible && TextRenderer.MeasureText(column.HeaderText, _nodes.ColumnHeadersDefaultCellStyle.Font ?? _nodes.Font).Width > column.Width - LogicalToDeviceUnits(6))
                            return Fail($"Proxy column caption clipped: {column.HeaderText}; width={column.Width}");
                    }
                if (page == "connections" && TextRenderer.MeasureText("350 / 5 000", _connectionsCount.Font).Width > _connectionsCount.Width)
                    return Fail("Connections count clipped");
                foreach (var card in Descendants(_pages[page]).OfType<SurfaceCardPanel>())
                    if (card.Visible && card.Parent is TableLayoutPanel container && !container.ClientRectangle.Contains(card.Bounds))
                        return Fail($"Card clipped: {page}; card={card.Bounds}; parent={container.ClientRectangle}");
                if (page == "history")
                {
                    var peerWidths = Descendants(_pages[page]).First(c => c.Name == "history-summary")
                        .Controls.Cast<Control>().Select(c => c.Width).ToArray();
                    if (peerWidths.Max() - peerWidths.Min() > 1) return Fail("History summary widths differ");
                }
                if (page == "help")
                {
                    var peers = Descendants(_pages[page]).Where(c => c.Name is "help-summary" or "help-terms").ToArray();
                    if (peers.Length != 2 || Math.Abs(peers[0].Width - peers[1].Width) > 1) return Fail("Help card widths differ");
                }
                foreach (var tab in Descendants(_pages[page]).OfType<DarkTabHost>())
                    foreach (var button in Descendants(tab).OfType<Button>().Where(b => b.Parent is FlowLayoutPanel))
                        if (TextRenderer.MeasureText(button.Text, button.Font).Width > button.Width - button.Padding.Horizontal - LogicalToDeviceUnits(10))
                            return Fail($"Tab caption clipped: {page}/{button.Text}");
                foreach (var toolbar in Descendants(_pages[page]).Where(c =>
                    c.Name is "proxy-toolbar" or "connections-toolbar" or "connections-tabs" or "diagnostics-toolbar" or "journal-toolbar" or "settings-toolbar" or "settings-actions" or "rules-toolbar" or "rules-actions"))
                {
                    toolbar.PerformLayout();
                    foreach (Control control in toolbar.Controls)
                    {
                        if (!control.Visible) continue;
                        if (!toolbar.ClientRectangle.Contains(control.Bounds))
                            return Fail($"Toolbar clipping: {toolbar.Name}/{control.Text}; bounds={control.Bounds}; parent={toolbar.ClientRectangle}");
                        if (control is Button && toolbar.ClientSize.Height - control.Bottom < LogicalToDeviceUnits(4))
                            return Fail($"Missing bottom inset: {toolbar.Name}/{control.Text}");
                    }
                    var controls = toolbar.Controls.Cast<Control>().Where(c => c.Visible).OrderBy(c => c.Left).ToArray();
                    for (var i = 1; i < controls.Length; i++)
                        if (controls[i].Top < controls[i - 1].Bottom && controls[i].Bottom > controls[i - 1].Top &&
                            controls[i].Left - controls[i - 1].Right < LogicalToDeviceUnits(6))
                            return Fail($"Insufficient toolbar gap: {toolbar.Name}/{controls[i - 1].Text}/{controls[i].Text}");
                }
            }
            if (!_connectionsSearch.NativeInsetsReady || !_logSearch.NativeInsetsReady || !_settingsSearch.NativeInsetsReady)
                return Fail("Native search text insets were not applied");
            var hintRenderingReady = InsetSearchTextBox.PlaceholderRenderingReady();
            var enteredRenderingReady = InsetSearchTextBox.PlaceholderRenderingReady(enteredText: true);
            if (!hintRenderingReady)
                return Fail("Rendered placeholder is missing or misses the left inset or vertical center");
            if (!enteredRenderingReady)
                return Fail("Native entered search text misses the left inset or vertical center");
            ShowPage("logs");
            if (!_logSearch.ExerciseOutsideClickForSelfTest(_logViewCount))
                return Fail("Clicking a non-interactive label did not release search focus");
            ShowPage("settings");
            using (var selector = new Bitmap(_settingsCategory.Width, _settingsCategory.Height))
            {
                _settingsCategory.DrawToBitmap(selector, _settingsCategory.ClientRectangle);
                var corner = (_settingsCategory.Parent?.BackColor ?? DarkUiPalette.Bg).ToArgb();
                if (selector.GetPixel(0, 0).ToArgb() != corner ||
                    selector.GetPixel(selector.Width - 1, selector.Height - 1).ToArgb() != corner)
                    return Fail("Settings selector corners are clipped or not painted");
            }
            _settingsCategory.DroppedDown = true;
            var popupOpened = _settingsCategory.DroppedDown;
            var roundedPopup = true;
            if (!SystemInformation.HighContrast)
            {
                DarkComboPopup.RoundOpenList(_settingsCategory);
                roundedPopup = UiCorners.HasClippedPopupCornersForSelfTest(DarkComboPopup.ListHandle(_settingsCategory));
            }
            _settingsCategory.DroppedDown = false;
            if (!popupOpened || !roundedPopup) return Fail("Settings selector did not open with transparent corners");
            string? copied = null;
            using (var preview = DiagnosticReport.CreatePreview("Clash Smart Watchdog\r\nПроверка системы · готово", text => copied = text))
            {
                preview.Size = preview.MinimumSize;
                preview.Show(this);
                preview.PerformLayout();
                var report = Descendants(preview).OfType<TextBox>().Single();
                var buttons = Descendants(preview).OfType<Button>().ToArray();
                if (!report.ReadOnly || report.Parent is not SurfaceCardPanel ||
                    buttons.Length != 2 || buttons.Any(button => !button.Parent!.ClientRectangle.Contains(button.Bounds)) ||
                    preview.CancelButton is not Button { Text: "Закрыть" })
                    return Fail("Diagnostic report preview cannot be used at its minimum size");
                Capture("diagnostic-report", preview.Controls[0]);
                buttons.Single(button => button.Text == "Копировать отчёт").PerformClick();
                if (copied != report.Text || !Descendants(preview).OfType<Label>().Any(label => label.Text == "Отчёт скопирован."))
                    return Fail("Diagnostic report copy did not confirm the full report");
            }
            ApplyUiMode(UiMode.Compact, resizeWindow: true);
            foreach (var logicalSize in new[] { new Size(700, 370), new Size(560, 360) })
            {
                Size = new Size(LogicalToDeviceUnits(logicalSize.Width), LogicalToDeviceUnits(logicalSize.Height));
                PerformLayout();
                foreach (var button in Descendants(_compactView).OfType<Button>())
                {
                    var bounds = button.RectangleToScreen(button.ClientRectangle);
                    for (Control? ancestor = button.Parent; ancestor is not null && ancestor != this; ancestor = ancestor.Parent)
                        if (!ancestor.RectangleToScreen(ancestor.ClientRectangle).Contains(bounds)) return Fail($"Compact action clipped: {logicalSize}/{button.Text}");
                    int available = button.ClientSize.Width - button.Padding.Horizontal - 10;
                    if (TextRenderer.MeasureText(button.Text, button.Font).Width > available ||
                        (button.Text == "Обновить подписку" && TextRenderer.MeasureText(ProfileUpdateSuccess, button.Font).Width > available))
                        return Fail($"Compact action caption clipped: {logicalSize}/{button.Text}; available={available}");
                }
                Capture("compact-" + logicalSize.Width);
            }
            ApplyUiMode(UiMode.Advanced, resizeWindow: true);

            ShowPage("settings");
            _settingsTabs.SelectTab(1);
            _settingsSearch.Clear();
            _settingsCategory.SelectedIndex = 0;
            RefreshSettingsEditors();
            DataGridViewRow? Row(string key) => _settingsAll.Rows.Cast<DataGridViewRow>()
                .FirstOrDefault(row => string.Equals(row.Tag as string, key, StringComparison.Ordinal));
            var preset = Row("Preset");
            var speed = Row("SpeedTestEnabled");
            if (preset?.Cells[2] is not DataGridViewComboBoxCell || speed?.Cells[2] is not DataGridViewComboBoxCell)
                return Fail("All Settings choice cells are not native dropdowns");
            BeginInlineSettingEdit(_settingsAll, preset.Index, 2);
            if (!_settingsAll.IsCurrentCellInEditMode || _settingsAll.EditingControl is not ComboBox presetDropdown)
                return Fail("All Settings preset did not edit inline");
            var longestChoice = presetDropdown.Items.Cast<object>().Select(item =>
                TextRenderer.MeasureText(presetDropdown.GetItemText(item), presetDropdown.Font).Width).DefaultIfEmpty(0).Max();
            if (presetDropdown.DropDownWidth < Math.Min(480, longestChoice + 24))
                return Fail("All Settings dropdown clips choice labels");
            _settingsAll.CancelEdit();
            if (_engine.Config.Preset != originalPreset || _settingsDirty != originalDirty)
                return Fail("Cancelling preset changed configuration");
            BeginInlineSettingEdit(_settingsAll, speed.Index, 2);
            if (!_settingsAll.IsCurrentCellInEditMode || _settingsAll.EditingControl is not ComboBox)
                return Fail("All Settings boolean did not edit inline");
            _settingsAll.CancelEdit();
            speed.Cells[2].Value = originalSpeed ? "Выключено" : "Включено";
            CommitInlineSettingEdit(_settingsAll, speed.Index, 2);
            if (_engine.Config.SpeedTestEnabled != originalSpeed || !_settingsDirty ||
                _settingsDraft.Preview(_engine.Config).SpeedTestEnabled == originalSpeed)
                return Fail("An unsaved choice leaked into the active config or failed to reach the draft");
            speed.Cells[2].Value = originalSpeed ? "Включено" : "Выключено";
            CommitInlineSettingEdit(_settingsAll, speed.Index, 2);
            if (_engine.Config.SpeedTestEnabled != originalSpeed || _settingsDirty != originalDirty) return Fail("Restoring test choice failed");
            var secret = Row("Secret");
            if (secret is not null && !secret.Cells[2].ReadOnly) return Fail("Secret became editable");
            _log.Info("UI-POLISH-SELFTEST", "PASS: full summary, navigation/toolbar edges, native text insets, All Settings dropdown/cancel/apply and protected secret");
            return true;
        }
        catch (Exception ex) { return Fail(ex.ToString()); }
        finally
        {
            _settingsAll.CancelEdit();
            if (!originalDirty) _settingsDraft.Clear();
            _settingsSearch.Text = originalQuery;
            _settingsCategory.SelectedIndex = Math.Max(0, originalCategory);
            RefreshSettingsEditors();
            _settingsTabs.SelectTab(originalTab);
            ApplyUiMode(originalMode, resizeWindow: true);
            ShowPage(originalPage);
        }
    }

    internal int ConstructionPageCount => _pages.Count;
    internal int ConstructionSimpleSettingsRows => _settingsSummary.Rows.Count;
    internal int ConstructionAllSettingsRows => _settingsAll.Rows.Count;
    // Single source of truth for the staged WinForms construction gate.
    // Quick Settings are intentionally editable in 14.8.3; All Settings
    // remain read-only and use the advanced modal editor.
    internal Dictionary<string, bool> ConstructionChecks => new(StringComparer.Ordinal)
    {
        ["trayConfigured"] = TrayReady,
        ["pagesCreated"] = _pages.Count >= 8,
        ["quickSettingsGridPresent"] = _settingsSummary.Columns.Count >= 3 && _settingsSummary.Rows.Count > 0,
        ["allSettingsGridPresent"] = _settingsAll.Columns.Count >= 4 && _settingsAll.Rows.Count > 0,
        ["quickSettingsEditable"] = !_settingsSummary.ReadOnly,
        ["allSettingsSelectiveEditing"] = !_settingsAll.ReadOnly && _settingsAll.Rows.Cast<DataGridViewRow>().All(row =>
            row.Cells[2].ReadOnly || row.Cells[2] is DataGridViewComboBoxCell),
        ["nodesGridPresent"] = _nodes.Columns.Count == 13 && _manualNodeStatus.Parent is not null,
        ["sidebarStructure"] = _fullView.ColumnCount == 2 && _fullView.GetRowSpan(_sidebar) == 2,
        ["modeCards"] = _autoModeCard is not null && _manualModeCard is not null,
        ["dashboardPresent"] = _dashboardRoot.RowCount == 4 && _dashboardPresetCombo.Parent is not null &&
            _dashboardNodeCombo.Parent is not null && _dashboardTrafficCombo.Parent is not null
    };
    internal bool ConstructionReady => ConstructionChecks.Values.All(passed => passed);

    private void BuildUi()
    {
        SuspendLayout();

        BuildHeader();
        BuildBody();
        BuildCompactView();

        // Do not rely on WinForms Dock z-order for the main shell.
        // A dedicated table guarantees that the header can never overlap page content.
        _fullView.Dock = DockStyle.Fill;
        // Keep the navigation visible from top to bottom, as in the approved design.
        // The sidebar owns the entire height; only the workspace has a header.
        _fullView.ColumnCount = 2;
        _fullView.RowCount = 2;
        _fullView.Margin = new Padding(0);
        _fullView.Padding = new Padding(0);
        _fullView.BackColor = Bg;
        _fullView.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 196));
        _fullView.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _fullView.RowStyles.Add(new RowStyle(SizeType.Absolute, 214));
        _fullView.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _fullView.Controls.Add(_sidebar, 0, 0);
        _fullView.SetRowSpan(_sidebar, 2);
        _fullView.Controls.Add(_header, 1, 0);
        _fullView.Controls.Add(_body, 1, 1);

        Controls.Add(_compactView);
        Controls.Add(_fullView);

        BuildDashboard();
        BuildNodes();
        BuildConnections();
        BuildHistory();
        BuildDiagnostics();
        BuildSettings();
        BuildLogs();
        BuildHelp();
        BuildRules();

        ConstrainImplicitTableLayouts(this);
        EnsureInteractiveTooltips(this);
        UiHelp.BindDisabledButtons(this, _tips);
        ResumeLayout(true);
    }

    // Implicit AutoSize columns can exceed the table's client width by a
    // child's preferred width/margins, clipping the right-hand border.
    private static void ConstrainImplicitTableLayouts(Control root)
    {
        if (root is TableLayoutPanel { ColumnCount: 1 } table && table.ColumnStyles.Count == 0)
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        if (root is TableLayoutPanel { RowCount: 1 } row && row.RowStyles.Count == 0)
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        foreach (Control child in root.Controls) ConstrainImplicitTableLayouts(child);
    }

    private static void ConfigureEqualCardColumns(TableLayoutPanel table, int count, int logicalGap)
    {
        table.ColumnCount = count * 2 - 1;
        table.ColumnStyles.Clear();
        for (var column = 0; column < table.ColumnCount; column++)
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 1));
        void Fit()
        {
            var gap = table.LogicalToDeviceUnits(logicalGap);
            var available = Math.Max(count, table.ClientSize.Width - table.Padding.Horizontal - gap * (count - 1));
            // Distribute remainder pixels instead of letting WinForms put all
            // rounding residue into the last Percent column.
            for (var card = 0; card < count; card++)
            {
                var width = available / count + (card < available % count ? 1 : 0);
                if (table.ColumnStyles[card * 2].Width != width) table.ColumnStyles[card * 2].Width = width;
                if (card < count - 1 && table.ColumnStyles[card * 2 + 1].Width != gap)
                    table.ColumnStyles[card * 2 + 1].Width = gap;
            }
        }
        table.ClientSizeChanged += (_, _) => Fit();
        Fit();
    }

    // A tray command may fail after the popup is dismissed, while the user
    // has already switched to a full-screen game. Never show a new modal
    // dialog unless Watchdog still owns keyboard focus. The original error
    // always reaches the technical journal for inspection after reopening.
    private bool CanShowPassiveDialog() =>
        !IsDisposed && !Disposing && Visible && !_hidingToTray &&
        WindowState != FormWindowState.Minimized && ContainsFocus &&
        User32Api.IsCurrentProcessForeground();

    // Regression guard for the real tray-hide path. Evaluated only in the
    // isolated STA test while the window is hidden; never opens a modal dialog.
    internal bool ExerciseHiddenDialogSafetyForSelfTest() =>
        !Visible && !_hidingToTray && !CanShowPassiveDialog() && !_tips.Active;

    // A real tray-hide must stop chart work and never restart it behind a game.
    // The isolated Windows STA test checks this after the production hide path.
    internal bool ExerciseHiddenChartSafetyForSelfTest()
    {
        if (Visible || _hidingToTray) return false;
        // Invoke the PRODUCTION chart refresh while the actual form is
        // hidden; it must not schedule a fresh SQLite query.
        RefreshCharts();
        return _chartQueryCancellation is null ||
            _chartQueryCancellation.IsCancellationRequested;
    }

    private async Task RunUiActionSafelyAsync(string operation, Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex)
        {
            _log.Error("UI-ACTION", operation + ": " + ex);
            if (CanShowPassiveDialog())
                WatchdogDialog.Show(this, "Не удалось выполнить действие: " + ex.Message,
                    "Clash Smart Watchdog", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void BuildHeader()
    {
        _header.Dock = DockStyle.Fill;
        _header.BackColor = Surface;
        _header.Padding = new Padding(18, 14, 18, 10);

        _headerLayout.Dock = DockStyle.Fill;
        _headerLayout.ColumnCount = 2;
        _headerLayout.RowCount = 2;
        _headerLayout.BackColor = Surface;
        _headerLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
        _headerLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
        _headerLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 108));
        _headerLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _header.Controls.Add(_headerLayout);

        var left = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Surface,
            Margin = new Padding(0, 0, 10, 0)
        };
        left.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        left.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _headerLayout.Controls.Add(left, 0, 0);

        _status.Dock = DockStyle.Fill;
        _status.AutoSize = false;
        _status.Font = new Font("Segoe UI", 20f, FontStyle.Bold);
        _status.TextAlign = ContentAlignment.MiddleLeft;
        left.Controls.Add(_status, 0, 0);
        Tip(_status, "Главное состояние Watchdog. Оно описывает текущий этап автоматики, а не только доступность интернета.");

        _route.Dock = DockStyle.Fill;
        _route.AutoSize = false;
        _route.Font = new Font("Segoe UI", 10.2f, FontStyle.Bold);
        _route.ForeColor = Color.FromArgb(218, 223, 232);
        _route.TextAlign = ContentAlignment.MiddleLeft;
        left.Controls.Add(_route, 0, 1);
        Tip(_route, "Текущая Smart-группа и физическая нода, которую Watchdog реально использует сейчас.");

        _headerSummary.Dock = DockStyle.Fill;
        _headerSummary.AutoSize = false;
        _headerSummary.AutoEllipsis = false;
        _headerSummary.ForeColor = Muted;
        _headerSummary.TextAlign = ContentAlignment.TopLeft;
        left.Controls.Add(_headerSummary, 0, 2);
        Tip(_headerSummary, "Короткое человеческое объяснение того, что Watchdog делает прямо сейчас.");

        var badges = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 3,
            BackColor = Surface,
            Margin = new Padding(8, 0, 0, 0)
        };
        badges.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52));
        badges.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48));
        badges.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));
        badges.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));
        badges.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _headerLayout.Controls.Add(badges, 1, 0);

        StyleBadge(_programBadge);
        _programBadge.Dock = DockStyle.Fill;
        _programBadge.Margin = new Padding(0, 0, 5, 4);
        badges.Controls.Add(_programBadge, 0, 0);

        StyleBadge(_networkBadge);
        _networkBadge.Dock = DockStyle.Fill;
        _networkBadge.Margin = new Padding(5, 0, 0, 4);
        badges.Controls.Add(_networkBadge, 1, 0);

        StyleBadge(_confidenceBadge);
        _confidenceBadge.Dock = DockStyle.Fill;
        _confidenceBadge.Margin = new Padding(0, 1, 0, 4);
        badges.Controls.Add(_confidenceBadge, 0, 1);
        badges.SetColumnSpan(_confidenceBadge, 2);

        var progressHost = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 2, 0, 0)
        };
        progressHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        progressHost.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70));
        badges.Controls.Add(progressHost, 0, 2);
        badges.SetColumnSpan(progressHost, 2);

        _progress.Dock = DockStyle.Fill;
        _progress.Margin = new Padding(0, 7, 6, 7);
        _progress.Style = ProgressBarStyle.Continuous;
        _progress.Visible = false;
        progressHost.Controls.Add(_progress, 0, 0);

        _operationProgress.Dock = DockStyle.Fill;
        _operationProgress.AutoSize = false;
        _operationProgress.TextAlign = ContentAlignment.MiddleRight;
        _operationProgress.ForeColor = Color.FromArgb(182, 202, 240);
        progressHost.Controls.Add(_operationProgress, 1, 0);

        // One rigid, two-row command surface: selectors never share a flow row with
        // action buttons, so changing window width cannot scramble their alignment.
        _headerQuick.Dock = DockStyle.Fill;
        _headerQuick.BackColor = Color.FromArgb(11, 23, 39);
        _headerQuick.Padding = new Padding(10, 8, 10, 8);
        _headerQuick.Margin = new Padding(0);
        _headerQuick.ColumnCount = 3;
        _headerQuick.RowCount = 2;
        _headerQuick.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        _headerQuick.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.34f));
        _headerQuick.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        _headerQuick.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        _headerQuick.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _headerLayout.Controls.Add(_headerQuick, 0, 1);
        _headerLayout.SetColumnSpan(_headerQuick, 2);

        ConfigureOptionCombo(_routeCombo, 180);
        _routeCombo.Items.AddRange(UiText.RouteOptions.Cast<object>().ToArray());
        _routeCombo.SelectionChangeCommitted += async (_, _) =>
        {
            if (_syncingControls || _routeCombo.SelectedItem is not UiOption option) return;
            await RunUiActionSafelyAsync("Smart route", () =>
                SetSmartGroupFromUiAsync(option.Key));
        };
        _headerQuick.Controls.Add(HeaderField("SMART-МАРШРУТ", _routeCombo), 0, 0);
        Tip(_routeCombo, "Выбирает семейство прокси. Конкретную ноду внутри Smart-группы Watchdog подбирает сам.");

        ConfigureOptionCombo(_preset, 190);
        _preset.Items.AddRange(UiText.PresetOptions(_engine.Config.Presets.Keys.OrderBy(x => x)).Cast<object>().ToArray());
        _preset.SelectionChangeCommitted += (_, _) =>
        {
            if (_syncingControls || _preset.SelectedItem is not UiOption option) return;
            try
            {
                ApplyBehaviorPresetFromUi(option.Key);
            }
            catch (Exception ex)
            {
                _log.Error("PRESET-UI", ex.ToString());
                _syncingControls = true;
                try { SelectOption(_preset, _engine.Config.Preset); }
                finally { _syncingControls = false; }
                if (CanShowPassiveDialog()) WatchdogDialog.Show(this, "Не удалось сохранить профиль поведения: " + ex.Message,
                    "Настройки", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        _headerQuick.Controls.Add(HeaderField("ПРОФИЛЬ ПОВЕДЕНИЯ", _preset), 1, 0);
        Tip(_preset, "Меняет приоритеты алгоритма: стабильность, задержка, скорость или игровые требования.");

        ConfigureTrafficCombo(_unmatchedCombo, 185);
        // In the narrow header, show a short route label instead of clipping
        // "Напрямую (DIRECT)" under the applied-state indicator. The meaning
        // and underlying selection indices are unchanged in all three modes.
        _unmatchedCombo.Items.Clear();
        _unmatchedCombo.Items.AddRange(new object[] { "Напрямую", "Через VPN" });
        Tip(_unmatchedCombo, "Основной трафик: DIRECT — напрямую; через VPN — через Relay-сервера. Отдельные правила Clash имеют приоритет.");
        _unmatchedCombo.SelectionChangeCommitted += async (_, _) =>
        {
            if (_syncingControls || _unmatchedCombo.SelectedIndex < 0) return;
            await RunUiActionSafelyAsync("Main traffic", () =>
                ApplyUnmatchedSelectionAsync(_unmatchedCombo.SelectedIndex == 1));
        };
        _unmatchedStateDot.Text = "●";
        _unmatchedStateDot.AutoSize = false;
        _unmatchedStateDot.Dock = DockStyle.Right;
        _unmatchedStateDot.Width = 17;
        _unmatchedStateDot.TextAlign = ContentAlignment.MiddleCenter;
        _unmatchedStateDot.Font = new Font("Segoe UI Symbol", 10f, FontStyle.Bold);
        _unmatchedStateText.AutoSize = false;
        _unmatchedStateText.Dock = DockStyle.Right;
        _unmatchedStateText.Width = 79;
        _unmatchedStateText.AutoEllipsis = true;
        _unmatchedStateText.TextAlign = ContentAlignment.MiddleLeft;
        _unmatchedStateText.ForeColor = Muted;
        var trafficState = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = _headerQuick.BackColor };
        trafficState.Controls.Add(_unmatchedStateText);
        trafficState.Controls.Add(_unmatchedStateDot);
        var trafficField = HeaderField("ОСНОВНОЙ ТРАФИК", _unmatchedCombo, trafficState);
        _headerQuick.Controls.Add(trafficField, 2, 0);
        Tip(trafficField,
            "Основной трафик — это финальный MATCH «Все остальное». " +
            "Явные правила YouTube, Discord, Gemini и другие правила выше MATCH сохраняют приоритет.");

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = _headerQuick.BackColor,
            AutoScroll = false,
            WrapContents = false,
            Margin = new Padding(4, 0, 4, 0),
            Padding = new Padding(0, 4, 0, 4),
            FlowDirection = FlowDirection.LeftToRight
        };
        _headerQuick.Controls.Add(actions, 0, 1);
        _headerQuick.SetColumnSpan(actions, 3);

        _diagnosticsQuick = Btn("Проверить всё");
        ConfigureToolbarButton(_diagnosticsQuick);
        _diagnosticsQuick.Click += async (_, _) => { ShowPage("diag"); await RunDiagnostics(); };
        actions.Controls.Add(_diagnosticsQuick);
        Tip(_diagnosticsQuick, "Проверяет API, Smart-группы, историю и автозапуск.");

        _openClashButton = Btn("Открыть Clash Verge");
        ConfigureToolbarButton(_openClashButton);
        _openClashButton.Click += (_, _) => OpenClashVerge();
        actions.Controls.Add(_openClashButton);
        actions.Controls.Add(ProfileUpdateButton());
        Tip(_openClashButton, "Выводит запущенное окно Clash Verge на передний план.");
    }

    private Control HeaderField(string caption, ComboBox input, Control? trailing = null)
    {
        var card = new BufferedUiTableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            // One visible border belongs to the native control; labels sit
            // above it without a second decorative frame.
            Margin = new Padding(4, 0, 4, 4),
            Padding = Padding.Empty,
            BackColor = _headerQuick.BackColor,
            Tag = null
        };
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var label = new Label
        {
            Text = caption, Dock = DockStyle.Fill, AutoSize = false,
            ForeColor = Color.FromArgb(166, 191, 223), Font = new Font("Segoe UI", 8.2f, FontStyle.Regular),
            TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0)
        };
        var content = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0), BackColor = card.BackColor };
        input.Dock = DockStyle.Fill;
        input.Margin = new Padding(0);
        content.Controls.Add(input);
        if (trailing is null) card.Controls.Add(label, 0, 0);
        else
        {
            var heading = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 2, RowCount = 1 };
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));
            heading.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            heading.Controls.Add(label, 0, 0);
            heading.Controls.Add(trailing, 1, 0);
            card.Controls.Add(heading, 0, 0);
        }
        card.Controls.Add(content, 0, 1);
        card.Tag = content;
        return card;
    }

    private void BuildBody()
    {
        _body.Dock = DockStyle.Fill;
        _body.ColumnCount = 1;
        _body.RowCount = 1;
        _body.BackColor = Bg;
        _body.ColumnStyles.Clear();
        _body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        _sidebar.Dock = DockStyle.Fill;
        _sidebar.BackColor = Color.FromArgb(12, 20, 33);
        _sidebar.Padding = new Padding(6, 12, 6, 12);
        _sidebar.Margin = new Padding(0);
        // _sidebar is hosted by _fullView, not by _body.

        var sideLayout = _sideLayout;
        sideLayout.Dock = DockStyle.Fill;
        sideLayout.Margin = new Padding(0);
        sideLayout.ColumnCount = 1;
        sideLayout.RowCount = 4;
        sideLayout.BackColor = _sidebar.BackColor;
        sideLayout.ColumnStyles.Clear();
        sideLayout.RowStyles.Clear();
        sideLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 80));
        sideLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        sideLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 238));
        sideLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 110));
        _sidebar.Controls.Add(sideLayout);

        var brandBlock = _brandBlock;
        brandBlock.SuspendLayout();
        brandBlock.Dock = DockStyle.Fill;
        brandBlock.Margin = new Padding(0);
        brandBlock.Padding = new Padding(3, 4, 3, 10);
        sideLayout.Controls.Add(brandBlock, 0, 0);

        var mark = new WatchdogBrandMark { Dock = DockStyle.Fill, Margin = Padding.Empty };
        mark.Click += (_, _) => ShowPage("dash");
        Tip(mark, "Открывает «Обзор» с состоянием подключения и текущей нодой.");
        brandBlock.Controls.Add(mark);

        _nav.Dock = DockStyle.Fill;
        _nav.Margin = new Padding(0);
        _nav.SizeChanged += (_, _) => FitNavigationButtons();
        _nav.FlowDirection = FlowDirection.TopDown;
        _nav.WrapContents = false;
        _nav.Padding = new Padding(0, 2, 0, 2);
        _nav.AutoScroll = true;
        DarkNativeTheme.Apply(_nav);
        sideLayout.Controls.Add(_nav, 0, 1);

        AddNav("dash", "Обзор", "Главный экран: состояние, текущая нода, качество сети и подсказка, нужно ли что-то делать.");
        AddNav("nodes", "Прокси", "Нода = отдельный прокси/сервер. Здесь сравниваются все ноды выбранной Smart-группы: ping, скорость, стабильность, оценка и карантин.");
        AddNav("history", "История", "Показывает, как менялись задержка, скорость и оценка выбранной ноды во времени.");
        AddNav("connections", "Соединения", "Активные соединения, процесс, правило Clash и фактическая цепочка прокси.");
        AddNav("diag", "Диагностика", "Проверка компонентов Watchdog/Mihomo и отдельная таблица всех прокси выбранной Smart-группы.");
        AddNav("logs", "Журнал", "Сырые технические события. Нужны в основном для разбора проблем.");
        AddNav("settings", "Настройки", "Понятная сводка основных параметров и отдельная вкладка всех технических настроек.");
        AddNav("rules", "Правила", "Правила активной подписки: порядок, процессы, домены и маршруты, проверка и применение без перезапуска Clash Verge.");
        AddNav("help", "Помощь", "Короткая памятка, объяснение терминов и повторный запуск обучения.");

        // Always available, independent of the scrolling navigation list.
        BuildSidebarQuickTiles();
        sideLayout.Controls.Add(_sidebarQuickHost, 0, 2);

        var modePanel = _modePanel;
        modePanel.Controls.Clear();
        modePanel.ColumnStyles.Clear();
        modePanel.RowStyles.Clear();
        modePanel.SuspendLayout();
        modePanel.Dock = DockStyle.Fill;
        modePanel.ColumnCount = 1;
        modePanel.RowCount = 4;
        modePanel.BackColor = _sidebar.BackColor;
        modePanel.Padding = new Padding(0, 1, 0, 0);
        modePanel.Margin = new Padding(0);
        modePanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 19));
        modePanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 29));
        modePanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 29));
        modePanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 29));
        sideLayout.Controls.Add(modePanel, 0, 3);

        var modeTitle = new Label
        {
            Text = "Интерфейс",
            Dock = DockStyle.Fill,
            ForeColor = Muted,
            TextAlign = ContentAlignment.MiddleLeft
        };
        modePanel.Controls.Add(modeTitle, 0, 0);

        var basic = ModeBtn("Простой", UiMode.Basic, 0);
        var advanced = ModeBtn("Расширенный", UiMode.Advanced, 0);
        var compact = ModeBtn("Компактный", UiMode.Compact, 0);
        basic.Dock = DockStyle.Fill;
        advanced.Dock = DockStyle.Fill;
        compact.Dock = DockStyle.Fill;
        basic.Margin = advanced.Margin = compact.Margin = new Padding(0, 2, 0, 2);
        modePanel.Controls.Add(basic, 0, 1);
        modePanel.Controls.Add(advanced, 0, 2);
        modePanel.Controls.Add(compact, 0, 3);

        brandBlock.ResumeLayout(false);
        modePanel.ResumeLayout(false);

        _pageHost.Dock = DockStyle.Fill;
        _pageHost.BackColor = Bg;
        _pageHost.Padding = new Padding(12, 12, 14, 14);
        _body.Controls.Add(_pageHost, 0, 0);
    }

    private void BuildCompactView()
    {
        _compactView.Dock = DockStyle.Fill;
        _compactView.BackColor = Bg;
        _compactView.Padding = new Padding(12);
        _compactView.Visible = false;

        var card = new SurfaceCardPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Surface,
            Padding = new Padding(16)
        };
        _compactView.Controls.Add(card);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 6,
            BackColor = Surface
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 4));
        // Reserve the same compact action area at any window height.
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 108));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        card.Controls.Add(root);

        var top = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 68));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32));
        root.Controls.Add(top, 0, 0);

        _compactStatus.Dock = DockStyle.Fill;
        _compactStatus.AutoSize = false;
        _compactStatus.Font = new Font("Segoe UI", 16f, FontStyle.Bold);
        _compactStatus.TextAlign = ContentAlignment.MiddleLeft;
        top.Controls.Add(_compactStatus, 0, 0);

        _compactNetwork.Dock = DockStyle.Fill;
        _compactNetwork.AutoSize = false;
        _compactNetwork.TextAlign = ContentAlignment.MiddleRight;
        _compactNetwork.ForeColor = Muted;
        top.Controls.Add(_compactNetwork, 1, 0);

        // V14.2.1 allocated 46 px for child rows totaling 51 px.
        // This corrected block cannot vertically clip the current-node text.
        var routeBlock = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
        routeBlock.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        routeBlock.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        root.Controls.Add(routeBlock, 0, 1);

        _compactRoute.Dock = DockStyle.Fill;
        _compactRoute.Margin = Padding.Empty;
        _compactRoute.AutoSize = false;
        _compactRoute.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
        _compactRoute.TextAlign = ContentAlignment.MiddleLeft;
        routeBlock.Controls.Add(_compactRoute, 0, 0);

        _compactNode.Dock = DockStyle.Fill;
        _compactNode.Margin = Padding.Empty;
        _compactNode.AutoSize = false;
        _compactNode.AutoEllipsis = true;
        _compactNode.ForeColor = Muted;
        _compactNode.TextAlign = ContentAlignment.MiddleLeft;
        routeBlock.Controls.Add(_compactNode, 0, 1);

        var metric = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            Margin = new Padding(0, 4, 0, 4)
        };
        metric.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        metric.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        metric.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.34f));
        root.Controls.Add(metric, 0, 2);

        foreach (var label in new[] { _compactLatency, _compactSpeed, _compactReliability })
        {
            label.Dock = DockStyle.Fill;
            label.AutoSize = false;
            label.TextAlign = ContentAlignment.MiddleLeft;
            label.Font = new Font("Segoe UI", 9.7f, FontStyle.Bold);
            label.ForeColor = TextColor;
            label.Padding = new Padding(5, 3, 5, 3);
        }
        metric.Controls.Add(_compactLatency, 0, 0);
        metric.Controls.Add(_compactSpeed, 1, 0);
        metric.Controls.Add(_compactReliability, 2, 0);

        _compactProgress.Dock = DockStyle.Fill;
        _compactProgress.Margin = new Padding(0, 2, 0, 2);
        _compactProgress.Visible = false;
        root.Controls.Add(_compactProgress, 0, 3);

        // Explicit captions make the selectors understandable without requiring a tooltip.
        var controls = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 3,
            Padding = new Padding(0, 4, 0, 0),
            Margin = new Padding(0),
            MaximumSize = new Size(800, 114)
        };
        controls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        controls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        controls.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        controls.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        controls.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        root.Controls.Add(controls, 0, 4);

        var routeCaption = new Label
        {
            Text = "Smart-маршрут",
            Dock = DockStyle.Fill,
            ForeColor = Muted,
            TextAlign = ContentAlignment.BottomLeft,
            Padding = new Padding(3, 0, 0, 1)
        };
        controls.Controls.Add(routeCaption, 0, 0);

        var trafficCaption = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        _compactUnmatchedStateDot.Text = "●";
        _compactUnmatchedStateDot.AutoSize = true;
        _compactUnmatchedStateDot.Font = new Font("Segoe UI Symbol", 10f, FontStyle.Bold);
        _compactUnmatchedStateDot.Margin = new Padding(2, 2, 3, 0);
        trafficCaption.Controls.Add(_compactUnmatchedStateDot);
        trafficCaption.Controls.Add(new Label
        {
            Text = "Основной трафик",
            AutoSize = true,
            ForeColor = Muted,
            Margin = new Padding(0, 3, 0, 0)
        });
        controls.Controls.Add(trafficCaption, 1, 0);

        ConfigureOptionCombo(_compactRouteCombo, 150);
        _compactRouteCombo.Dock = DockStyle.Fill;
        _compactRouteCombo.Margin = new Padding(3, 1, 5, 1);
        _compactRouteCombo.Items.AddRange(UiText.RouteOptions.Cast<object>().ToArray());
        _compactRouteCombo.SelectionChangeCommitted += async (_, _) =>
        {
            if (_syncingControls || _compactRouteCombo.SelectedItem is not UiOption option) return;
            await RunUiActionSafelyAsync("Compact smart route", () =>
                SetSmartGroupFromUiAsync(option.Key));
        };
        controls.Controls.Add(_compactRouteCombo, 0, 1);

        ConfigureTrafficCombo(_compactUnmatchedCombo, 155);
        _compactUnmatchedCombo.Dock = DockStyle.Fill;
        _compactUnmatchedCombo.Margin = new Padding(5, 1, 3, 1);
        _compactUnmatchedCombo.SelectionChangeCommitted += async (_, _) =>
        {
            if (_syncingControls || _compactUnmatchedCombo.SelectedIndex < 0) return;
            await RunUiActionSafelyAsync("Compact main traffic", () =>
                ApplyUnmatchedSelectionAsync(_compactUnmatchedCombo.SelectedIndex == 1));
        };
        controls.Controls.Add(_compactUnmatchedCombo, 1, 1);

        var diagnostics = Btn("Диагностика");
        ConfigureToolbarButton(diagnostics);
        diagnostics.Dock = DockStyle.Fill;
        diagnostics.Margin = new Padding(3, 5, 5, 5);
        diagnostics.Click += async (_, _) =>
        {
            SetUiMode(_uiPrefs.FullMode);
            ShowPage("diag");
            await RunDiagnostics();
        };
        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
        controls.Controls.Add(footer, 0, 2);
        controls.SetColumnSpan(footer, 2);
        var updateProfile = ProfileUpdateButton("Обновить подписку");
        updateProfile.Dock = DockStyle.Fill;
        updateProfile.Margin = new Padding(3, 5, 3, 5);
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, updateProfile.Width + updateProfile.Margin.Horizontal));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        footer.Controls.Add(diagnostics, 0, 0);
        footer.Controls.Add(updateProfile, 1, 0);

        var expand = Btn("Развернуть");
        ConfigureToolbarButton(expand);
        expand.Dock = DockStyle.Fill;
        expand.Margin = new Padding(5, 5, 3, 5);
        expand.BackColor = Accent;
        expand.Click += (_, _) => SetUiMode(_uiPrefs.FullMode);
        footer.Controls.Add(expand, 2, 0);

        Tip(routeCaption, "Smart-маршрут — семейство прокси, например VLESS/Xray или AWG3. Конкретный сервер внутри семейства Watchdog выберет сам.");
        Tip(trafficCaption, "Основной трафик — финальный MATCH «Все остальное»: можно отправить напрямую или через Relay-сервера.");
        Tip(_compactRouteCombo, "Выбери Smart-семейство. Конкретную ноду (отдельный прокси/сервер) Watchdog подберёт автоматически.");
        Tip(_compactUnmatchedCombo, "Выбери, куда отправлять основной unmatched-трафик: напрямую или через Relay-сервера.");
        Tip(_compactUnmatchedStateDot, "Зелёная точка — выбор применён. Мигающая жёлтая — Mihomo ещё применяет изменение.");
        Tip(diagnostics, "Открывает полный интерфейс на странице диагностики и запускает безопасную проверку компонентов Watchdog/Mihomo.");
        Tip(expand, "Вернуться к полному интерфейсу, сохранив текущий Smart-маршрут и настройки.");
    }

    private System.Windows.Forms.Timer CaptionReset(Button button, string caption, string help)
    {
        var timer = new System.Windows.Forms.Timer { Interval = 3000 };
        Tip(button, help);
        timer.Tick += (_, _) => { timer.Stop(); button.Text = caption; Tip(button, help); };
        button.Disposed += (_, _) => timer.Dispose();
        return timer;
    }

    private void BuildDashboard()
    {
        var p = Page("dash");

        // Scroll only this workspace: navigation and status remain visible.
        // Ask Windows to theme the native scroll rail dark too.
        p.AutoScroll = true;
        DarkNativeTheme.Apply(p);
        _dashboardRoot.Dock = DockStyle.Top;
        _dashboardRoot.Height = 734;
        _dashboardRoot.ColumnCount = 1;
        _dashboardRoot.RowCount = 4;
        _dashboardRoot.Padding = new Padding(10);
        _dashboardRoot.BackColor = Bg;
        _dashboardRoot.RowStyles.Add(new RowStyle(SizeType.Absolute, 156));
        _dashboardRoot.RowStyles.Add(new RowStyle(SizeType.Absolute, 112));
        _dashboardRoot.RowStyles.Add(new RowStyle(SizeType.Absolute, 224));
        _dashboardRoot.RowStyles.Add(new RowStyle(SizeType.Absolute, 222));
        p.Controls.Add(_dashboardRoot);

        var summary = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, 8)
        };
        summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _dashboardSummary = summary;
        _dashboardRoot.Controls.Add(summary, 0, 0);

        var statusCard = CardPanel();
        statusCard.Margin = new Padding(0, 0, 5, 0);
        statusCard.Padding = new Padding(15);
        summary.Controls.Add(statusCard, 0, 0);
        var statusLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        statusLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        statusLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));
        statusLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        statusCard.Controls.Add(statusLayout);

        _dashHeadline.Dock = DockStyle.Fill;
        _dashHeadline.AutoSize = false;
        _dashHeadline.Font = new Font("Segoe UI", 17f, FontStyle.Bold);
        _dashHeadline.TextAlign = ContentAlignment.MiddleLeft;
        statusLayout.Controls.Add(_dashHeadline, 0, 0);

        _dashRoute.Dock = DockStyle.Fill;
        _dashRoute.AutoSize = false;
        _dashRoute.Font = new Font("Segoe UI", 10.2f, FontStyle.Bold);
        _dashRoute.ForeColor = Color.FromArgb(215, 220, 230);
        _dashRoute.TextAlign = ContentAlignment.MiddleLeft;
        statusLayout.Controls.Add(_dashRoute, 0, 1);

        _dashLastSwitch.Dock = DockStyle.Fill;
        _dashLastSwitch.AutoSize = false;
        _dashLastSwitch.AutoEllipsis = false;
        _dashLastSwitch.ForeColor = Muted;
        _dashLastSwitch.TextAlign = ContentAlignment.TopLeft;
        statusLayout.Controls.Add(_dashLastSwitch, 0, 2);
        Tip(_dashLastSwitch, "Показывает последнюю автоматическую смену физической ноды и объясняет причину человеческим языком.");

        var guidanceCard = CardPanel();
        guidanceCard.Margin = new Padding(5, 0, 0, 0);
        guidanceCard.Padding = new Padding(14);
        summary.Controls.Add(guidanceCard, 1, 0);

        var guidance = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        guidance.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        guidance.RowStyles.Add(new RowStyle(SizeType.Percent, 62));
        guidance.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        guidance.RowStyles.Add(new RowStyle(SizeType.Percent, 38));
        guidanceCard.Controls.Add(guidance);

        var wTitle = new Label
        {
            Text = "Что сейчас происходит",
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 10f, FontStyle.Bold),
            ForeColor = Color.FromArgb(220, 225, 234),
            TextAlign = ContentAlignment.MiddleLeft
        };
        guidance.Controls.Add(wTitle, 0, 0);

        _whatHappening.Dock = DockStyle.Fill;
        _whatHappening.AutoSize = false;
        _whatHappening.AutoEllipsis = false;
        _whatHappening.ForeColor = Color.FromArgb(202, 208, 219);
        _whatHappening.TextAlign = ContentAlignment.TopLeft;
        guidance.Controls.Add(_whatHappening, 0, 1);

        var aTitle = new Label
        {
            Text = "Что делать тебе",
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 9f, FontStyle.Bold),
            ForeColor = Muted,
            TextAlign = ContentAlignment.MiddleLeft
        };
        guidance.Controls.Add(aTitle, 0, 2);

        _actionAdvice.Dock = DockStyle.Fill;
        _actionAdvice.AutoSize = false;
        _actionAdvice.AutoEllipsis = false;
        _actionAdvice.ForeColor = Color.FromArgb(104, 209, 137);
        _actionAdvice.TextAlign = ContentAlignment.TopLeft;
        guidance.Controls.Add(_actionAdvice, 0, 3);

        // All five metrics always share ONE row. A wrapping FlowLayoutPanel
        // previously clipped the last card on narrower windows.
        var cards = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 9,
            RowCount = 1,
            AutoScroll = false,
            Padding = new Padding(0, 3, 0, 3),
            Margin = new Padding(0, 0, 0, 8),
            BackColor = Bg
        };
        ConfigureEqualCardColumns(cards, 5, 8);
        cards.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _dashboardMetrics = cards;
        _dashboardRoot.Controls.Add(cards, 0, 1);
        AddMetricCard(cards, "node", "Текущая нода", "Физический сервер, который сейчас реально выбран внутри Smart-группы.");
        AddMetricCard(cards, "latency", "Задержка", "Сглаженная задержка текущей ноды. Чем меньше, тем отзывчивее соединение.");
        AddMetricCard(cards, "speed", "Последняя скорость", "Последний активный throughput-тест. Это не постоянное измерение и не скорость в реальном времени.");
        AddMetricCard(cards, "reliability", "Надёжность", "Сводная оценка доступности ноды с учётом краткой и долгой истории.");
        AddMetricCard(cards, "traffic", "Трафик сейчас ↓ / ↑", "Фактический текущий трафик Mihomo.");

        _dashboardLower.Dock = DockStyle.Fill;
        _dashboardLower.Margin = new Padding(0, 0, 0, 8);
        _dashboardLower.BackColor = Bg;
        _dashboardRoot.Controls.Add(_dashboardLower, 0, 2);

        _basicOverview.Dock = DockStyle.Fill;
        _basicOverview.BackColor = Bg;
        _dashboardLower.Controls.Add(_basicOverview);

        var basicCard = CardPanel();
        basicCard.Dock = DockStyle.Fill;
        basicCard.Padding = new Padding(16);
        _basicOverview.Controls.Add(basicCard);

        var basicLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        basicLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        basicLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        basicLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        basicCard.Controls.Add(basicLayout);

        var basicTitle = new Label
        {
            // Feature explanation, not a false assertion that automation is
            // currently active when the status above reports Paused.
            Text = "Как работает автовыбор",
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 12f, FontStyle.Bold),
            ForeColor = Color.FromArgb(219, 225, 235),
            TextAlign = ContentAlignment.MiddleLeft
        };
        basicLayout.Controls.Add(basicTitle, 0, 0);

        _basicDetail.Dock = DockStyle.Fill;
        _basicDetail.AutoSize = false;
        _basicDetail.AutoEllipsis = false;
        _basicDetail.ForeColor = Color.FromArgb(195, 201, 212);
        _basicDetail.TextAlign = ContentAlignment.TopLeft;
        basicLayout.Controls.Add(_basicDetail, 0, 1);

        var more = Btn("Показать расширенные данные");
        Tip(more, "Открывает расширенный интерфейс с графиками, соединениями, историей, настройками и техническим журналом.");
        more.AutoSize = false;
        more.Width = 225;
        more.Click += (_, _) => SetUiMode(UiMode.Advanced);

        var compare = Btn("Сравнить прокси");
        Tip(compare, "Открывает таблицу всех нод выбранного Smart-маршрута. Нода — один конкретный прокси/сервер.");
        compare.Click += (_, _) => ShowPage("nodes");

        var moreHost = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = new Padding(0), Padding = new Padding(0, 4, 0, 4), FlowDirection = FlowDirection.LeftToRight, WrapContents = true };
        ConfigureToolbarButton(more);
        ConfigureToolbarButton(compare);
        moreHost.Controls.Add(more);
        moreHost.Controls.Add(compare);
        basicLayout.Controls.Add(moreHost, 0, 2);

        _advancedOverview.Dock = DockStyle.Fill;
        _advancedOverview.BackColor = Bg;
        _dashboardLower.Controls.Add(_advancedOverview);

        var advancedGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 2, Margin = new Padding(0)
        };
        advancedGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        advancedGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        advancedGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 54));
        advancedGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 46));
        _advancedOverview.Controls.Add(advancedGrid);

        // Chart panels otherwise default to 200x100 and leave massive empty
        // areas inside each cell of the Overview at normal desktop widths.
        _latChart.Dock = DockStyle.Fill;
        _speedChart.Dock = DockStyle.Fill;
        _latChart.Margin = new Padding(0, 0, 5, 6);
        _speedChart.Margin = new Padding(5, 0, 0, 6);
        advancedGrid.Controls.Add(_latChart, 0, 0);
        advancedGrid.Controls.Add(_speedChart, 1, 0);

        var eventPanel = CardPanel();
        eventPanel.Margin = new Padding(0, 2, 0, 0);
        eventPanel.Padding = new Padding(10);
        advancedGrid.Controls.Add(eventPanel, 0, 1);
        advancedGrid.SetColumnSpan(eventPanel, 2);

        var eventLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        eventLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        eventLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        eventPanel.Controls.Add(eventLayout);

        var eventTitle = new Label
        {
            Text = "Последние важные события",
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 10f, FontStyle.Bold),
            ForeColor = Color.FromArgb(220, 225, 234),
            TextAlign = ContentAlignment.MiddleLeft
        };
        eventLayout.Controls.Add(eventTitle, 0, 0);

        _events.Dock = DockStyle.Fill;
        _events.View = View.Details;
        _events.FullRowSelect = true;
        _events.BackColor = DarkUiPalette.Surface;
        _events.ForeColor = TextColor;
        _events.BorderStyle = BorderStyle.None;
        _events.OwnerDraw = true;
        _events.HideSelection = false;
        _events.DrawColumnHeader += (_, e) =>
        {
            using var back = new SolidBrush(Color.FromArgb(20, 37, 62));
            e.Graphics.FillRectangle(back, e.Bounds);
            TextRenderer.DrawText(e.Graphics, e.Header?.Text ?? string.Empty, Font,
                Rectangle.Inflate(e.Bounds, -7, 0), TextColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            using var line = new Pen(DarkUiPalette.Border);
            e.Graphics.DrawLine(line, e.Bounds.Right - 1, e.Bounds.Top, e.Bounds.Right - 1, e.Bounds.Bottom);
        };
        _events.DrawItem += (_, _) => { /* Subitems render the details view. */ };
        _events.DrawSubItem += (_, e) =>
        {
            var selected = e.Item?.Selected == true;
            using var back = new SolidBrush(selected ? Color.FromArgb(31, 93, 190) :
                e.ItemIndex % 2 == 0 ? Color.FromArgb(13, 22, 38) : Color.FromArgb(16, 26, 44));
            e.Graphics.FillRectangle(back, e.Bounds);
            // ForeColor is set per event severity. Owner-drawn subitems must
            // honor it instead of painting every WARN/ERROR in plain white.
            var eventColor = selected ? Color.White : e.Item?.ForeColor ?? TextColor;
            TextRenderer.DrawText(e.Graphics, e.SubItem?.Text ?? string.Empty, Font,
                Rectangle.Inflate(e.Bounds, -7, 0), eventColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        };
        _events.Columns.Add("Время", 82);
        _events.Columns.Add("Событие", 140);
        _events.Columns.Add("Описание", 420);
        DarkNativeTheme.Apply(_events);
        _events.Resize += (_, _) => ResizeEventColumns();
        eventLayout.Controls.Add(_events, 0, 1);
        Tip(_events, "Последние значимые события: проверки скорости, переключения, калибровка и состояние Watchdog.");
        _dashboardRoot.Controls.Add(BuildDashboardQuickSettings(), 0, 3);
        p.ClientSizeChanged += (_, _) => FitDashboardQuickSettingsFold();
    }

    private Control BuildDashboardQuickSettings()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2,
            Name = "overview-quick-settings",
            Margin = new Padding(0, 24, 0, 0), BackColor = Bg
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.Controls.Add(new Label
        {
            Dock = DockStyle.Fill, Text = "⚙   Быстрые настройки",
            Font = new Font("Segoe UI", 12f, FontStyle.Bold),
            ForeColor = TextColor, TextAlign = ContentAlignment.MiddleLeft
        }, 0, 0);
        var cards = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1,
            BackColor = Bg, Margin = new Padding(0)
        };
        ConfigureEqualCardColumns(cards, 3, 10);
        root.Controls.Add(cards, 0, 1);

        TableLayoutPanel QuickCard(string title, string description, int column)
        {
            var panel = CardPanel();
            panel.Padding = new Padding(12, 9, 12, 9);
            panel.Margin = new Padding(0);
            cards.Controls.Add(panel, column * 2, 0);
            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, RowCount = 4, ColumnCount = 1,
                BackColor = panel.BackColor
            };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            // 42px accommodates 34px native button plus default 3px vertical margins.
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            panel.Controls.Add(layout);
            layout.Controls.Add(new Label
            {
                Text = title, Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 10.5f, FontStyle.Bold),
                ForeColor = TextColor, TextAlign = ContentAlignment.MiddleLeft
            }, 0, 0);
            layout.Controls.Add(new Label
            {
                Text = description, Dock = DockStyle.Fill, AutoEllipsis = false,
                ForeColor = Muted, TextAlign = ContentAlignment.TopLeft
            }, 0, 1);
            return layout;
        }

        var preset = QuickCard("Профиль поведения", "Весовые коэффициенты выбора нод: стабильность, скорость, задержка или игры.", 0);
        ConfigureOptionCombo(_dashboardPresetCombo, 180);
        _dashboardPresetCombo.Dock = DockStyle.Fill;
        _dashboardPresetCombo.Items.AddRange(UiText.PresetOptions(_engine.Config.Presets.Keys.OrderBy(x => x)).Cast<object>().ToArray());
        _dashboardPresetCombo.SelectionChangeCommitted += (_, _) =>
        {
            if (!_syncingControls) _dashboardPresetPending = true;
        };
        preset.Controls.Add(_dashboardPresetCombo, 0, 2);
        var applyPreset = Btn("✓  Применить профиль");
        ConfigureToolbarButton(applyPreset);
        applyPreset.Name = "overview-profile-apply";
        applyPreset.Margin = new Padding(3, 3, 3, 5);
        applyPreset.Dock = DockStyle.Fill;
        applyPreset.Click += (_, _) =>
        {
            if (_dashboardPresetCombo.SelectedItem is not UiOption selected) return;
            try
            {
                ApplyBehaviorPresetFromUi(selected.Key);
            }
            catch (Exception ex)
            {
                _log.Error("QUICK-PRESET", ex.ToString());
                _dashboardPresetPending = false;
                if (CanShowPassiveDialog())
                    WatchdogDialog.Show(this, ex.Message, "Профиль поведения", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        };
        preset.Controls.Add(applyPreset, 0, 3);
        Tip(applyPreset, "Применяет выбранный профиль поведения: меняет приоритет скорости, задержки и стабильности при выборе ноды.");
        Tip(_dashboardPresetCombo, "Выберите профиль поведения, затем нажмите «Применить профиль».");

        var nodes = QuickCard("Выбор ноды", "Автовыбор или фиксация конкретного сервера из действующей Smart-группы.", 1);
        ConfigureOptionCombo(_dashboardNodeCombo, 200);
        _dashboardNodeCombo.Dock = DockStyle.Fill;
        nodes.Controls.Add(_dashboardNodeCombo, 0, 2);
        var nodeActions = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        nodeActions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        nodeActions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        var pin = Btn("Закрепить");
        ConfigureToolbarButton(pin);
        pin.Name = "overview-node-pin";
        pin.Margin = new Padding(3, 3, 3, 5);
        pin.Dock = DockStyle.Fill;
        pin.Click += async (_, _) => await PinDashboardNodeAsync();
        nodeActions.Controls.Add(pin, 0, 0);
        var auto = Btn("Автовыбор");
        ConfigureToolbarButton(auto);
        auto.Name = "overview-node-auto";
        auto.Margin = new Padding(3, 3, 3, 5);
        auto.Dock = DockStyle.Fill;
        auto.Click += async (_, _) =>
        {
            _manualModeRequested = false;
            await ResumeAutomaticSelectionAsync();
            UpdateManualNodeStatus();
        };
        nodeActions.Controls.Add(auto, 1, 0);
        nodes.Controls.Add(nodeActions, 0, 3);
        Tip(_dashboardNodeCombo, "Выберите ноду текущего Smart-маршрута для ручной фиксации.");
        Tip(pin, "Закрепляет выбранную ноду и приостанавливает автоматическое переключение.");
        Tip(auto, "Снимает ручную фиксацию и возвращает автоматический выбор ноды.");

        var traffic = QuickCard("Основной трафик", "Куда направлять соединения, не попавшие под отдельные правила Clash.", 2);
        ConfigureTrafficCombo(_dashboardTrafficCombo, 200);
        _dashboardTrafficCombo.Dock = DockStyle.Fill;
        _dashboardTrafficCombo.SelectionChangeCommitted += (_, _) =>
        {
            if (!_syncingControls) _dashboardTrafficPending = true;
        };
        traffic.Controls.Add(_dashboardTrafficCombo, 0, 2);
        var applyTraffic = Btn("✓  Применить маршрут");
        ConfigureToolbarButton(applyTraffic);
        applyTraffic.Name = "overview-traffic-apply";
        applyTraffic.Margin = new Padding(3, 3, 3, 5);
        applyTraffic.Dock = DockStyle.Fill;
        applyTraffic.Click += async (_, _) =>
        {
            if (_dashboardTrafficCombo.SelectedIndex < 0) return;
            try
            {
                await ApplyUnmatchedSelectionAsync(_dashboardTrafficCombo.SelectedIndex == 1);
                _dashboardTrafficPending = false;
            }
            catch (Exception ex)
            {
                _log.Error("QUICK-TRAFFIC", ex.ToString());
                if (CanShowPassiveDialog())
                    WatchdogDialog.Show(this, ex.Message, "Основной трафик", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        };
        traffic.Controls.Add(applyTraffic, 0, 3);
        Tip(_dashboardTrafficCombo, "Выберите направление для трафика, не совпавшего с отдельными правилами Clash.");
        Tip(applyTraffic, "Применяет выбранное направление основного трафика; отдельные правила Clash сохраняют приоритет.");
        return root;
    }

    private void RefreshDashboardNodeChoices(EngineSnapshot snapshot)
    {
        if (_currentPage != "dash" || _dashboardNodeCombo.IsDisposed) return;
        var fingerprint = snapshot.ManagedGroup + "\u001f" +
            string.Join("\u001f", snapshot.Nodes.Select(n => n.Name));
        if (fingerprint == _dashboardNodesFingerprint) return;
        if (_dashboardNodeCombo.DroppedDown) return;
        _dashboardNodesFingerprint = fingerprint;
        var old = (_dashboardNodeCombo.SelectedItem as UiOption)?.Key;
        var want = old ?? (_engine.Config.ManualNodeEnabled ? _engine.Config.ManualNodeName : snapshot.CurrentNode);
        _syncingControls = true;
        try
        {
            _dashboardNodeCombo.BeginUpdate();
            try
            {
                _dashboardNodeCombo.Items.Clear();
                foreach (var node in snapshot.Nodes)
                    _dashboardNodeCombo.Items.Add(new UiOption(node.Name, UiText.DisplayNode(node.Name), "Ручная фиксация ноды"));
                SelectOption(_dashboardNodeCombo, want);
            }
            finally { _dashboardNodeCombo.EndUpdate(); }
        }
        finally { _syncingControls = false; }
    }

    private async Task<bool> ResolvePinAsync(string group, string node, WatchdogEngine.ManualPinResult result)
    {
        while (!result.Saved && CanShowPassiveDialog())
        {
            if (!result.CanRetry)
            {
                WatchdogDialog.Show(this, result.Message, "Ручной выбор", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                break;
            }
            if (WatchdogDialog.Show(this, result.Message + "\r\n\r\nПовторить сохранение без переключения маршрута?",
                "Нода не закреплена", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) break;
            result = await _engine.RetryManualNodeSaveAsync(group, node, CancellationToken.None);
        }
        return result.Saved;
    }

    private async Task PinDashboardNodeAsync()
    {
        if (_nodeCommandBusy || _dashboardNodeCombo.SelectedItem is not UiOption option) return;
        var snapshot = _engine.Snapshot;
        if (!snapshot.Nodes.Any(x => x.Name == option.Key) || string.IsNullOrWhiteSpace(snapshot.ManagedGroup))
        {
            WatchdogDialog.Show(this, "Выбранная нода исчезла из Smart-группы. Обновите список.",
                "Ручной выбор", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (WatchdogDialog.Show(this, $"Закрепить «{option.Label}»? Автоматический failover будет приостановлен.",
                "Ручной выбор", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        _nodeCommandBusy = true;
        UpdateManualNodeStatus();
        try
        {
            var result = await _engine.SetManualNodeAsync(snapshot.ManagedGroup, option.Key, CancellationToken.None);
            if (!result.Saved) _log.Warn("QUICK-NODE", "Mihomo rejected manual node pin or save failed. " + result.Message);
            if (await ResolvePinAsync(snapshot.ManagedGroup, option.Key, result))
            {
                _manualModeRequested = true;
                _lastNodesSignature = string.Empty;
            }
        }
        catch (Exception ex)
        {
            _log.Error("QUICK-NODE", ex.ToString());
            if (CanShowPassiveDialog())
                WatchdogDialog.Show(this, ex.Message, "Ручной выбор", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _nodeCommandBusy = false;
            UpdateManualNodeStatus();
        }
    }

    private void BuildNodes()
    {
        var p = Page("nodes");
        var scrollHost = new BufferedUiPanel { Dock = DockStyle.Fill, BackColor = Bg, AutoScroll = true };
        _proxyScrollHost = scrollHost;
        DarkNativeTheme.Apply(scrollHost);
        p.Controls.Add(scrollHost);
        var root = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 1, RowCount = 6, BackColor = Bg, Padding = new Padding(10, 10, 10, 20) };
        _proxyLayout = root;
        scrollHost.Controls.Add(root);
        // At small window sizes the controls retain their preferred geometry.
        // The page scrolls vertically instead of hiding node rows or action buttons.
        scrollHost.Resize += (_, _) => UpdateProxyScrollableHeight();
        UpdateProxyScrollableHeight();
        // Compact explanatory chrome: the useful node list must not remain
        // completely below the fold in the smallest supported window.
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 102));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
        // root must remain a child of scrollHost! Adding it to p would re-parent
        // it and make AutoScroll a no-op, hiding the manual-pin action buttons.
        scrollHost.Controls.SetChildIndex(root, 0);

        var top = PageIntro(
            "Прокси и выбор ноды",
            "Сравните ноды по задержке и надёжности. Автовыбор следит за качеством; ручной выбор закрепляет выделенную строку.");
        _proxyIntro = top;
        // The generic PageIntro has 24px vertical padding; reduce it for the
        // smaller proxy header so its last line is not visibly clipped.
        top.Padding = new Padding(14, 6, 14, 6);
        root.Controls.Add(top, 0, 0);

        var modesHost = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 6, 0, 6)
        };
        modesHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        modesHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        root.Controls.Add(modesHost, 0, 1);

        Panel CreateModeCard(string title, string subtitle, string body, bool selected)
        {
            var card = CardPanel();
            card.Margin = selected ? new Padding(0, 0, 5, 0) : new Padding(5, 0, 0, 0);
            card.Padding = new Padding(14, 10, 14, 10);
            card.BackColor = selected ? Color.FromArgb(16, 28, 48) : Color.FromArgb(19, 29, 43);
            // One compact selection marker; decorative duplicate glyph used 56px of
            // scarce text width and clipped descriptions at the default window size.
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, BackColor = card.BackColor };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 36));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            card.Controls.Add(layout);

            var dot = new Label
            {
                Dock = DockStyle.Fill,
                Text = selected ? "◉" : "○",
                Font = new Font("Segoe UI Symbol", 18f, FontStyle.Bold),
                ForeColor = selected ? Color.FromArgb(77, 145, 255) : Color.FromArgb(190, 208, 230),
                TextAlign = ContentAlignment.TopCenter,
                Margin = new Padding(0)
            };
            layout.Controls.Add(dot, 0, 0);
            if (title == "Автовыбор") _autoModeMarker = dot;
            else _manualModeMarker = dot;
            layout.SetRowSpan(dot, 3);

            var t = new Label
            {
                Text = title,
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 12.5f, FontStyle.Bold),
                ForeColor = TextColor,
                TextAlign = ContentAlignment.MiddleLeft
            };
            layout.Controls.Add(t, 1, 0);

            var s = new Label
            {
                Text = subtitle,
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                ForeColor = selected ? Color.FromArgb(104, 171, 255) : Color.FromArgb(90, 186, 255),
                TextAlign = ContentAlignment.MiddleLeft
            };
            layout.Controls.Add(s, 1, 1);

            var d = new Label
            {
                Text = body,
                Dock = DockStyle.Fill,
                ForeColor = Muted,
                AutoEllipsis = false,
                AutoSize = false,
                TextAlign = ContentAlignment.TopLeft
            };
            layout.Controls.Add(d, 1, 2);
            if (title == "Автовыбор") _autoModeDescription = d;
            else _manualModeDescription = d;
            // Compact windows hide only the long descriptions, which remain
            // available to mouse users via the whole card and to assistive tools.
            Tip(card, body);
            Tip(t, body);
            Tip(s, body);
            Tip(d, body);
            return card;
        }

        _autoModeCard = CreateModeCard(
            "Автовыбор",
            "Рекомендуется",
            "Переключает ноды по качеству сети и доступности.",
            true);
        _manualModeCard = CreateModeCard(
            "Ручной выбор",
            "Выберите ноду из списка",
            "Закрепляет сервер без автоматических переключений.",
            false);
        modesHost.Controls.Add(_autoModeCard, 0, 0);
        modesHost.Controls.Add(_manualModeCard, 1, 0);

        // Every visible part of a mode card is clickable, not just its border.
        WireModeCardClick(_autoModeCard, async (_, _) =>
        {
            if (_nodeCommandBusy) return;
            _manualModeRequested = false;
            if (_engine.Config.ManualNodeEnabled) await ResumeAutomaticSelectionAsync();
            UpdateManualNodeStatus();
        });
        WireModeCardClick(_manualModeCard, (_, _) =>
        {
            if (_nodeCommandBusy) return;
            _manualModeRequested = true;
            UpdateManualNodeStatus();
            _nodes.Focus();
        });

        var statusBanner = CardPanel();
        _manualStatusBanner = statusBanner;
        statusBanner.Dock = DockStyle.Fill;
        statusBanner.BackColor = Color.FromArgb(12, 64, 48);
        statusBanner.Padding = new Padding(14, 9, 14, 9);
        root.Controls.Add(statusBanner, 0, 2);
        // The first-line status already states what to do. A second paragraph
        // consumed 40+ px yet pushed the node table off the screen.
        var bannerLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 1, BackColor = statusBanner.BackColor };
        bannerLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        statusBanner.Controls.Add(bannerLayout);

        var bannerLeft = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1,
            BackColor = statusBanner.BackColor, Margin = new Padding(0)
        };
        bannerLeft.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 42));
        bannerLeft.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bannerLeft.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 168));
        bannerLeft.Controls.Add(new Label
        {
            Text = "ℹ",
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI Symbol", 22f, FontStyle.Bold),
            ForeColor = Color.FromArgb(78, 238, 137),
            TextAlign = ContentAlignment.MiddleCenter
        }, 0, 0);
        _manualNodeStatus.Dock = DockStyle.Fill;
        _manualNodeStatus.ForeColor = Color.FromArgb(225, 244, 235);
        _manualNodeStatus.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
        _manualNodeStatus.TextAlign = ContentAlignment.MiddleLeft;
        _manualNodeStatus.AutoEllipsis = true;
        _manualNodeStatus.Text = "Автовыбор активен · Watchdog сам выбирает лучшую ноду";
        bannerLeft.Controls.Add(_manualNodeStatus, 1, 0);
        bannerLayout.Controls.Add(bannerLeft, 0, 0);

        var explain = Btn("Почему эта нода?");
        ConfigureToolbarButton(explain);
        explain.Dock = DockStyle.Fill;
        explain.Margin = new Padding(6, 0, 0, 0);
        explain.Click += (_, _) => ShowNodeDecision();
        bannerLeft.Controls.Add(explain, 2, 0);
        Tip(explain, "Показать решение Watchdog и сравнить текущую ноду с подтверждённой альтернативой.");
        Tip(statusBanner, "Выделите ноду в таблице и нажмите «Применить ручной выбор». В ручном режиме Watchdog продолжает мониторинг, но не переключает сервер автоматически.");

        var tools = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            Name = "proxy-toolbar", Margin = new Padding(0, 3, 0, 3),
            BackColor = Bg
        };
        tools.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 242));
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute));
        root.Controls.Add(tools, 0, 3);

        var listTitle = new Label
        {
            Text = "Список доступных нод",
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 3, 8, 3),
            Font = new Font("Segoe UI", 12.5f, FontStyle.Bold),
            ForeColor = TextColor,
            TextAlign = ContentAlignment.MiddleLeft
        };
        tools.Controls.Add(listTitle, 0, 0);

        var refresh = ProfileUpdateButton();
        tools.ColumnStyles[2].Width = refresh.Width;
        _proxyRefreshButton = refresh;
        refresh.MinimumSize = new Size(84, 0);
        refresh.Dock = DockStyle.None;
        refresh.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
        refresh.Margin = new Padding(0, 5, 0, 3);
        // Add in final cell order. Repositioning after two controls occupied
        // one TableLayoutPanel cell left titles and button captions unpainted.
        tools.Controls.Add(refresh, 2, 0);

        // Keep Smart-route switching available when the oversized global
        // command band is hidden on the proxy page.
        var routeHolder = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1,
            Margin = new Padding(0, 2, 8, 2), BackColor = Surface
        };
        // 68px wrapped «Маршрут» into two lines at 880x580.
        routeHolder.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 82));
        routeHolder.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        routeHolder.Controls.Add(new Label
        {
            Text = "Маршрут", Dock = DockStyle.Fill, ForeColor = Color.FromArgb(126, 183, 255),
            Font = new Font("Segoe UI", 9f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft
        }, 0, 0);
        ConfigureOptionCombo(_proxyRouteCombo, 160);
        // OwnerDrawFixed DropDownList ignores Dock=Fill for its closed height.
        // Increasing ItemHeight gives the route picker a full-sized click target.
        _proxyRouteCombo.ItemHeight = 26;
        _proxyRouteCombo.Dock = DockStyle.None;
        _proxyRouteCombo.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
        _proxyRouteCombo.Margin = new Padding(0, 3, 0, 0);
        refresh.Height = _proxyRouteCombo.Height;
        _proxyRouteCombo.SizeChanged += (_, _) =>
        {
            if (_proxyRefreshButton is { IsDisposed: false } button &&
                button.Height != _proxyRouteCombo.Height)
                button.Height = _proxyRouteCombo.Height;
        };
        _proxyRouteCombo.Items.AddRange(UiText.RouteOptions.Cast<object>().ToArray());
        _proxyRouteCombo.AccessibleName = "Smart-маршрут для списка прокси";
        _proxyRouteCombo.SelectionChangeCommitted += async (_, _) =>
        {
            if (_syncingControls || _proxyRouteCombo.SelectedItem is not UiOption option) return;
            await RunUiActionSafelyAsync("Smart route", () =>
                SetSmartGroupFromUiAsync(option.Key));
        };
        routeHolder.Controls.Add(_proxyRouteCombo, 1, 0);
        tools.Controls.Add(routeHolder, 1, 0);
        Tip(_proxyRouteCombo, "Выберите Smart-маршрут. Список нод обновляется для выбранной группы.");

        SetupGrid(_nodes);
        _nodes.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _nodes.MultiSelect = false;
        _nodes.Dock = DockStyle.Fill;
        _nodes.SelectionChanged += (_, _) =>
        {
            if (_rebuildingNodeRows) return;
            _selectedNodeName = _nodes.SelectedRows.Count == 1
                ? _nodes.SelectedRows[0].Tag as string : null;
            UpdateManualNodeStatus();
        };
        var cols = new[]
        {
            "Нода", "Оценка", "Доступна", "Ping", "Ср. ping", "Jitter", "Скорость",
            "Надёжность", "10 мин", "1 час", "24 часа", "Ошибки", "Карантин"
        };
        foreach (var c in cols) _nodes.Columns.Add(c, c);
        var familyMenu = new ContextMenuStrip();
        DarkMenu.Apply(familyMenu);
        var groupFamilies = new ToolStripMenuItem("Показать семейства нод")
            { CheckOnClick = true, ToolTipText = "Объединяет варианты с одинаковым названием в раскрываемые группы." };
        var collapseFamilies = new ToolStripMenuItem("Свернуть все семейства")
            { ToolTipText = "Оставляет в таблице заголовки групп. Каждую группу можно открыть отдельно." };
        var expandFamilies = new ToolStripMenuItem("Развернуть все семейства")
            { ToolTipText = "Показывает все варианты нод внутри групп." };
        var groupUnavailable = new ToolStripMenuItem("Сгруппировать недоступные ноды")
            { CheckOnClick = true, ToolTipText = "Помещает недоступные ноды под общий заголовок, который можно раскрыть." };
        groupFamilies.CheckedChanged += (_, _) =>
        {
            _groupProxyFamilies = groupFamilies.Checked;
            RefreshProxyLayout();
        };
        groupUnavailable.CheckedChanged += (_, _) =>
        {
            _groupUnavailableProxyNodes = groupUnavailable.Checked;
            _proxyUnavailableCollapsed = groupUnavailable.Checked;
            RefreshProxyLayout();
        };
        collapseFamilies.Click += (_, _) => { SetProxyFamiliesCollapsed(true); RefreshProxyLayout(); };
        expandFamilies.Click += (_, _) => { SetProxyFamiliesCollapsed(false); RefreshProxyLayout(); };
        familyMenu.Opening += (_, _) =>
        {
            collapseFamilies.Visible = expandFamilies.Visible = _groupProxyFamilies;
            groupUnavailable.Visible = !_groupProxyFamilies;
            var families = _nodes.Rows.Cast<DataGridViewRow>().Select(row => row.Tag).OfType<ProxyGroupRow>()
                .Where(group => !group.Unavailable).ToArray();
            collapseFamilies.Enabled = expandFamilies.Enabled = families.Length > 0;
            collapseFamilies.Checked = families.Length > 0 && families.All(group => IsProxyFamilyCollapsed(group.Name));
            expandFamilies.Checked = families.Length > 0 && families.All(group => !IsProxyFamilyCollapsed(group.Name));
        };
        familyMenu.Items.AddRange([groupFamilies, collapseFamilies, expandFamilies, groupUnavailable]);
        _nodes.ContextMenuStrip = familyMenu;
        _nodes.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0) ToggleProxyGroup(_nodes.Rows[e.RowIndex]);
        };
        _nodes.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter || _nodes.CurrentRow == null || !ToggleProxyGroup(_nodes.CurrentRow)) return;
            e.Handled = e.SuppressKeyPress = true;
        };
        _nodes.Columns[0].MinimumWidth = 210;
        _nodes.Columns[0].FillWeight = 300;
        for (var col = 1; col < _nodes.Columns.Count; col++)
            _nodes.Columns[col].FillWeight = col == 6 || col == 7 ? 96 : 68;

        _nodes.Columns[0].ToolTipText = "Правый щелчок открывает настройки группировки нод.";
        _nodes.Columns[1].ToolTipText = "Сводная оценка 0–100. Учитывает надёжность, задержку, jitter, скорость, историю и выбранный профиль.";
        _nodes.Columns[2].ToolTipText = "Последняя health-check проверка доступности.";
        _nodes.Columns[3].ToolTipText = "Последний измеренный ping.";
        _nodes.Columns[4].ToolTipText = "Сглаженная задержка (EWMA), менее чувствительная к одиночным всплескам.";
        _nodes.Columns[5].ToolTipText = "Колебания задержки. Особенно важны для игр и голосовых звонков.";
        _nodes.Columns[6].ToolTipText = "Последняя измеренная реальная скорость ноды.";
        _nodes.Columns[7].ToolTipText = "Сводная надёжность с учётом разных временных окон.";
        _nodes.Columns[8].ToolTipText = "Сглаженная оценка успешности проверок с горизонтом около 10 минут.";
        _nodes.Columns[9].ToolTipText = "Сглаженная оценка успешности проверок с горизонтом около часа.";
        _nodes.Columns[10].ToolTipText = "Сглаженная оценка успешности проверок с горизонтом около суток.";
        _nodes.Columns[11].ToolTipText = "Сколько health-check подряд завершились неудачно.";
        _nodes.Columns[12].ToolTipText = "Сколько ещё нода временно исключена из выбора после подтверждённой проблемы.";
        root.Controls.Add(WrapGrid(_nodes), 0, 4);

        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 1,
            Margin = new Padding(0, 8, 0, 0)
        };
        for (var i = 0; i < 4; i++) footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        root.Controls.Add(footer, 0, 5);

        var pin = new DarkNodeActionButton
        {
            Text = "Применить ручной выбор",
            Dock = DockStyle.Fill,
            Font = Font,
            ForeColor = Color.White
        };
        pin.BackColor = Accent;
        pin.FlatAppearance.BorderColor = Color.FromArgb(108, 166, 255);
        _pinNodeButton = pin;
        pin.Click += async (_, _) => await ApplyManualNodeFromGridAsync();
        footer.Controls.Add(pin, 0, 0);

        var auto = new DarkNodeActionButton
        {
            Text = "Вернуться к автовыбору",
            Dock = DockStyle.Fill,
            Font = Font,
            ForeColor = Color.White,
            BackColor = Color.FromArgb(18, 31, 50)
        };
        auto.Click += async (_, _) =>
        {
            _manualModeRequested = false;
            await ResumeAutomaticSelectionAsync();
            UpdateManualNodeStatus();
        };
        _autoNodeButton = auto;
        footer.Controls.Add(auto, 1, 0);

        var measure = new DarkNodeActionButton { Text = "Проверить скорость", Dock = DockStyle.Fill, Font = Font,
            ForeColor = Color.White, BackColor = Color.FromArgb(18, 31, 50) };
        const string speedHelp = "Сначала Watchdog ждёт свободного тестового порта. Активный замер занимает до 8 с вместе с подтверждением ноды и резервной попыткой.";
        var measureReset = CaptionReset(measure, "Проверить скорость", speedHelp);
        measure.Click += async (_, _) =>
        {
            if (_manualSpeedCancellation is { } active)
            {
                measure.Enabled = false;
                measure.Text = "Отменяю…";
                active.Cancel();
                return;
            }
            var node = _selectedNodeName;
            var group = _engine.Snapshot.ManagedGroup;
            if (string.IsNullOrWhiteSpace(node) || string.IsNullOrWhiteSpace(group))
            {
                if (CanShowPassiveDialog()) WatchdogDialog.Show(this, "Выберите ноду в таблице и повторите проверку.", "Проверка скорости", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(150));
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            using var progress = new System.Windows.Forms.Timer { Interval = 200 };
            _manualSpeedNode = UiText.DisplayNode(node);
            _manualSpeedCancellation = cancellation;
            measureReset.Stop();
            measure.Text = "Отменить замер";
            Tip(measure, "Отменить ожидание или активный замер. Нода — " + _manualSpeedNode);
            progress.Tick += (_, _) => { if (!IsDisposed && Visible && _currentPage == "nodes") UpdateManualNodeStatus(); };
            string? error = null;
            try
            {
                var pending = _engine.MeasureSelectedSpeedAsync(group, node, cancellation.Token);
                UpdateManualNodeStatus();
                progress.Start();
                var speed = await pending;
                if (!IsDisposed)
                {
                    measure.Text = $"Измерено: {speed:0.0} Мбит/с";
                    Tip(measure, $"Нода — {_manualSpeedNode}. Знак ≈ в таблице означает приблизительный результат. Сервер и время показаны в подсказке.");
                    measureReset.Start();
                }
            }
            catch (OperationCanceledException)
            {
                if (timeout.IsCancellationRequested) error = "Истекло время ожидания проверки скорости.";
                else if (!cancellation.IsCancellationRequested) error = "Проверка скорости прервана.";
            }
            catch (Exception ex) { error = ex.Message; }
            finally
            {
                progress.Stop();
                _manualSpeedCancellation = null;
                _manualSpeedNode = "";
                if (!IsDisposed && !measure.IsDisposed)
                {
                    measure.Enabled = true;
                    if (cancellation.IsCancellationRequested || error != null)
                    {
                        measure.Text = "Проверить скорость";
                        Tip(measure, speedHelp);
                    }
                    UpdateManualNodeStatus();
                }
            }
            if (error != null && !IsDisposed && CanShowPassiveDialog())
                WatchdogDialog.Show(this, error, "Проверка скорости", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        };
        var ping = new DarkNodeActionButton { Text = "Проверить пинг", Dock = DockStyle.Fill, Font = Font,
            ForeColor = Color.White, BackColor = Color.FromArgb(18, 31, 50) };
        var pingReset = CaptionReset(ping, "Проверить пинг", "Один HTTP-замер задержки выбранной ноды без переключения маршрута.");
        ping.Click += async (_, _) =>
        {
            var node = _selectedNodeName;
            if (string.IsNullOrEmpty(node))
            {
                if (CanShowPassiveDialog()) WatchdogDialog.Show(this, "Выберите ноду в списке прокси.", "Проверка пинга");
                return;
            }
            if (!_engine.Snapshot.Nodes.Any(n => n.Name == node && n.Alive))
            {
                if (CanShowPassiveDialog()) WatchdogDialog.Show(this,
                    "Пинг можно измерить, когда нода ответит на проверку доступности.", "Проверка пинга");
                return;
            }
            pingReset.Stop();
            ping.Enabled = false;
            ping.Text = "Измеряю…";
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(_engine.Config.LatencyTimeoutMs + 3000));
                var ms = await _engine.Api.MeasureNodeLatencyAsync(node, timeout.Token);
                if (!IsDisposed) { ping.Text = $"{ms} мс"; Tip(ping, UiText.DisplayNode(node) + $": {ms} мс"); }
            }
            catch (Exception ex)
            {
                _log.Warn("MANUAL-LATENCY", ex.Message);
                if (!IsDisposed) { ping.Text = "Нет замера"; Tip(ping, "Mihomo не подтвердил результат. Попробуйте повторить замер."); }
            }
            finally { if (!IsDisposed) { ping.Enabled = true; pingReset.Start(); } }
        };
        footer.Controls.Add(ping, 2, 0);
        footer.Controls.Add(measure, 3, 0);

        Tip(pin, "Зафиксировать выделенную ноду. Автоматические переключения приостанавливаются; мониторинг продолжается.");
        Tip(auto, "Снять фиксацию и снова разрешить Watchdog выбирать наиболее подходящую ноду.");
        UpdateManualNodeStatus();
    }

    private static void WireModeCardClick(Control root, EventHandler click)
    {
        root.Cursor = Cursors.Hand;
        root.Click += click;
        foreach (Control child in root.Controls)
            WireModeCardClick(child, click);
    }

    private void UpdateProxyScrollableHeight()
    {
        if (_proxyScrollHost is null || _proxyLayout is null || _proxyLayout.IsDisposed) return;
        var targetHeight = Math.Max(LogicalToDeviceUnits(690), _proxyScrollHost.ClientSize.Height - 4);
        if (_proxyLayout.Height != targetHeight) _proxyLayout.Height = targetHeight;
        _proxyLayout.Width = Math.Max(1, _proxyScrollHost.ClientSize.Width - (_proxyScrollHost.VerticalScroll.Visible ? SystemInformation.VerticalScrollBarWidth : 0));
    }

    private void UpdateManualNodeStatus()
    {
        if (_manualNodeStatus.IsDisposed) return;
        var cfg = _engine.Config;
        // Selection mode and current engine activity are different states:
        // a Smart route may not be active even when manual pinning is disabled.
        // Do not show a green "Автовыбор активен" while the engine is Paused.
        var autoUnavailable = !_snap.ApiOnline || _snap.Status == EngineStatus.Paused ||
            string.IsNullOrWhiteSpace(_snap.CurrentNode);
        var automaticState = !_snap.ApiOnline
            ? "Mihomo недоступен · автовыбор ожидает подключения"
            : _snap.Status == EngineStatus.Paused
                ? "Автовыбор на паузе · выберите Smart-маршрут"
                : autoUnavailable ? _snap.StatusText : "Автовыбор активен · Watchdog сам выбирает ноду";
        var mode = autoUnavailable ? automaticState : cfg.ManualNodeEnabled
            ? _snap.CurrentNode == cfg.ManualNodeName && _snap.ManagedGroup == cfg.ManualNodeGroup
                ? $"Ручная фиксация: {UiText.DisplayNode(cfg.ManualNodeName)} · автопереключение отключено"
                : $"Активна «{UiText.DisplayNode(_snap.CurrentNode)}» · сохранена «{UiText.DisplayNode(cfg.ManualNodeName)}»"
            : _manualModeRequested
                ? "Выберите ноду и подтвердите фиксацию · " +
                    (autoUnavailable ? "автовыбор пока приостановлен" : "автоподбор пока работает")
                : automaticState;
        // The status strip is one line high. No selected node is already
        // explained by the action tooltip: don't truncate the actual state.
        var choice = string.IsNullOrEmpty(_selectedNodeName)
            ? string.Empty
            : $" · нода: {UiText.DisplayNode(_selectedNodeName)}";
        var probeWarning = _engine.Api.ProbeWarningText;
        if (_manualSpeedCancellation != null)
        {
            mode = _engine.ManualSpeedStatus;
            choice = " · " + _manualSpeedNode;
        }
        else if (probeWarning != null)
        {
            mode = "Замер пропущен · " + probeWarning;
            choice = "";
        }
        SetTextIfChanged(_manualNodeStatus, mode + choice);
        SetTipIfChanged(_manualNodeStatus, mode + choice);
        var color = _manualSpeedCancellation != null ? Color.FromArgb(142, 207, 255) :
            probeWarning != null || cfg.ManualNodeEnabled ? Color.FromArgb(238, 190, 90) :
            _manualModeRequested ? Color.FromArgb(104, 171, 255) :
            autoUnavailable ? Color.FromArgb(241, 187, 101) : Color.FromArgb(111, 229, 163);
        if (_manualNodeStatus.ForeColor != color) _manualNodeStatus.ForeColor = color;
        if (_manualStatusBanner is not null)
        {
            var bannerColor = _manualSpeedCancellation != null ? Color.FromArgb(20, 43, 75) :
                probeWarning != null || cfg.ManualNodeEnabled ? Color.FromArgb(55, 44, 26) :
                _manualModeRequested ? Color.FromArgb(20, 43, 75) :
                autoUnavailable ? Color.FromArgb(57, 42, 27) : Color.FromArgb(12, 64, 48);
            if (_manualStatusBanner.BackColor != bannerColor)
            {
                _manualStatusBanner.BackColor = bannerColor;
                // The screenshot showed a green nested strip inside the
                // amber paused banner. Tint the entire nested WinForms tree,
                // including the icon, not just the direct TableLayoutPanel.
                var pending = new Queue<Control>();
                pending.Enqueue(_manualStatusBanner);
                while (pending.Count > 0)
                {
                    var control = pending.Dequeue();
                    control.BackColor = bannerColor;
                    if (control is Label symbol && symbol.Text == "ℹ")
                        symbol.ForeColor = color;
                    foreach (Control child in control.Controls)
                        pending.Enqueue(child);
                }
            }
        }
        var manualActive = cfg.ManualNodeEnabled || _manualModeRequested;
        if (_autoModeCard is not null && _manualModeCard is not null)
        {
            SetNodeModeCardSelected(_autoModeCard, !manualActive);
            SetNodeModeCardSelected(_manualModeCard, manualActive);
        }
        if (_autoModeMarker is not null)
        {
            SetTextIfChanged(_autoModeMarker, manualActive ? "○" : "◉");
            _autoModeMarker.ForeColor = manualActive ? Muted : Accent;
        }
        if (_manualModeMarker is not null)
        {
            SetTextIfChanged(_manualModeMarker, manualActive ? "◉" : "○");
            _manualModeMarker.ForeColor = manualActive ? Accent : Muted;
        }
        if (_pinNodeButton != null)
        {
            var enabled = !_nodeCommandBusy && !string.IsNullOrEmpty(_selectedNodeName)
                && (!cfg.ManualNodeEnabled || !string.Equals(cfg.ManualNodeName, _selectedNodeName, StringComparison.Ordinal));
            if (_pinNodeButton.Enabled != enabled) _pinNodeButton.Enabled = enabled;
        }
        if (_autoNodeButton != null)
        {
            var enabled = !_nodeCommandBusy && (cfg.ManualNodeEnabled || _manualModeRequested);
            if (_autoNodeButton.Enabled != enabled) _autoNodeButton.Enabled = enabled;
        }
    }

    private static void SetNodeModeCardSelected(Panel card, bool selected)
    {
        var color = selected ? Color.FromArgb(20, 48, 85) : Color.FromArgb(19, 29, 43);
        if (card.BackColor != color) card.BackColor = color;
        // Child panels must repaint the same surface, otherwise the selection border
        // changes but the large card body stays permanently in its initial color.
        foreach (Control child in card.Controls)
            if (child is TableLayoutPanel && child.BackColor != color) child.BackColor = color;
    }

    private async Task ApplyManualNodeFromGridAsync()
    {
        if (_nodeCommandBusy || string.IsNullOrEmpty(_selectedNodeName)) return;
        // Trust the explicit selected row, not CurrentRow (which WinForms may change
        // during periodic Rows.Clear/Rows.Add, even without a user selection).
        var node = _selectedNodeName;
        if (_nodes.SelectedRows.Count != 1 ||
            !string.Equals(_nodes.SelectedRows[0].Tag as string, node, StringComparison.Ordinal))
        {
            UpdateManualNodeStatus();
            return;
        }
        var snap = _engine.Snapshot;
        var group = snap.ManagedGroup;
        if (string.IsNullOrWhiteSpace(group) || !snap.Nodes.Any(n => n.Name == node))
        {
            WatchdogDialog.Show(this, "Список прокси изменился. Обновите вкладку и выберите ноду снова.",
                "Ручной выбор", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (WatchdogDialog.Show(this,
                $"Закрепить ноду «{node}»?\nАвтоматический failover будет приостановлен до возврата к автовыбору.",
                "Ручной выбор ноды", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;

        _nodeCommandBusy = true;
        UpdateManualNodeStatus();
        _uiHang.MarkOperation("Manual node selection: " + node);
        try
        {
            var result = await _engine.SetManualNodeAsync(group, node, CancellationToken.None);
            if (!result.Saved) _log.Warn("UI-MANUAL", "Mihomo rejected manual node pin or save failed. " + result.Message);
            if (await ResolvePinAsync(group, node, result)) _manualModeRequested = true;
            _lastNodesSignature = "";
            RefreshNodes(_engine.Snapshot);
        }
        catch (Exception ex)
        {
            _log.Error("UI-MANUAL", ex.ToString());
            if (CanShowPassiveDialog())
                WatchdogDialog.Show(this, ex.Message, "Ручной выбор", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _nodeCommandBusy = false;
            UpdateManualNodeStatus();
        }
    }

    private async Task ResumeAutomaticSelectionAsync()
    {
        if (_nodeCommandBusy || !_engine.Config.ManualNodeEnabled) return;
        _nodeCommandBusy = true;
        UpdateManualNodeStatus();
        _uiHang.MarkOperation("Manual node selection: resume automatic");
        try
        {
            await _engine.ResumeAutomaticAsync(CancellationToken.None);
            _lastNodesSignature = "";
            RefreshNodes(_engine.Snapshot);
        }
        catch (Exception ex)
        {
            _log.Error("UI-MANUAL", ex.ToString());
            if (CanShowPassiveDialog())
                WatchdogDialog.Show(this, ex.Message, "Автовыбор", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _nodeCommandBusy = false;
            UpdateManualNodeStatus();
        }
    }

    private void BuildConnections()
    {
        var p = Page("connections");
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = Bg };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 84));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        p.Controls.Add(root);

        var top = PageIntro(
            "Активные соединения",
            "Процессы, адреса, правила Clash и фактические цепочки трафика.");
        root.Controls.Add(top, 0, 0);

        var viewTabs = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false, AutoScroll = false, Margin = new Padding(0), Padding = new Padding(4, 4, 0, 4), Name = "connections-tabs",
            BackColor = Bg
        };
        var activeTab = Btn("Активные");
        var closedTab = Btn("Недавно закрытые");
        ConfigureToolbarButton(activeTab);
        ConfigureToolbarButton(closedTab);
        activeTab.Width = 145;
        closedTab.Width = 185;
        _connectionsActiveTab = activeTab;
        _connectionsClosedTab = closedTab;
        activeTab.Click += (_, _) => SelectConnectionView(false);
        closedTab.Click += (_, _) => SelectConnectionView(true);
        viewTabs.Controls.Add(activeTab);
        viewTabs.Controls.Add(closedTab);
        viewTabs.Controls.Add(_connectionsFreshness);
        root.Controls.Add(viewTabs, 0, 1);
        Tip(activeTab, "Только активные соединения из последнего снимка Mihomo.");
        Tip(closedTab, "Соединения, исчезнувшие между снимками, пока открыта вкладка. Это локальный временный список, а не история Mihomo.");
        UpdateConnectionTabs();

        // A single fixed toolbar row does not wrap into a clipped second row
        // on 880px screens or when Windows font scaling is increased.
        var actionBar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1,
            BackColor = Surface, Name = "connections-toolbar",
            Margin = new Padding(0),
            Padding = new Padding(8, 6, 8, 6)
        };
        actionBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LogicalToDeviceUnits(196)));
        actionBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LogicalToDeviceUnits(116)));
        actionBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        actionBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LogicalToDeviceUnits(136)));
        actionBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var close = Btn("Закрыть соединение");
        ConfigureToolbarButton(close);
        close.Dock = DockStyle.Fill;
        close.Margin = new Padding(0, 0, 8, 0);
        _connectionCloseButton = close;
        Tip(close, "Принудительно закрывает ТОЛЬКО выделенное соединение через API Mihomo. При необходимости приложение подключится заново.");
        close.Click += async (_, _) => await CloseSelectedConnection();
        actionBar.Controls.Add(close, 0, 0);

        var closeAll = Btn("Закрыть все");
        ConfigureToolbarButton(closeAll);
        closeAll.Dock = DockStyle.Fill;
        closeAll.Margin = new Padding(0, 0, 8, 0);
        _connectionCloseAllButton = closeAll;
        Tip(closeAll, "Закрывает ВСЕ активные соединения Mihomo одним запросом после подтверждения. Приложения могут сразу переподключиться.");
        closeAll.Click += async (_, _) => await CloseAllConnections();
        actionBar.Controls.Add(closeAll, 1, 0);

        _connectionsSearch.Dock = DockStyle.Fill;
        _connectionsSearch.AutoSize = false;
        _connectionsSearch.Margin = new Padding(0, 0, 8, 0);
        _connectionsSearch.BackColor = Color.FromArgb(20, 33, 53);
        _connectionsSearch.ForeColor = Color.FromArgb(235, 239, 245);
        _connectionsSearch.PlaceholderText = "Поиск процесса / адреса…";
        _connectionsSearch.AccessibleName = "Поиск активных соединений";
        _connectionsSearch.TextChanged += (_, _) =>
        {
            // A filter must update immediately; the regular 2.4s refresh
            // throttle still limits polling and protects the WinForms STA.
            _lastConnectionsRefreshUtc = DateTime.MinValue;
            RefreshConnections(_snap);
        };
        _connectionsSearch.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                _connectionsSearch.Clear();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        };
        DarkNativeTheme.Apply(_connectionsSearch);
        actionBar.Controls.Add(_connectionsSearch, 2, 0);
        Tip(_connectionsSearch, "Поиск по процессу, адресу, правилу, сети или цепочке из всего снимка Mihomo. Escape очищает фильтр.");

        _connectionsCount.Dock = DockStyle.Fill;
        _connectionsCount.AutoSize = false;
        _connectionsCount.AutoEllipsis = true;
        _connectionsCount.TextAlign = ContentAlignment.MiddleRight;
        _connectionsCount.ForeColor = Muted;
        _connectionsCount.Margin = new Padding(0);
        _connectionsCount.Text = "Ожидание…";
        actionBar.Controls.Add(_connectionsCount, 3, 0);
        root.Controls.Add(actionBar, 0, 2);

        SetupGrid(_connections);
        _connections.VirtualMode = true;
        _connections.CellValueNeeded += (_, e) =>
        {
            if ((uint)e.RowIndex >= (uint)_visibleConnections.Length) return;
            var c = _visibleConnections[e.RowIndex];
            e.Value = e.ColumnIndex switch
            {
                0 => c.Process,
                1 => c.Destination,
                2 => c.Network,
                3 => c.Rule + (string.IsNullOrWhiteSpace(c.RulePayload) ? "" : " " + c.RulePayload),
                4 => c.Chain,
                5 => Bytes(c.Download),
                6 => Bytes(c.Upload),
                7 => c.MissingUtc == default
                    ? ConnectionDisplay.Age(c.Start, DateTime.UtcNow)
                    : "≈ " + ConnectionDisplay.Age(c.Start, c.LastSeenUtc),
                _ => null
            };
        };
        _connections.Dock = DockStyle.Fill;
        foreach (var c in new[] { "Процесс", "Назначение", "Сеть", "Правило", "Цепочка", "Получено", "Отправлено", "Возраст" })
            _connections.Columns.Add(c, c);
        var connectionHelp = new[]
        {
            "Исполняемый процесс", "Удалённый адрес или домен", "Протокол сети",
            "Сработавшее правило Clash", "Реальная цепочка прокси",
            "Объём полученного трафика", "Объём отправленного трафика",
            "Время с открытия соединения"
        };
        for (var i = 0; i < connectionHelp.Length; i++)
            _connections.Columns[i].ToolTipText = connectionHelp[i];
        _connections.AccessibleName = "Активные соединения Mihomo";
        _connections.SelectionChanged += (_, _) => UpdateConnectionActionState();
        _connections.CellMouseEnter += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || (uint)e.RowIndex >= (uint)_visibleConnections.Length) return;
            var c = _visibleConnections[e.RowIndex];
            ScheduleGridTip(_connections, e.RowIndex, e.ColumnIndex,
                $"Процесс: {c.Process} | Назначение: {c.Destination}" + Environment.NewLine +
                $"Правило: {c.Rule} {c.RulePayload} | Сеть: {c.Network} | Цепочка: {c.Chain}" + Environment.NewLine +
                $"Получено: {Bytes(c.Download)} | Отправлено: {Bytes(c.Upload)} | " +
                (c.MissingUtc == default ? $"Возраст: {ConnectionDisplay.Age(c.Start, DateTime.UtcNow)}" :
                    $"Длительность ≈ {ConnectionDisplay.Age(c.Start, c.LastSeenUtc)}. Последнее наблюдение {c.LastSeenUtc.ToLocalTime():HH:mm:ss}, отсутствие замечено {c.MissingUtc.ToLocalTime():HH:mm:ss}."));
        };

        var menu = new ContextMenuStrip();
        DarkMenu.Apply(menu);
        var closeMenu = new ToolStripMenuItem("Закрыть выбранное соединение") { ToolTipText = "Закрывает только выбранное соединение; приложение сможет переподключиться автоматически." };
        _connectionCloseMenuItem = closeMenu;
        closeMenu.Click += async (_, _) => await CloseSelectedConnection();
        menu.Items.Add(closeMenu);
        var closeAllMenu = new ToolStripMenuItem("Закрыть все активные соединения")
        { ToolTipText = "С подтверждением закрывает все текущие соединения Mihomo." };
        closeAllMenu.Click += async (_, _) => await CloseAllConnections();
        _connectionCloseAllMenuItem = closeAllMenu;
        menu.Items.Add(closeAllMenu);
        _connections.ContextMenuStrip = menu;
        UpdateConnectionActionState();

        root.Controls.Add(WrapGrid(_connections), 0, 3);
    }

    private void SelectConnectionView(bool closed)
    {
        if (_showClosedConnections == closed) return;
        _showClosedConnections = closed;
        _connections.Columns[7].HeaderText = closed ? "Длилось ≈" : "Возраст";
        _connections.Columns[7].ToolTipText = closed ? "До последнего наблюдения. Точное время отключения неизвестно." : "Время с открытия соединения";
        _connections.ClearSelection();
        UpdateConnectionTabs();
        _lastConnectionsRefreshUtc = DateTime.MinValue;
        RefreshConnections(_snap);
    }

    private void UpdateConnectionTabs()
    {
        if (_connectionsActiveTab is { IsDisposed: false } active)
            active.BackColor = !_showClosedConnections ? DarkUiPalette.Selected : DarkUiPalette.Surface2;
        if (_connectionsClosedTab is { IsDisposed: false } closed)
            closed.BackColor = _showClosedConnections ? DarkUiPalette.Selected : DarkUiPalette.Surface2;
    }

    // A poll can fail while a long latency scan is still building the next UI snapshot.
    private bool CanUseConnections(EngineSnapshot state) =>
        state.ConnectionsFresh && state.ConnectionsEpoch == _engine.ConnectionEpoch;

    private void UpdateConnectionActionState()
    {
        var index = _connections.SelectedRows.Count == 1
            ? _connections.SelectedRows[0].Index : -1;
        var enabled = !_connectionCloseBusy && !_connectionsRebinding && !_showClosedConnections &&
            !IsDisposed && !Disposing && CanUseConnections(_snap) &&
            ConnectionDisplay.SelectedId(_visibleConnections, index) is not null;
        if (_connectionCloseButton is { IsDisposed: false } button)
            button.Enabled = enabled;
        if (_connectionCloseMenuItem is { IsDisposed: false } item)
            item.Enabled = enabled;
        var allEnabled = !_connectionCloseBusy && !_showClosedConnections &&
            !IsDisposed && !Disposing && CanUseConnections(_snap) && _snap.Connections.Count > 0;
        if (_connectionCloseAllButton is { IsDisposed: false } all)
            all.Enabled = allEnabled;
        if (_connectionCloseAllMenuItem is { IsDisposed: false } allMenu)
            allMenu.Enabled = allEnabled;
    }

    private void BuildHistory()
    {
        var p = Page("history");
        // At 880x580 the chart collapsed into a ~25px strip because the
        // heading, summary and footnote consumed all remaining height.
        // Scroll the *page* and keep a usable chart canvas instead.
        p.AutoScroll = true;
        DarkNativeTheme.Apply(p);
        var root = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 1, RowCount = 3, BackColor = Bg };
        root.Height = LogicalToDeviceUnits(620);
        p.Resize += (_, _) =>
        {
            var desired = Math.Max(LogicalToDeviceUnits(620), p.ClientSize.Height - LogicalToDeviceUnits(2));
            if (root.Height != desired) root.Height = desired;
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 84));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        p.Controls.Add(root);

        var intro = PageIntro(
            "История качества",
            "Выберите ноду и период. Кнопка «Архив» откроет список нод всех групп, в том числе неактивных.");
        root.Controls.Add(intro, 0, 0);

        var top = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Surface,
            Padding = new Padding(10, 7, 10, 7),
            WrapContents = false
        };
        root.Controls.Add(top, 0, 1);

        var nodeLabel = FieldLabel("Нода");
        nodeLabel.Margin = new Padding(2, 8, 8, 0);
        top.Controls.Add(nodeLabel);
        ConfigureOptionCombo(_historyNode, 245);
        _historyNode.DropDownWidth = 540;
        _historyNode.Margin = new Padding(0, 1, 14, 1);
        top.Controls.Add(_historyNode);
        Tip(_historyNode, "Выбери ноду, для которой нужно посмотреть накопленную историю качества.");
        var periodLabel = FieldLabel("Период");
        periodLabel.Margin = new Padding(2, 8, 8, 0);
        top.Controls.Add(periodLabel);
        ConfigureOptionCombo(_historyRange, 120);
        _historyRange.Margin = new Padding(0, 1, 6, 1);
        _historyRange.Items.AddRange(new object[] { "5 минут", "1 час", "6 часов", "24 часа", "7 дней", "30 дней" });
        _historyRange.SelectedIndex = 3;
        top.Controls.Add(_historyRange);
        Tip(_historyRange, "Период истории, который будет показан на графике и использован для средних значений.");
        _historyNode.SelectedIndexChanged += (_, _) =>
        {
            if (!_updatingHistoryNodeList) RefreshCharts();
        };
        _historyRange.SelectedIndexChanged += (_, _) => RefreshCharts();
        var archive = Btn("Архив");
        ConfigureToolbarButton(archive);
        archive.Width = 105;
        top.Controls.Add(archive);
        Tip(archive, "Показать ноды всех групп, включая ранее использованные. Повторное нажатие вернёт текущую группу.");
        archive.Click += async (_, _) =>
        {
            if (_archiveTargets != null)
            {
                _archiveTargets = null;
                archive.Text = "Архив";
                RefreshHistoryNodeList(_snap);
                return;
            }
            if (_archiveCancellation != null) return;
            using var cancel = new CancellationTokenSource();
            _archiveCancellation = cancel;
            archive.Enabled = false;
            archive.Text = "Загрузка…";
            try
            {
                var targets = await Task.Run(() =>
                {
                    using var reader = SqliteStore.OpenHistoryReader(cancel.Token);
                    return ChartHistoryQuery.ArchiveTargets(reader);
                }, cancel.Token);
                if (cancel.IsCancellationRequested || IsDisposed || Disposing || _currentPage != "history") return;
                _archiveTargets = targets;
                RefreshHistoryNodeList(_snap);
                if (targets.Length == 0) _historyPurpose.Text = "В архиве пока нет записей.";
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            catch (Exception ex)
            {
                _log.Warn("UI-CHART", "Archive catalogue: " + ex.Message);
                if (!IsDisposed && !Disposing) _historyPurpose.Text = "Не удалось прочитать архив. Повторите позже.";
            }
            finally
            {
                _archiveCancellation = null;
                if (!archive.IsDisposed)
                {
                    archive.Text = _archiveTargets == null ? "Архив" : "К группе";
                    archive.Enabled = true;
                }
            }
        };

        var content = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(0, 10, 0, 0),
            Margin = Padding.Empty
        };
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 90));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));
        root.Controls.Add(content, 0, 2);

        var summaries = new TableLayoutPanel { Name = "history-summary", Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1, Margin = new Padding(0, 0, 0, 8) };
        ConfigureEqualCardColumns(summaries, 3, 10);
        content.Controls.Add(summaries, 0, 0);
        AddHistorySummary(summaries, 0, _historyLatencySummary, "Средняя задержка", "Среднее по всем снимкам задержки выбранной ноды в этой группе.");
        AddHistorySummary(summaries, 1, _historySpeedSummary, "Средняя скорость", "Среднее только по надёжным замерам. Приблизительные результаты показаны отдельно.");
        AddHistorySummary(summaries, 2, _historyScoreSummary, "Средняя оценка", "Среднее по всем снимкам оценки в выбранном периоде.");

        var tabs = CreateDarkTabs();
        content.Controls.Add(tabs, 0, 1);

        _latChartClone = new TimeSeriesPanel { Caption = "История задержки", Unit = " ms", LineColor = Color.FromArgb(85, 169, 255), Dock = DockStyle.Fill };
        _speedChartClone = new TimeSeriesPanel { Caption = "История реальной скорости", Unit = " Mbps", LineColor = Color.FromArgb(76, 203, 118), Dock = DockStyle.Fill };
        _scoreChartClone = new TimeSeriesPanel { Caption = "История итоговой оценки", Unit = "", LineColor = Color.FromArgb(161, 112, 221), Dock = DockStyle.Fill };
        tabs.AddTab("Задержка", _latChartClone);
        tabs.AddTab("Скорость", _speedChartClone);
        tabs.AddTab("Оценка", _scoreChartClone);
        tabs.AddTab("Снимки", _archiveChart);
        Tip(tabs.TabButtons.Last(), "Архив снимков скорости из прежних версий. Они могли повторяться и в среднее по тестам не входят.");
        foreach (var chart in new[] { _latChart, _speedChart, _latChartClone, _speedChartClone, _scoreChartClone, _archiveChart })
            chart.MouseMove += (_, e) => SetTipIfChanged(chart, chart.HintAt(e.Location));

        _historyPurpose.Dock = DockStyle.Fill;
        _historyPurpose.AutoSize = false;
        _historyPurpose.ForeColor = Muted;
        _historyPurpose.TextAlign = ContentAlignment.MiddleLeft;
        _historyPurpose.Text = HistoryLegend;
        _historyPurpose.AutoEllipsis = true;
        content.Controls.Add(_historyPurpose, 0, 2);

        Tip(tabs, "Вкладка «Снимки» содержит архив прежних значений скорости. В среднее они не входят.");
    }

    private void BuildDiagnostics()
    {
        var p = Page("diag");
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Bg };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 84));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        p.Controls.Add(root);

        var intro = PageIntro(
            "Диагностика",
            "«Проверить всё» проверяет Watchdog и Mihomo. Для проблем с отдельными сайтами откройте «DNS и доступ к сервисам».");
        root.Controls.Add(intro, 0, 0);

        var actionSurface = new SurfaceCardPanel
        {
            Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 3), Padding = new Padding(4),
            BackColor = Color.FromArgb(15, 29, 48)
        };
        var actions = new FlowLayoutPanel
        {
            Name = "diagnostics-toolbar",
            Dock = DockStyle.Fill,
            BackColor = actionSurface.BackColor,
            Margin = new Padding(0),
            Padding = new Padding(4),
            WrapContents = true,
            AutoScroll = false
        };
        actionSurface.Controls.Add(actions);
        root.Controls.Add(actionSurface, 0, 1);

        var run = Btn("Проверить всё");
        ConfigureToolbarButton(run);
        _diagnosticsRunButton = run;
        run.BackColor = Accent;
        run.Click += async (_, _) =>
        {
            if (_diagnosticsCancellation is { } running)
            {
                running.Cancel();
                run.Enabled = false;
                _diagnosticsSummary.Text = "Останавливаю проверку…";
                return;
            }
            await RunDiagnostics();
        };
        actions.Controls.Add(run);
        Tip(run, DiagnosticStartTip);

        var copy = Btn("Поделиться диагностикой…");
        ConfigureToolbarButton(copy);
        Tip(copy, "Открывает краткий отчёт для просмотра перед копированием.");
        copy.Click += (_, _) => CopyDiagnosticReport();
        actions.Controls.Add(copy);

        var more = Btn("Дополнительно ▾");
        ConfigureToolbarButton(more);
        var moreMenu = new ContextMenuStrip();
        DarkMenu.Apply(moreMenu);
        var connectionActions = new ToolStripMenuItem("Подключение и ноды")
            { ToolTipText = "Обновление и проверка источников нод." };
        var dnsActions = new ToolStripMenuItem("DNS и маршрут")
            { ToolTipText = "Команды для выбора маршрута Gemini и очистки DNS-кэша Mihomo." };
        var maintenanceActions = new ToolStripMenuItem("Обслуживание программы")
            { ToolTipText = "Папка данных Watchdog и ручное обновление из ZIP." };
        moreMenu.Items.AddRange([connectionActions, dnsActions, maintenanceActions]);

        var providers = new ToolStripMenuItem("Обновить источники нод и проверить доступность") { ToolTipText = "Просит Mihomo обновить источники нод и проверить их доступность." };
        _providerUpdateMenuItem = providers;
        providers.Click += async (_, _) => await UpdateProviders();
        connectionActions.DropDownItems.Add(providers);

        // Gemini is an independent routing group. Changing "Все остальное"
        // cannot affect it. Offer an explicit reversible override instead.
        var geminiRouteMenu = new ToolStripMenuItem("Маршрут Gemini (только вручную)…");
        var geminiDirect = new ToolStripMenuItem("Без VPN (напрямую)")
            { ToolTipText = "После подтверждения направляет трафик Gemini напрямую." };
        var geminiRelay = new ToolStripMenuItem("Через Relay VPN (резерв)")
            { ToolTipText = "После подтверждения направляет трафик Gemini через Relay-сервера." };
        geminiDirect.Click += async (_, _) => await RunUiActionSafelyAsync(
            "Gemini DIRECT", () => SetGeminiRouteFromUiAsync("🔓 Без VPN"));
        geminiRelay.Click += async (_, _) => await RunUiActionSafelyAsync(
            "Gemini Relay", () => SetGeminiRouteFromUiAsync("Relay-сервера"));
        geminiRouteMenu.DropDownItems.Add(geminiDirect);
        geminiRouteMenu.DropDownItems.Add(geminiRelay);


        dnsActions.DropDownItems.Add(geminiRouteMenu);

        var clearDns = new ToolStripMenuItem("Очистить DNS-кэш Mihomo…")
        {
            ToolTipText = "Только DNS-кэш Mihomo. Не меняет DNS-провайдера, маршруты, системный DNS или Fake-IP."
        };
        clearDns.Click += async (_, _) => await RunUiActionSafelyAsync("Manual DNS cache flush", async () =>
        {
            if (!User32Api.IsCurrentProcessForeground()) return;
            if (WatchdogDialog.Show(this,
                "Очистить только DNS-кэш Mihomo? Это заставит новые запросы получить свежие DNS-ответы.\n" +
                "Системный DNS и настройки провайдера останутся без изменений.",
                "Очистка DNS-кэша", MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) != DialogResult.Yes) return;
            await _engine.Api.FlushDnsCacheAsync(CancellationToken.None);
            _log.Info("DNS-CACHE", "Mihomo DNS cache flushed after explicit user confirmation.");
            if (CanShowPassiveDialog())
                WatchdogDialog.Show(this, "DNS-кэш Mihomo очищен. При необходимости переоткрой Gemini во вкладке браузера.",
                    "Очистка DNS-кэша", MessageBoxButtons.OK, MessageBoxIcon.Information);
        });
        dnsActions.DropDownItems.Add(new ToolStripSeparator());
        dnsActions.DropDownItems.Add(clearDns);

        var folder = new ToolStripMenuItem("Открыть папку данных") { ToolTipText = "Открывает рабочую папку Watchdog с конфигом, историей и логами." };
        folder.Click += (_, _) => Process.Start(new ProcessStartInfo("explorer.exe", Paths.Root) { UseShellExecute = true });
        maintenanceActions.DropDownItems.Add(folder);

        maintenanceActions.DropDownItems.Add(new ToolStripSeparator());

        var updater = new ToolStripMenuItem("Обновить программу из ZIP") { ToolTipText = "Запускает встроенный безопасный updater для локального ZIP-пакета." };
        updater.Click += (_, _) => RunInstalledTool("UPDATE_FROM_PACKAGE.cmd");
        maintenanceActions.DropDownItems.Add(updater);

        more.ContextMenuStrip = moreMenu;
        more.Click += (_, _) => moreMenu.Show(more, new Point(0, more.Height));
        actions.Controls.Add(more);
        var servicesButton = Btn("DNS и доступ к сервисам");
        ConfigureToolbarButton(servicesButton);
        servicesButton.BackColor = DarkUiPalette.ServiceSurface;
        servicesButton.ForeColor = DarkUiPalette.ServiceText;
        servicesButton.FlatAppearance.BorderColor = DarkUiPalette.ServiceBorder;
        servicesButton.FlatAppearance.MouseOverBackColor = DarkUiPalette.ServiceHover;
        servicesButton.Click += (_, _) => { using var dialog = new DnsCenterForm(_engine, _log); dialog.ShowDialog(this); };
        Tip(servicesButton, "Проверка действующего маршрута, DNS и HTTPS для Gemini, Copilot, YouTube и Discord.");
        actions.Controls.Add(servicesButton);
        Tip(more, "Дополнительные проверки соединения и DNS, а также обслуживание программы.");

        var tabs = CreateDarkTabs();
        var systemTab = new Panel { BackColor = Bg, Padding = new Padding(6) };
        var proxyTab = new Panel { BackColor = Bg, Padding = new Padding(6) };
        _diagnosticsTabs = tabs;
        tabs.AddTab("Проверка системы", systemTab);
        tabs.AddTab("Прокси Smart-группы", proxyTab);
        tabs.SelectionChanged += (_, _) => { if (_currentPage == "diag") QueuePageRefresh(); };
        root.Controls.Add(tabs, 0, 2);

        SetupGrid(_diagnostics);
        _diagnostics.Dock = DockStyle.Fill;
        _diagnostics.ScrollBars = ScrollBars.Vertical;
        _diagnostics.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCellsExceptHeaders;
        _diagnostics.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        _diagnostics.Columns.Add("Статус", "Статус");
        _diagnostics.Columns.Add("Проверка", "Проверка");
        _diagnostics.Columns.Add("Подробности", "Подробности");
        _diagnostics.Columns[0].AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
        _diagnostics.Columns[0].Width = 72;
        _diagnostics.Columns[1].AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
        _diagnostics.Columns[1].Width = 220;
        _diagnostics.Columns[2].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        var systemLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty, BackColor = Bg };
        systemLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        systemLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _diagnosticsSummary.Dock = DockStyle.Fill;
        _diagnosticsSummary.Margin = new Padding(0, 0, 0, 6);
        _diagnosticsSummary.Padding = new Padding(10, 0, 10, 0);
        _diagnosticsSummary.BackColor = Surface;
        _diagnosticsSummary.ForeColor = Muted;
        _diagnosticsSummary.TextAlign = ContentAlignment.MiddleLeft;
        _diagnosticsSummary.AutoEllipsis = true;
        _diagnosticsSummary.Text = "Проверка ещё не запускалась.";
        _diagnosticsSummary.AccessibleName = "Сводка диагностики";
        systemLayout.Controls.Add(_diagnosticsSummary, 0, 0);
        systemLayout.Controls.Add(WrapGrid(_diagnostics), 0, 1);
        systemTab.Controls.Add(systemLayout);

        SetupGrid(_diagNodes);
        _diagNodes.Dock = DockStyle.Fill;
        _diagNodes.ScrollBars = ScrollBars.Vertical;
        foreach (var c in new[] { "Нода", "Статус", "Ping", "Скорость", "Надёжность", "Оценка", "Ошибки", "Карантин" })
            _diagNodes.Columns.Add(c, c);
        _diagNodes.Columns[0].FillWeight = 210;
        _diagNodes.Columns[1].FillWeight = 75;
        _diagNodes.Columns[2].FillWeight = 65;
        _diagNodes.Columns[3].FillWeight = 85;
        _diagNodes.Columns[4].FillWeight = 85;
        _diagNodes.Columns[5].FillWeight = 70;
        _diagNodes.Columns[6].FillWeight = 60;
        _diagNodes.Columns[7].FillWeight = 85;
        proxyTab.Controls.Add(WrapGrid(_diagNodes));

        Tip(_diagNodes,
            "Эта таблица — быстрый практичный обзор всех прокси выбранной Smart-группы. " +
            "Синяя строка — текущая нода; красная — недоступна; оранжевая — временно в карантине.");
    }

    private void BuildSettings()
    {
        var p = Page("settings");
        // Settings begin with tabs and filters, without a redundant banner.
        // Actions remain reachable in the bottom row of the scrollable workspace.
        var scrollHost = new BufferedUiPanel { Dock = DockStyle.Fill, BackColor = Bg, AutoScroll = true };
        _settingsScrollHost = scrollHost;
        DarkNativeTheme.Apply(scrollHost);
        p.Controls.Add(scrollHost);
        var root = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 1, RowCount = 3, BackColor = Bg };
        _settingsLayout = root;
        scrollHost.Controls.Add(root);
        scrollHost.Resize += (_, _) => UpdateSettingsScrollableHeight();
        UpdateSettingsScrollableHeight();
        // Keep the editable grid accessible even in a 880x580 window. The
        // concise actions below fit one toolbar row; details stay in tooltips.
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, LogicalToDeviceUnits(56)));

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(15, 29, 48),
            Name = "settings-actions", Margin = new Padding(0),
            Padding = new Padding(8),
            WrapContents = true,
            // A native FlowLayoutPanel scrollbar was drawn bright white even under
            // DarkMode_Explorer. Two reserved toolbar rows fit the controls without it.
            AutoScroll = false
        };
        root.Controls.Add(actions, 0, 2);

        var save = Btn("Сохранить");
        _saveSettings = save;
        Tip(save, "Показывает список правок. После подтверждения сохраняет их вместе с актуальным профилем и закреплением ноды.");
        save.Click += async (_, _) => await SaveSettingsDraftAsync();
        actions.Controls.Add(save);

        var discard = Btn("Отменить");
        _discardSettings = discard;
        Tip(discard, "Отменяет все несохранённые правки. Смена профиля и автозапуск применяются отдельно.");
        discard.Click += (_, _) =>
        {
            _settingsSummary.CancelEdit();
            _settingsAll.CancelEdit();
            _settingsDraft.Clear();
            RefreshSettingsEditors();
        };
        actions.Controls.Add(discard);

        var editSelected = Btn("Изменить");
        Tip(editSelected, "В «Быстрых настройках» редактируй значение одним кликом. Для остальных параметров выбери строку и нажми «Изменить».");
        editSelected.Click += (_, _) =>
        {
            var simple = _settingsTabs is null || _settingsTabs.SelectedIndex == 0;
            var grid = simple ? _settingsSummary : _settingsAll;
            if (grid.CurrentCell is null) return;
            var rowIndex = grid.CurrentCell.RowIndex;
            var valueIndex = simple ? 1 : 2;
            if (rowIndex < 0 || rowIndex >= grid.Rows.Count) return;
            var propertyNameAtClick = grid.Rows[rowIndex].Tag as string;
            var tabAtClick = _settingsTabs?.SelectedIndex ?? 0;
            if (string.IsNullOrWhiteSpace(propertyNameAtClick)) return;
            try
            {
                grid.BeginInvoke((Action)(() =>
                {
                    // The user may filter rows or switch tabs before this
                    // deferred callback runs. Never edit a different property.
                    if (grid.IsDisposed || IsDisposed || Disposing ||
                        _currentPage != "settings" ||
                        _settingsTabs?.SelectedIndex != tabAtClick ||
                        rowIndex >= grid.Rows.Count ||
                        !string.Equals(grid.Rows[rowIndex].Tag as string,
                            propertyNameAtClick, StringComparison.Ordinal)) return;
                    try
                    {
                        if (simple || grid.Rows[rowIndex].Cells[valueIndex] is DataGridViewComboBoxCell) BeginInlineSettingEdit(grid, rowIndex, valueIndex);
                        else OpenSettingEditor(grid, rowIndex, valueIndex, valueIndex);
                    }
                    catch (Exception ex)
                    {
                        // BeginInvoke runs after the button handler returns. Without
                        // this guard an editor exception reaches ThreadException and
                        // the production app exits with code 11.
                        _log.Error("SETTINGS-UI", "Editor action failed: " + ex);
                        if (Visible && !IsDisposed)
                            WatchdogDialog.Show(this, "Не удалось открыть редактор. Подробности записаны в журнал.",
                                "Настройки", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }));
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                _log.Warn("SETTINGS-UI", "Cannot open editor: " + ex.Message);
            }
        };
        actions.Controls.Add(editSelected);

        var open = Btn("config.json");
        Tip(open, "Открывает полный config.json в Блокноте. Обычно это не требуется: все доступные свойства есть во вкладке «Все настройки».");
        open.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo("notepad.exe", Paths.Config) { UseShellExecute = true }); }
            catch (Exception ex)
            {
                _log.Error("SETTINGS-UI", "Open config: " + ex);
                WatchdogDialog.Show(this, "Не удалось открыть config.json: " + ex.Message,
                    "Настройки", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        actions.Controls.Add(open);

        _settingsState.AutoSize = true;
        _settingsState.MaximumSize = new Size(LogicalToDeviceUnits(390), 0);
        _settingsState.Margin = new Padding(10, 7, 0, 0);
        actions.Controls.Add(_settingsState);
        UpdateSettingsState();

        var tabs = CreateDarkTabs();
        _settingsTabs = tabs;
        var simple = new Panel { BackColor = Bg, Padding = new Padding(8) };
        var all = new Panel { BackColor = Bg, Padding = new Padding(8) };
        tabs.AddTab("Быстрые настройки", simple);
        tabs.AddTab("Все настройки", all);
        tabs.SelectionChanged += (_, _) => RefreshSettingCount();
        // Search and category apply only to the rendered settings table.
        // Source properties, their values and the editor stay unchanged.
        var settingsWorkspace = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 1, BackColor = Bg
        };
        settingsWorkspace.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var filters = new TableLayoutPanel
        {
            Name = "settings-toolbar",
            Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1,
            BackColor = Surface, Margin = new Padding(0), Padding = new Padding(8, 6, 8, 6)
        };
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LogicalToDeviceUnits(200)));
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LogicalToDeviceUnits(145)));
        _settingsSearch.Dock = DockStyle.Fill;
        _settingsSearch.AutoSize = false;
        _settingsSearch.Margin = new Padding(0, 1, 8, 1);
        _settingsSearch.BackColor = Color.FromArgb(20, 33, 53);
        _settingsSearch.ForeColor = Color.FromArgb(235, 239, 245);
        _settingsSearch.PlaceholderText = "Поиск параметра…";
        _settingsSearch.AccessibleName = "Поиск настроек по названию и описанию";
        _settingsSearch.TextChanged += (_, _) =>
        {
            _settingsFilterTimer.Stop();
            _settingsFilterTimer.Start();
        };
        _settingsSearch.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape) { _settingsSearch.Clear(); e.Handled = true; }
            if (e.KeyCode == Keys.Enter)
            {
                _settingsFilterTimer.Stop();
                RefreshSettingsEditors();
                if (_offerAllSettings) ShowAllSettingMatches();
                e.SuppressKeyPress = e.Handled = true;
            }
        };
        DarkNativeTheme.Apply(_settingsSearch);
        filters.Controls.Add(_settingsSearch, 0, 0);
        // Reuse the owner-drawn native dark ComboBox. A plain FlatStyle
        // dropdown would reintroduce the bright legacy Windows popup.
        ConfigureOptionCombo(_settingsCategory, 170);
        _settingsCategory.Dock = DockStyle.Fill;
        _settingsCategory.Margin = new Padding(0, 1, 8, 1);
        _settingsCategory.AccessibleName = "Фильтр раздела технических настроек";
        _settingsCategory.Items.Add("Все разделы");
        foreach (var category in TypeDescriptor.GetProperties(_engine.Config)
                     .Cast<PropertyDescriptor>()
                     .Where(pd => pd.IsBrowsable && !pd.IsReadOnly &&
                         pd.Name is not ("ShowSwitchNotifications" or "ShowProviderNotifications" or "EnableTrueGlobalModeButton"))
                     .Select(pd => pd.Category).Distinct()
                     .OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase))
            _settingsCategory.Items.Add(category);
        _settingsCategory.SelectedIndex = 0;
        _settingsCategory.SelectedIndexChanged += (_, _) =>
        {
            _settingsFilterTimer.Stop();
            RefreshSettingsEditors();
        };
        DarkNativeTheme.Apply(_settingsCategory);
        filters.Controls.Add(_settingsCategory, 1, 0);
        _settingsFilterCount.Dock = DockStyle.Fill;
        _settingsFilterCount.ForeColor = Muted;
        _settingsFilterCount.TextAlign = ContentAlignment.MiddleRight;
        _settingsFilterCount.AutoEllipsis = true;
        _settingsFilterCount.Margin = new Padding(0);
        _settingsFilterCount.Click += (_, _) => ShowAllSettingMatches();
        filters.Controls.Add(_settingsFilterCount, 2, 0);
        _autostartState.ForeColor = Muted;
        var startupRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1,
            Margin = Padding.Empty, Padding = new Padding(8, 0, 8, 0)
        };
        startupRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        startupRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        startupRow.Controls.Add(_autostart, 0, 0);
        startupRow.Controls.Add(_autostartState, 1, 0);
        var settingsToolbar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Surface, Margin = Padding.Empty
        };
        settingsToolbar.RowStyles.Add(new RowStyle(SizeType.Absolute, LogicalToDeviceUnits(44)));
        settingsToolbar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        settingsToolbar.Controls.Add(filters, 0, 0);
        settingsToolbar.Controls.Add(startupRow, 0, 1);
        Tip(_autostart, "Применяется сразу. При следующем входе в Windows Watchdog запустится в трее.");
        _autostart.Click += async (_, _) => await RefreshAutostartAsync(_autostart.Checked);
        Tip(_settingsCategory, "Фильтр применяется к вкладке «Все настройки»; в быстрых настройках поиск работает по всем полям.");
        Tip(_settingsSearch, "Поиск по названию, категории, техническому имени и описанию. Escape очищает поиск.");
        // Tabs are the first visible section. Shared search/filter tools are
        // placed below the tab strip, not above it or inside a loose hero box.
        tabs.SetToolbar(settingsToolbar, LogicalToDeviceUnits(72));
        settingsWorkspace.Controls.Add(tabs, 0, 0);
        root.Controls.Add(settingsWorkspace, 0, 1);
        Tip(tabs, "Списки значений в обеих вкладках открываются одним кликом. Для сложных значений используйте «Изменить».");

        ConfigureSettingsGrid(_settingsSummary, simpleMode: true);
        simple.Controls.Add(WrapGrid(_settingsSummary));
        Tip(_settingsSummary,
            "Введите значение и нажмите Enter, чтобы добавить в черновик. Escape отменяет ввод. Смена профиля сохраняется сразу.");

        ConfigureSettingsGrid(_settingsAll, simpleMode: false);
        all.Controls.Add(WrapGrid(_settingsAll));
        Tip(_settingsAll,
            "Нажмите на значение со стрелкой, чтобы выбрать из списка. Остальные значения: Enter, F2 или «Изменить». " +
            "Секрет API скрыт и не редактируется в таблице.");

        foreach (var button in actions.Controls.OfType<Button>()) ConfigureToolbarButton(button);
        RefreshSettingsEditors();
    }

    private async Task RefreshAutostartAsync(bool? requested = null)
    {
        if (_autostartBusy || !Paths.IsDefaultRoot || IsDisposed || Disposing) return;
        _autostartBusy = true;
        _autostart.Enabled = false;
        _autostartState.Text = requested.HasValue ? "Сохраняю…" : "Проверяю задачу Windows…";
        var state = AutostartState.Unavailable;
        var failed = false;
        try { state = await Task.Run(() => WatchdogAutostart.Access(requested)); }
        catch (Exception ex)
        {
            failed = true;
            _log.Warn("AUTOSTART", ex.Message);
            if (requested.HasValue)
            {
                try { state = await Task.Run(() => WatchdogAutostart.Access()); }
                catch (Exception readError) { _log.Warn("AUTOSTART", readError.Message); }
            }
        }
        finally { _autostartBusy = false; }
        if (IsDisposed || Disposing) return;
        _autostart.Checked = state == AutostartState.Enabled;
        _autostart.Enabled = state is AutostartState.Enabled or AutostartState.Disabled;
        _autostartState.Text = failed && requested.HasValue ? "Изменение не подтверждено" : state switch
        {
            AutostartState.Enabled => "Включён в Windows",
            AutostartState.Disabled => "Выключен в Windows",
            AutostartState.Missing => "Задача автозапуска отсутствует",
            _ => "Задача автозапуска недоступна"
        };
    }

    private void BuildLogs()
    {
        var p = Page("logs");
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = Bg };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        p.Controls.Add(root);

        var intro = PageIntro(
            "Технический журнал",
            "Поиск по тексту и типу события. В архиве доступны текущий журнал и до четырёх предыдущих файлов.");
        root.Controls.Add(intro, 0, 0);

        var tools = new OutlinedUiField
        {
            Name = "journal-toolbar",
            Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1,
            BackColor = Surface, Margin = new Padding(0), Padding = new Padding(8, 6, 8, 6)
        };
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LogicalToDeviceUnits(198)));
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LogicalToDeviceUnits(90)));
        _logSearch.Dock = DockStyle.Fill;
        _logSearch.AutoSize = false;
        _logSearch.Margin = new Padding(0, 1, 8, 1);
        _logSearch.BackColor = Color.FromArgb(20, 33, 53);
        _logSearch.ForeColor = Color.FromArgb(235, 239, 245);
        _logSearch.PlaceholderText = "Событие, текст или время…";
        _logSearch.AccessibleName = "Поиск по тексту, событию или времени";
        _logSearch.TextChanged += (_, _) =>
        {
            _archiveSearch?.Cancel();
            _logFilterTimer.Stop();
            _logFilterTimer.Start();
        };
        _logSearch.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape) { _logSearch.Clear(); e.Handled = true; }
        };
        DarkNativeTheme.Apply(_logSearch);
        tools.Controls.Add(_logSearch, 0, 0);
        _logCollapseWs.Text = "Свернуть WS-повторы";
        _logCollapseWs.Appearance = Appearance.Button;
        _logCollapseWs.Dock = DockStyle.Fill;
        _logCollapseWs.TextAlign = ContentAlignment.MiddleCenter;
        _logCollapseWs.Margin = new Padding(0, 1, 8, 1);
        // Checked by default; initial paint must match CheckedChanged styling.
        _logCollapseWs.BackColor = DarkUiPalette.Hover;
        _logCollapseWs.ForeColor = Color.White;
        _logCollapseWs.Checked = true;
        _logCollapseWs.AccessibleName = "Скрывать только повторные сообщения WebSocket";
        _logCollapseWs.CheckedChanged += (_, _) =>
        {
            _logCollapseWs.BackColor = _logCollapseWs.Checked
                ? DarkUiPalette.Hover : DarkUiPalette.Surface2;
            _logFilterTimer.Stop();
            ApplyLogView();
        };
        tools.Controls.Add(_logCollapseWs, 1, 0);
        _logViewCount.Dock = DockStyle.Fill;
        _logViewCount.Font = new Font("Segoe UI", 8.5f);
        _logViewCount.ForeColor = Muted;
        _logViewCount.TextAlign = ContentAlignment.MiddleRight;
        _logViewCount.AutoEllipsis = true;
        _logViewCount.Margin = new Padding(0);
        tools.Controls.Add(_logViewCount, 2, 0);
        Tip(_logCollapseWs, "Повторные сообщения WebSocket скрываются лишь на экране. Отключи переключатель для просмотра всех строк.");
        Tip(_logSearch, "Для поиска по всему журналу выберите архив. Примеры запроса — [SWITCH], [SPEED], 12:45.");
        root.Controls.Add(tools, 0, 1);

        _logs.Dock = DockStyle.Fill;
        _logs.ReadOnly = true;
        _logs.BackColor = Color.FromArgb(14, 16, 20);
        _logs.ForeColor = Color.FromArgb(215, 220, 228);
        _logs.Font = new Font("Cascadia Mono", 9f);
        _logs.BorderStyle = BorderStyle.None;
        DarkNativeTheme.Apply(_logs);
        var logFrame = new SurfaceCardPanel { Dock = DockStyle.Fill, BackColor = _logs.BackColor,
            Margin = new Padding(0, 4, 0, 0), Padding = new Padding(6) };
        logFrame.Controls.Add(_logs);
        var scope = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 1, ColumnCount = 3,
            BackColor = Bg, Margin = Padding.Empty, Padding = new Padding(6, 3, 6, 3) };
        scope.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LogicalToDeviceUnits(178)));
        scope.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LogicalToDeviceUnits(135)));
        scope.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        ConfigureOptionCombo(_logPeriod, 170);
        ConfigureOptionCombo(_logLevel, 128);
        _logPeriod.Items.AddRange(new object[] { "Последние 300", "Весь архив", "Последние 15 мин", "Последний час", "Последние сутки", "Последние 7 дней" });
        _logLevel.Items.AddRange(new object[] { "Все уровни", "Информация", "Важное", "Ошибки" });
        _logLevel.Enabled = false;
        _logPeriod.SelectedIndex = _logLevel.SelectedIndex = 0;
        _logPeriod.SelectionChangeCommitted += (_, _) =>
        {
            _logLevel.Enabled = _logPeriod.SelectedIndex > 0;
            if (!_logLevel.Enabled) _logLevel.SelectedIndex = 0;
            ApplyLogView();
        };
        _logLevel.SelectionChangeCommitted += (_, _) => ApplyLogView();
        scope.Controls.Add(_logPeriod, 0, 0);
        scope.Controls.Add(_logLevel, 1, 0);
        scope.Controls.Add(_logRange, 2, 0);
        _logRange.ForeColor = Muted;
        Tip(_logPeriod, "Последние 300 строк ограничены 512 КиБ. Другие периоды включают доступные архивы. Время местное.");
        Tip(_logLevel, "Фильтр по уровню доступен для всех периодов поиска в архиве.");
        root.Controls.Add(scope, 0, 2);
        root.Controls.Add(logFrame, 0, 3);
        Tip(_logs, "Технический журнал Watchdog. Текст можно выделять и копировать. При ротации самая старая архивная копия заменяется.");
    }

    private Action? _selectUpdateCenter;
    private UpdateCenterForm? _updateCenter;

    internal async Task ReturnToUpdatesAsync(UpdateWindowReturn request, string token)
    {
        try
        {
            var center = _updateCenter!;
            bool opened = Visible;
            void TrackWindow(object? sender, EventArgs args) { if (Visible) opened = true; }
            VisibleChanged += TrackWindow;
            try
            {
                StartPosition = FormStartPosition.Manual;
                if (request.Position is Point point)
                {
                    Location = point;
                    Bounds = UiWindowPlacement.ClampFixedToWorkArea(Bounds, Screen.FromRectangle(Bounds).WorkingArea);
                }
                else LoadWindowState();
                ShowPage("help");
                _selectUpdateCenter!();
                void ReadReleaseOnShow(object? sender, EventArgs args)
                {
                    if (!center.Visible) return;
                    center.VisibleChanged -= ReadReleaseOnShow;
                    center.Open();
                }
                center.VisibleChanged += ReadReleaseOnShow;
                ReadReleaseOnShow(null, EventArgs.Empty);
                if (request.ShowWindow && !opened) ShowMonitor();
                if (Version.Parse(BuildInfo.Version) == request.Target)
                {
                    center.ShowOutcome("Установщик проверяет запуск Watchdog…", DarkUiPalette.Muted);
                    bool confirmed = false;
                    if (Guid.TryParseExact(token, "N", out _) &&
                        EventWaitHandle.TryOpenExisting(@"Local\ClashSmartWatchdog.Update." + token, out var signal))
                    {
                        using (signal) confirmed = await Task.Run(() => signal.WaitOne(TimeSpan.FromMinutes(5)));
                    }
                    if (IsDisposed || Disposing) return;
                    center.ShowOutcome(confirmed ? $"Обновлено с {request.From} до {request.Target}" :
                        "Установщик не подтвердил завершение. Откройте журнал.", confirmed ? Color.LightGreen : Color.SandyBrown);
                }
                else center.ShowOutcome($"Обновление до {request.Target} не завершилось. Восстановлена {BuildInfo.Version}. Откройте журнал.", Color.SandyBrown);
                _log.Info("UPDATE-RETURN", $"Target={request.Target}; installed={BuildInfo.Version}; visible={Visible}; page={_currentPage}; position={Left},{Top}; {center.OutcomeText}");
            }
            finally { VisibleChanged -= TrackWindow; }
        }
        catch (Exception ex) { _log.Warn("UPDATE", "Could not restore the update screen: " + ex.Message); }
    }

    private void BuildHelp()
    {
        var p = Page("help");
        // Keep the entire six-step guide and all glossary definitions readable
        // at the minimum supported window size. The old fixed-height grid
        // silently clipped steps 5-6 and half the glossary.
        p.AutoScroll = true;
        DarkNativeTheme.Apply(p);
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = 2,
            Height = LogicalToDeviceUnits(590),
            Padding = new Padding(10)
        };
        p.Resize += (_, _) =>
        {
            var desired = Math.Max(LogicalToDeviceUnits(590), p.ClientSize.Height - LogicalToDeviceUnits(2));
            if (root.Height != desired) root.Height = desired;
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, LogicalToDeviceUnits(150)));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        p.Controls.Add(root);
        UpdateCenterForm? updateView = null;
        updateView = new UpdateCenterForm(_engine.Config, _log, Tip, () =>
        {
            updateView!.Visible = false;
            root.Visible = true;
            p.AutoScrollPosition = Point.Empty;
        }, previousSuccessUtc: _uiPrefs.LastUpdateCheckSucceededUtc)
        { Dock = DockStyle.Top, Height = LogicalToDeviceUnits(590), Visible = false };
        updateView.CheckedSuccessfully += time =>
        {
            if (IsDisposed || Disposing) return;
            _uiPrefs.LastUpdateCheckSucceededUtc = time;
            _pagePreferenceSaveTimer.Start();
        };
        updateView.AutoCheckPreferenceSaved += () =>
            _settingsDraft.Discard(nameof(AppConfig.AutoCheckUpdates));
        p.Controls.Add(updateView);
        _updateCenter = updateView;
        p.Resize += (_, _) => updateView.Height = Math.Max(LogicalToDeviceUnits(590), p.ClientSize.Height - LogicalToDeviceUnits(2));

        RichTextBox HelpText(Control card, string name, bool inline, params (string Heading, string Body)[] entries)
        {
            string separator = inline ? " — " : "\n";
            var box = new RichTextBox
            {
                Dock = DockStyle.Fill, ReadOnly = true, BorderStyle = BorderStyle.None, DetectUrls = false,
                ScrollBars = RichTextBoxScrollBars.Vertical, BackColor = card.BackColor,
                ForeColor = DarkUiPalette.Text, Font = Font, AccessibleName = name,
                Text = string.Join("\n\n", entries.Select(entry => entry.Heading + separator + entry.Body))
            };
            using var bold = new Font(Font, FontStyle.Bold);
            int start = 0;
            foreach (var (heading, body) in entries)
            {
                box.Select(start, heading.Length);
                box.SelectionFont = bold;
                start += heading.Length + separator.Length + body.Length + 2;
            }
            box.Select(0, 0);
            box.ScrollToCaret();
            DarkNativeTheme.Apply(box);
            return box;
        }

        var quick = CardPanel();
        quick.Name = "help-summary";
        quick.Margin = new Padding(0, 0, 5, 0);
        quick.Padding = new Padding(14);
        root.Controls.Add(quick, 0, 1);
        var quickLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        quickLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        quickLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        quick.Controls.Add(quickLayout);

        var title = new Label
        {
            Text = "Шпаргалка на каждый день",
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 13f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft
        };
        quickLayout.Controls.Add(title, 0, 0);
        var text = HelpText(quick, title.Text, false,
            ("Пинг есть, скорости нет", "Проверка скорости загружает часть файла, поэтому ей нужен доступ к тестовому серверу. Нажмите «Запустить диагностику» и проверьте тестовую группу и порт."),
            ("Автовыбор на паузе", "В разделе «Прокси» проверьте, выбран ли Smart-маршрут и не закреплена ли нода вручную."),
            ("Что значит ≈", "Короткий тест дал приблизительную скорость. Наведите мышь на результат в таблице прокси, чтобы увидеть способ и время замера."),
            ("После смены DNS сайт не открывается", "Нажмите «DNS и доступ к сервисам» и проверьте, отвечает ли сайт через текущий маршрут."),
            ("Подключиться", "Выберите Smart-маршрут, например AWG3, VLESS/Xray, HY2 или WireGuard. Для обычного использования подойдёт профиль «Сбалансированный». Watchdog подберёт ноду."),
            ("Основной трафик и GLOBAL", "В режиме правил выбор «Напрямую» или «Через VPN» относится только к последнему правилу MATCH. Предыдущие правила продолжают действовать. Режим GLOBAL меняется в Clash Verge и может игнорировать обычные правила."),
            ("Понять индикаторы", "Зелёная точка у основного трафика означает, что выбор применён. Мигающая жёлтая означает, что Mihomo ещё применяет его. При зелёном статусе связь в норме. Во время проверки или стабилизации дайте Watchdog закончить."),
            ("Проверить соединение", "Если связь нестабильна, откройте «Диагностика → Проверить всё». Если не открывается конкретный сайт, проверьте доступ к сервисам."),
            ("Найти текущий DNS", $"В разделе «{DnsCenterForm.DnsChoiceTitle}» столбец «В профиле» показывает основной DNS и серверы для отдельных доменов. Дважды нажмите ячейку с правилами, чтобы увидеть список доменов."),
            ("Открыть программу после выхода", "Найдите Clash Smart Watchdog в меню «Пуск»."));
        quickLayout.Controls.Add(text, 0, 1);

        var terms = CardPanel();
        terms.Name = "help-terms";
        terms.Margin = new Padding(5, 0, 0, 0);
        terms.Padding = new Padding(14);
        root.Controls.Add(terms, 1, 1);
        var termsLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        termsLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        termsLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        terms.Controls.Add(termsLayout);

        var termsTitle = new Label
        {
            Text = "Что означают термины",
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 13f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft
        };
        termsLayout.Controls.Add(termsTitle, 0, 0);
        var termsText = HelpText(terms, termsTitle.Text, true,
            ("Нода", "один сервер или прокси."),
            ("Smart-маршрут", "группа нод одного типа подключения."),
            ("Smart", "Watchdog выбирает ноду внутри группы по задержке, скорости и надёжности."),
            ("Stable", "резервная группа, в которой рабочую ноду выбирает Mihomo."),
            ("Основной трафик", "запросы, для которых не сработало отдельное правило Clash Verge."),
            ("Карантин", "пауза перед повторным выбором ноды, у которой были сбои."),
            ("Стабилизация", "короткое время после переключения, когда Watchdog избегает лишних смен ноды."),
            ("Оценка", "сводный рейтинг ноды по результатам замеров и истории."),
            ("История", "графики, по которым можно увидеть, как менялись задержка, скорость и оценка ноды."),
            ("DNS и HTTPS", "DNS находит адрес сайта. Проверка HTTPS показывает, ответил ли сайт через текущий маршрут."));
        termsLayout.Controls.Add(termsText, 0, 1);

        // Actions are not another content card: remove redundant nested border.
        var actions = new BufferedUiPanel { Dock = DockStyle.Fill, BackColor = Bg, Padding = new Padding(12, 8, 12, 8) };
        root.Controls.Add(actions, 0, 0);
        root.SetColumnSpan(actions, 2);

        var actionLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        actionLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        actionLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        actions.Controls.Add(actionLayout);

        var actionTitle = new Label
        {
            Text = "Быстрые действия",
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 11f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft
        };
        actionLayout.Controls.Add(actionTitle, 0, 0);

        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            WrapContents = true,
            AutoScroll = false
        };
        actionLayout.Controls.Add(flow, 0, 1);

        var onboarding = Btn("Показать обучение заново");
        Tip(onboarding, "Повторно открывает короткое пошаговое объяснение Smart-групп, основного трафика и статусов Watchdog.");
        onboarding.Click += (_, _) => ShowOnboarding();
        flow.Controls.Add(onboarding);

        var diag = Btn("Запустить диагностику");
        Tip(diag, "Переходит в раздел «Диагностика» и проверяет API Mihomo, группы, probe, правила, историю и автозапуск.");
        diag.Click += async (_, _) => { ShowPage("diag"); await RunDiagnostics(); };
        flow.Controls.Add(diag);

        var dns = Btn("DNS и доступ к сервисам");
        Tip(dns, "Показывает DNS из профиля и помогает проверить доступ к Gemini, Copilot, YouTube и Discord.");
        dns.Click += (_, _) => { using var dialog = new DnsCenterForm(_engine, _log); dialog.ShowDialog(this); };
        flow.Controls.Add(dns);

        var clash = Btn("Открыть Clash Verge");
        Tip(clash, "Пытается вывести уже запущенное окно Clash Verge на передний план.");
        clash.Click += (_, _) => OpenClashVerge();
        flow.Controls.Add(clash);

        var data = Btn("Открыть папку данных");
        Tip(data, "Открывает папку Watchdog с config, state, SQLite-историей, runtime-файлами и журналами.");
        data.Click += (_, _) => Process.Start(new ProcessStartInfo("explorer.exe", Paths.Root) { UseShellExecute = true });
        flow.Controls.Add(data);

        var updates = Btn("Проверить обновления");
        Tip(updates, "Открывает раздел обновлений и сравнивает установленную версию с последним выпуском на GitHub.");
        _selectUpdateCenter = () =>
        {
            root.Visible = false;
            p.AutoScrollPosition = Point.Empty;
            updateView.Visible = true;
            updateView.BringToFront();
        };
        updates.Click += (_, _) => { _selectUpdateCenter(); updateView.Open(); };
        flow.Controls.Add(updates);
        flow.Controls.SetChildIndex(updates, 0);
    }

    private async Task NotifyAboutGitHubUpdateAsync()
    {
        if (_updateCheckBusy || IsDisposed || Disposing) return;
        _updateCheckBusy = true;
        try
        {
            var update = (await _updateCenter!.ReadLatestAsync()).Update;
            if (IsDisposed || Disposing) return;
            if (update == null || !_engine.Config.AutoCheckUpdates) return;
            if (_tray.Visible) _tray.ShowBalloonTip(5000, "Доступно обновление", $"Версия {update.Version}. Откройте «Помощь → Проверить обновления».", ToolTipIcon.Info);
        }
        catch (OperationCanceledException) when (IsDisposed || Disposing) { }
        catch (Exception ex)
        {
            _log.Warn("UPDATE", "Background release check failed: " + ex.Message);
        }
        finally
        {
            _updateCheckBusy = false;
        }
    }

    private Panel Page(string key)
    {
        // Buffer the page's own background. Do not composite the entire
        // native WinForms child tree (grids, text boxes and scrollbars),
        // because WS_EX_COMPOSITED can make input and scrolling laggy.
        var p = new BufferedUiPanel
        {
            Name = key, Dock = DockStyle.Fill, BackColor = Bg,
            Visible = false, Padding = new Padding(0), AutoScroll = false
        };
        _pages[key] = p;
        _pageHost.Controls.Add(p);
        return p;
    }

    private void AddNav(string key, string text, string help)
    {
        var icon = key switch
        {
            "dash" => "⌂",
            "nodes" => "◎",
            "history" => "◔",
            "connections" => "⇄",
            "diag" => "∿",
            "logs" => "☰",
            "settings" => "⚙",
            "rules" => "≡",
            "help" => "?",
            _ => "•"
        };
        var b = new DarkFlatButton
        {
            Text = text,
            NavigationGlyph = icon,
            Tag = key,
            AccessibleName = $"Раздел: {text}",
            Width = 172,
            Height = 26,
            FlatStyle = FlatStyle.Flat,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Color.FromArgb(222, 232, 246),
            BackColor = Color.FromArgb(16, 24, 39),
            Margin = new Padding(0, 0, 0, 3),
            Padding = new Padding(9, 0, 0, 0),
            Font = new Font("Segoe UI Symbol", 9f, FontStyle.Regular)
        };
        b.FlatAppearance.BorderColor = Color.FromArgb(36, 55, 82);
        b.FlatAppearance.BorderSize = 1;
        b.FlatAppearance.MouseOverBackColor = Color.FromArgb(21, 45, 83);
        b.FlatAppearance.MouseDownBackColor = Color.FromArgb(34, 90, 171);
        b.Click += (_, _) => ShowPage((string)b.Tag);
        _nav.Controls.Add(b);
        _navButtons[key] = b;
        var shortcutIndex = Array.IndexOf(KeyboardShortcutPages, key);
        var shortcutHint = shortcutIndex >= 0 ? $" Горячая клавиша: Ctrl+{shortcutIndex + 1}." : "";
        b.AccessibleDescription = help + shortcutHint;
        Tip(b, b.AccessibleDescription);
    }


    // All options must fit without requiring an invisible native scrollbar.
    // Five Smart families and five behavior profiles need three short rows.
    private static string SidebarRouteTileText(string key) => key switch
    {
        "Relay-AWG3-Smart" => "AWG3",
        "Relay-HY2-Smart" => "HY2",
        "Relay-VLESS-Xray-Smart" => "VLESS",
        "Relay-WG-Smart" => "WG",
        "Relay-Other-Smart" => "Other",
        _ => UiText.FriendlyGroup(key).Replace(" Smart", "", StringComparison.Ordinal)
    };

    private static string SidebarPresetTileText(string key) => key switch
    {
        "Stability" => "Стаб.",
        "Balanced" => "Баланс",
        "Latency" => "Пинг",
        "Speed" => "Скорость",
        "Gaming" => "Игры",
        _ => UiText.FriendlyPreset(key)
    };

    // Three-page, always-visible tile selector above Interface mode controls.
    // Kept outside the scrolling navigation and reused across all app pages.
    private void BuildSidebarQuickTiles()
    {
        var host = _sidebarQuickHost;
        host.Dock = DockStyle.Fill;
        host.Margin = new Padding(1, 5, 1, 5);
        host.Padding = new Padding(6);
        host.BackColor = Color.FromArgb(17, 29, 47);

        var shell = new BufferedUiTableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
            BackColor = host.BackColor, Margin = new Padding(0)
        };
        shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 23));
        shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        host.Controls.Add(shell);

        shell.Controls.Add(new Label
        {
            Text = "БЫСТРЫЕ НАСТРОЙКИ", Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 8f, FontStyle.Bold),
            ForeColor = Color.FromArgb(168, 187, 216),
            TextAlign = ContentAlignment.MiddleLeft
        }, 0, 0);

        var navigator = new OutlinedUiField
        {
            Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1,
            BackColor = DarkUiPalette.Surface2, Margin = new Padding(0), Padding = new Padding(3),
            Name = "quick-pager", AccessibleName = "Страницы быстрых настроек"
        };
        navigator.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 30));
        navigator.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        navigator.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 30));
        shell.Controls.Add(navigator, 0, 1);

        Button Pager(string symbol, string accessibleName, int target)
        {
            var button = new DarkFlatButton
            {
                Text = symbol, Dock = DockStyle.Fill, Margin = new Padding(0),
                Font = new Font("Segoe UI Symbol", 10f, FontStyle.Bold), Padding = new Padding(0),
                ForeColor = TextColor, BackColor = Color.FromArgb(22, 38, 61),
                AccessibleName = accessibleName, TabStop = true
            };
            button.FlatAppearance.BorderColor = Border;
            button.FlatAppearance.BorderSize = 1;
            button.Click += (_, _) => ShowSidebarQuickPage((_sidebarQuickPage + target + 4) % 4);
            Tip(button, target < 0 ? "Показывает предыдущую страницу быстрых настроек." : "Показывает следующую страницу быстрых настроек.");
            return button;
        }

        var previous = Pager("‹", "Предыдущая страница быстрых настроек", -1);
        previous.MinimumSize = new Size(0, 0);
        navigator.Controls.Add(previous, 0, 0);
        _sidebarQuickPageTitle.Dock = DockStyle.Fill;
        _sidebarQuickPageTitle.TextAlign = ContentAlignment.MiddleCenter;
        _sidebarQuickPageTitle.ForeColor = TextColor;
        _sidebarQuickPageTitle.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
        navigator.Controls.Add(_sidebarQuickPageTitle, 1, 0);
        var next = Pager("›", "Следующая страница быстрых настроек", 1);
        next.MinimumSize = new Size(0, 0);
        navigator.Controls.Add(next, 2, 0);

        _sidebarQuickTilesHost.Dock = DockStyle.Fill;
        _sidebarQuickTilesHost.BackColor = host.BackColor;
        _sidebarQuickTilesHost.Margin = new Padding(0, 4, 0, 0);
        shell.Controls.Add(_sidebarQuickTilesHost, 0, 2);

        _sidebarQuickStatus.Dock = DockStyle.Fill;
        _sidebarQuickStatus.AutoEllipsis = true;
        _sidebarQuickStatus.TextAlign = ContentAlignment.MiddleLeft;
        _sidebarQuickStatus.ForeColor = Color.FromArgb(167, 192, 221);
        _sidebarQuickStatus.Font = new Font("Segoe UI", 8f);
        _sidebarQuickStatus.AccessibleName = "Состояние быстрых настроек";
        // Keep the status label as a nonvisual accessibility/logging carrier;
        // the active route is already obvious from its selected icon tile.
        // Its messages are available on the pager's accessible description.

        for (var i = 0; i < 4; i++)
        {
            var page = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true, AutoScroll = false,
                BackColor = host.BackColor, Margin = new Padding(0),
                Padding = new Padding(0, 0, 0, 0)
            };
            DarkNativeTheme.Apply(page);
            _sidebarQuickPages.Add(page);
            _sidebarQuickTilesHost.Controls.Add(page);
        }

        Button Tile(FlowLayoutPanel page, string title, string description)
        {
            var button = new DarkTileButton
            {
                Text = title, Height = LogicalToDeviceUnits(40),
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                BackColor = Color.FromArgb(22, 38, 61),
                ForeColor = TextColor,
                Margin = new Padding(LogicalToDeviceUnits(3)),
                Padding = new Padding(0),
                AccessibleName = title,
                AccessibleDescription = description,
                AutoEllipsis = true
            };
            button.FlatAppearance.BorderColor = Color.FromArgb(48, 68, 97);
            button.FlatAppearance.BorderSize = 1;
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(33, 65, 106);
            button.FlatAppearance.MouseDownBackColor = Color.FromArgb(39, 92, 163);
            Tip(button, description);
            page.Controls.Add(button);
            return button;
        }

        foreach (var option in UiText.RouteOptions)
        {
            var key = option.Key;
            var title = SidebarRouteTileText(key);
            var button = Tile(_sidebarQuickPages[Array.IndexOf(UiText.RouteOptions, option) < 6 ? 0 : 1], title, option.Label + ". " + option.Help);
            button.AccessibleName = option.Label;
            if (button is DarkTileButton visualTile) visualTile.TileCategory = "route";
            button.Click += async (_, _) =>
            {
                SetTextIfChanged(_sidebarQuickStatus, "Применяем маршрут через Mihomo…");
                await RunUiActionSafelyAsync("Sidebar Smart route", () => SetSmartGroupFromUiAsync(key));
            };
            _sidebarRouteTiles.Add(key, button);
        }

        foreach (var option in UiText.PresetOptions(_engine.Config.Presets.Keys.OrderBy(x => x)))
        {
            var key = option.Key;
            var shortTitle = SidebarPresetTileText(key);
            var button = Tile(_sidebarQuickPages[2], shortTitle, option.Label + ". " + option.Help);
            button.AccessibleName = option.Label;
            if (button is DarkTileButton visualTile) visualTile.TileCategory = "preset";
            button.Click += (_, _) => ApplyBehaviorPresetFromUi(key);
            _sidebarPresetTiles.Add(key, button);
        }

        foreach (var vpn in new[] { false, true })
        {
            var value = vpn;
            var title = vpn ? "Через VPN" : "Напрямую";
            var hint = vpn
                ? "Основной MATCH-трафик через Relay. Специальные правила Clash сохраняются."
                : "Основной MATCH-трафик DIRECT. Специальные правила Clash сохраняются.";
            var button = Tile(_sidebarQuickPages[3], title, hint);
            if (button is DarkTileButton visualTile) visualTile.TileCategory = "traffic";
            button.Click += async (_, _) =>
            {
                SetTextIfChanged(_sidebarQuickStatus, "Подтверждаем основной маршрут…");
                await RunUiActionSafelyAsync("Sidebar main traffic", () => ApplyUnmatchedSelectionAsync(value));
            };
            _sidebarTrafficTiles.Add(value, button);
        }

        _sidebarQuickTilesHost.Resize += (_, _) => ResizeSidebarQuickTiles();
        ShowSidebarQuickPage(0);
        ResizeSidebarQuickTiles();
    }

    private void ResizeSidebarQuickTiles()
    {
        if (_sidebarQuickPages.Count == 0) return;
        // Actual independent tiles: symmetric left/right/top/bottom breathing
        // space, rounded corners, and as much vertical height as the current
        // viewport allows. All five routes fit in 2 columns by 3 rows.
        var gap = LogicalToDeviceUnits(3);
        foreach (var page in _sidebarQuickPages)
        {
            // All ancestors can clip drawing, even if an inner FlowLayoutPanel
            // reports a wider ClientSize. Compute the actual intersected area.
            var pageOrigin = page.PointToScreen(Point.Empty);
            var right = int.MaxValue;
            var bottom = int.MaxValue;
            for (Control? ancestor = page; ancestor is not null; ancestor = ancestor.Parent)
            {
                var clip = ancestor.RectangleToScreen(ancestor.ClientRectangle);
                right = Math.Min(right, clip.Right);
                bottom = Math.Min(bottom, clip.Bottom);
            }
            var clientWidth = Math.Min(page.ClientSize.Width,
                Math.Max(0, right - pageOrigin.X));
            var clientHeight = Math.Min(page.ClientSize.Height,
                Math.Max(0, bottom - pageOrigin.Y));
            if (clientWidth <= 0 || clientHeight <= 0) continue;
            // The navigation column has a fixed 200px logical width. Cap the
            // individual tiles so long or stale inner widths never crop the
            // right edge; 72 logical px still fits the short route labels.
            var width = Math.Max(LogicalToDeviceUnits(30),
                Math.Min(LogicalToDeviceUnits(116), (clientWidth - gap * 4 - 2) / 2));
            var height = Math.Max(LogicalToDeviceUnits(26),
                Math.Min(LogicalToDeviceUnits(66), (clientHeight - gap * 8 - LogicalToDeviceUnits(6)) / 3));
            page.SuspendLayout();
            try
            {
                foreach (Control tile in page.Controls)
                {
                    if (tile.Width != width) tile.Width = width;
                    if (tile.Height != height) tile.Height = height;
                }
            }
            finally { page.ResumeLayout(true); }
        }
    }

    private void ShowSidebarQuickPage(int page)
    {
        if (_sidebarQuickPages.Count != 4) return;
        _sidebarQuickPage = Math.Clamp(page, 0, 3);
        string[] names = { "Маршрут", "Маршрут 2", "Поведение", "Трафик" };
        SetTextIfChanged(_sidebarQuickPageTitle, $"{_sidebarQuickPage + 1}/4  {names[_sidebarQuickPage]}");
        for (var i = 0; i < _sidebarQuickPages.Count; i++)
            _sidebarQuickPages[i].Visible = i == _sidebarQuickPage;
        _sidebarQuickPages[_sidebarQuickPage].BringToFront();
        ResizeSidebarQuickTiles();
        UpdateSidebarQuickTiles(_snap);
    }

    private void ApplyBehaviorPresetFromUi(string key)
    {
        try
        {
            var changed = !string.Equals(_engine.Config.Preset, key, StringComparison.OrdinalIgnoreCase);
            _engine.ChangePreset(key);
            _sidebarPresetFeedback = changed
                ? "Профиль сохранён · проверяем ноды…"
                : "Этот профиль уже активен";
            _sidebarPresetFeedbackUntilUtc = DateTime.UtcNow.AddSeconds(8);
            _dashboardPresetPending = false;
            RefreshSettingsEditors();
            UpdateSidebarQuickTiles(_snap);
        }
        catch (Exception ex)
        {
            _log.Error("PRESET-UI", ex.ToString());
            _sidebarPresetFeedback = "Не удалось сохранить профиль";
            _sidebarPresetFeedbackUntilUtc = DateTime.UtcNow.AddSeconds(8);
            UpdateSidebarQuickTiles(_snap);
            if (CanShowPassiveDialog())
                WatchdogDialog.Show(this, "Ошибка профиля поведения: " + ex.Message,
                    "Настройки", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void UpdateSidebarQuickTiles(EngineSnapshot snapshot)
    {
        if (_sidebarQuickPages.Count != 4) return;

        void Mark(Button button, bool selected, string shortText)
        {
            if (button is DarkTileButton tile)
            {
                if (tile.TileSelected != selected) { tile.TileSelected = selected; tile.Invalidate(); }
            }
            if (button.Text != shortText) button.Text = shortText;
            var bg = selected ? Color.FromArgb(25, 65, 114) : Color.FromArgb(22, 38, 61);
            if (button.BackColor != bg) button.BackColor = bg;
            var border = selected ? Accent : Color.FromArgb(48, 68, 97);
            if (button.FlatAppearance.BorderColor != border) button.FlatAppearance.BorderColor = border;
            var description = (selected ? "Выбрано. " : "") + _tips.GetToolTip(button);
            if (button.AccessibleDescription != description) button.AccessibleDescription = description;
        }

        foreach (var option in UiText.RouteOptions)
            if (_sidebarRouteTiles.TryGetValue(option.Key, out var button))
            {
                bool available = snapshot.ApiOnline && snapshot.AvailableRoutes.Contains(option.Key, StringComparer.Ordinal);
                button.Enabled = available;
                if (option.Key == "Relay-WARP-Smart") button.Visible = available;
                Mark(button, snapshot.ApiOnline &&
                    string.Equals(option.Key, snapshot.ManagedGroup, StringComparison.OrdinalIgnoreCase),
                    SidebarRouteTileText(option.Key));
            }
        foreach (var option in UiText.PresetOptions(_engine.Config.Presets.Keys.OrderBy(x => x)))
            if (_sidebarPresetTiles.TryGetValue(option.Key, out var button))
                Mark(button, string.Equals(option.Key, _engine.Config.Preset, StringComparison.OrdinalIgnoreCase),
                    SidebarPresetTileText(option.Key));
        var traffic = TrafficFor(snapshot);
        foreach (var pair in _sidebarTrafficTiles)
            Mark(pair.Value, snapshot.ApiOnline &&
                    !_pendingUnmatchedVpn.HasValue && traffic == (pair.Key ? MainTrafficRoute.Vpn : MainTrafficRoute.Direct),
                pair.Key ? "Через VPN" : "Напрямую");

        // Preserve the last verified review result long enough to read why
        // a profile did or did not switch the server.
        if (snapshot.DecisionText.StartsWith("Профиль «", StringComparison.Ordinal) &&
            _sidebarPresetFeedback != snapshot.DecisionText)
        {
            _sidebarPresetFeedback = snapshot.DecisionText;
            _sidebarPresetFeedbackUntilUtc = DateTime.UtcNow.AddSeconds(15);
        }

        string fullStatus = _sidebarQuickPage switch
        {
            0 or 1 when DateTime.UtcNow < _sidebarRouteFeedbackUntilUtc => _sidebarRouteFeedback,
            0 or 1 when !snapshot.ApiOnline => "Нет связи с Mihomo · маршрут не подтверждён",
            0 or 1 => "Активен: " + UiText.FriendlyGroup(snapshot.ManagedGroup),
            2 when snapshot.DecisionText.StartsWith("Профиль «", StringComparison.Ordinal)
                => snapshot.DecisionText,
            2 when DateTime.UtcNow < _sidebarPresetFeedbackUntilUtc
                => _sidebarPresetFeedback,
            2 when _engine.Config.ManualNodeEnabled
                => "Ручная фиксация: автовыбор выключен",
            2 => "Активен: " + UiText.FriendlyPreset(_engine.Config.Preset),
            _ when _pendingUnmatchedVpn.HasValue => "Mihomo применяет маршрут…",
            _ when !snapshot.ApiOnline => "Нет связи с Mihomo · состояние неизвестно",
            _ => "Mihomo · " + TrafficCaption(traffic)
        };
        SetTextIfChanged(_sidebarQuickStatus, fullStatus);
        _sidebarQuickPageTitle.AccessibleDescription = fullStatus;
        SetTipIfChanged(_sidebarQuickPageTitle, fullStatus);
    }

    private Button ModeBtn(string text, UiMode mode, int y)
    {
        var b = new DarkFlatButton
        {
            Text = text,
            AccessibleName = $"Режим интерфейса: {text}",
            Tag = mode,
            Size = new Size(166, 34),
            MinimumSize = System.Drawing.Size.Empty,
            FlatStyle = FlatStyle.Flat,
            ForeColor = Color.FromArgb(220, 228, 240),
            BackColor = Color.FromArgb(16, 24, 39),
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(12, 0, 0, 0)
        };
        b.FlatAppearance.BorderColor = Color.FromArgb(36, 55, 82);
        b.FlatAppearance.BorderSize = 1;
        b.FlatAppearance.MouseOverBackColor = Color.FromArgb(21, 45, 83);
        b.FlatAppearance.MouseDownBackColor = Color.FromArgb(34, 90, 171);
        b.Click += (_, _) => SetUiMode((UiMode)b.Tag);
        _uiModeButtons[mode] = b;
        var description = mode switch
        {
            UiMode.Basic => "Простой режим скрывает технические вкладки и оставляет только то, что нужно каждый день.",
            UiMode.Advanced => "Расширенный режим показывает графики, соединения, историю, настройки и сырые логи.",
            _ => "Компактное мини-окно для быстрого контроля состояния без лишних деталей."
        };
        b.AccessibleDescription = description;
        Tip(b, description);
        return b;
    }

    private DarkTabHost CreateDarkTabs()
    {
        return new DarkTabHost();
    }

    private Panel PageIntro(string title, string text)
    {
        var p = new SurfaceCardPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 6), BackColor = Color.FromArgb(15, 29, 50), Padding = new Padding(18, 12, 18, 12) };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = p.BackColor };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        p.Controls.Add(layout);

        var t = new Label
        {
            Text = title,
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 12f, FontStyle.Bold),
            ForeColor = Color.FromArgb(236, 242, 250),
            TextAlign = ContentAlignment.MiddleLeft
        };
        layout.Controls.Add(t, 0, 0);

        var d = new Label
        {
            Text = text,
            Dock = DockStyle.Fill,
            AutoSize = false,
            AutoEllipsis = true,
            ForeColor = Color.FromArgb(180, 196, 218),
            TextAlign = ContentAlignment.TopLeft
        };
        layout.Controls.Add(d, 0, 1);
        Tip(d, text);
        return p;
    }

    private Panel CardPanel()
    {
        return new SurfaceCardPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(16, 26, 42),
            Margin = new Padding(0)
        };
    }

    private void AddMetricCard(TableLayoutPanel parent, string key, string title, string tooltip)
    {
        var card = CardPanel();
        card.Dock = DockStyle.Fill;
        card.Margin = new Padding(0);

        var accent = new Panel { Dock = DockStyle.Left, Width = 5, BackColor = Accent };
        card.Controls.Add(accent);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Padding = new Padding(14, 10, 10, 10),
            BackColor = card.BackColor
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        card.Controls.Add(layout);

        var t = new Label
        {
            Text = title,
            Tag = title,
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(170, 193, 221),
            TextAlign = ContentAlignment.MiddleLeft
        };
        layout.Controls.Add(t, 0, 0);

        var v = new Label
        {
            Text = "—",
            Dock = DockStyle.Fill,
            AutoSize = false,
            AutoEllipsis = true,
            Font = _metricFontNormal,
            ForeColor = TextColor,
            TextAlign = ContentAlignment.MiddleLeft
        };
        layout.Controls.Add(v, 0, 1);
        _cards[key] = v;
        _metricCaptions[key] = t;
        parent.Controls.Add(card, parent.Controls.Count * 2, 0);

        Tip(card, tooltip);
        Tip(t, tooltip);
        Tip(v, tooltip);
    }

    private void AddHistorySummary(TableLayoutPanel parent, int column, Label value, string title, string tooltip)
    {
        var card = CardPanel();
        card.Margin = new Padding(0);
        card.Padding = new Padding(10, 7, 10, 7);
        parent.Controls.Add(card, column * 2, 0);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        card.Controls.Add(layout);

        var t = new Label { Text = title, Dock = DockStyle.Fill, ForeColor = Muted, TextAlign = ContentAlignment.MiddleLeft };
        layout.Controls.Add(t, 0, 0);

        value.Dock = DockStyle.Fill;
        value.AutoSize = false;
        value.Font = new Font("Segoe UI", 11f, FontStyle.Bold);
        value.ForeColor = TextColor;
        value.TextAlign = ContentAlignment.MiddleLeft;
        layout.Controls.Add(value, 0, 1);

        Tip(card, tooltip);
        Tip(value, tooltip);
    }

    private Label FieldLabel(string text)
    {
        return new Label
        {
            Text = text,
            AutoSize = true,
            ForeColor = Muted,
            Padding = new Padding(4, 5, 2, 0),
            Margin = new Padding(3)
        };
    }

    private void ConfigureOptionCombo(DarkOptionComboBox combo, int width)
    {
        combo.DropDown += (_, _) => _tips.Hide(combo);
        // Increase native popup row and closed field height to align with toolbar buttons.
        combo.ItemHeight = 29;
        combo.Width = width;
        combo.Height = 30;
        combo.BackColor = Color.FromArgb(12, 27, 47);
        combo.ForeColor = TextColor;
        combo.Margin = new Padding(3);
        DarkNativeTheme.Apply(combo);
    }

    private void ConfigureTrafficCombo(DarkOptionComboBox combo, int width)
    {
        ConfigureOptionCombo(combo, width);
        if (combo.Items.Count == 0)
            combo.Items.AddRange(new object[] { "Напрямую (DIRECT)", "Через VPN (Relay-сервера)" });
    }

    private void ConfigureToolbarButton(Button button)
    {
        button.MinimumSize = new Size(0, LogicalToDeviceUnits(28));
        button.Height = LogicalToDeviceUnits(30);
        button.Margin = new Padding(0, 0, LogicalToDeviceUnits(8), 0);
        button.Padding = new Padding(LogicalToDeviceUnits(6), 0, LogicalToDeviceUnits(6), 0);
    }

    private void FitNavigationButtons()
    {
        if (_nav.IsDisposed) return;
        var width = Math.Max(1, _nav.ClientSize.Width - _nav.Padding.Horizontal -
            (_nav.VerticalScroll.Visible ? SystemInformation.VerticalScrollBarWidth : 0));
        foreach (var button in _navButtons.Values)
        {
            button.MinimumSize = Size.Empty;
            if (button.Width != width) button.Width = width;
        }
    }

    private Button Btn(string text)
    {
        var width = Math.Max(92, TextRenderer.MeasureText(text, Font).Width + 28);
        var b = new DarkFlatButton
        {
            Text = text,
            AutoSize = false,
            Size = new Size(width, 34),
            MinimumSize = new Size(84, 34),
            FlatStyle = FlatStyle.Flat,
            ForeColor = TextColor,
            BackColor = Color.FromArgb(18, 31, 50),
            Margin = new Padding(3),
            Padding = new Padding(8, 0, 8, 0),
            TextAlign = ContentAlignment.MiddleCenter
        };
        b.FlatAppearance.BorderColor = Color.FromArgb(54, 86, 126);
        b.FlatAppearance.BorderSize = 1;
        b.FlatAppearance.MouseOverBackColor = Color.FromArgb(25, 57, 104);
        b.FlatAppearance.MouseDownBackColor = Color.FromArgb(38, 90, 164);
        return b;
    }

    private void StyleBadge(Label label)
    {
        label.AutoSize = false;
        label.TextAlign = ContentAlignment.MiddleCenter;
        label.ForeColor = Color.White;
        label.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
        label.BorderStyle = BorderStyle.None;
        label.BackColor = Surface;
        label.Padding = new Padding(8, 0, 8, 0);
    }

    private void Tip(Control control, string text)
    {
        if (_toolTipsShuttingDown || IsDisposed || Disposing || control.IsDisposed || control.Disposing) return;
        if (control is not DataGridView) _tips.SetToolTip(control, text);
        control.AccessibleDescription = text;
        if (string.IsNullOrWhiteSpace(control.AccessibleName) && !string.IsNullOrWhiteSpace(control.Text))
            control.AccessibleName = control.Text;
    }

    private void EnsureInteractiveTooltips(Control root)
    {
        foreach (Control control in root.Controls)
        {
            if (control is not DataGridView && IsInteractiveControl(control) && string.IsNullOrWhiteSpace(_tips.GetToolTip(control)))
                Tip(control, DefaultInteractiveHelp(control));
            if (control.HasChildren) EnsureInteractiveTooltips(control);
        }
    }

    private static bool IsInteractiveControl(Control control) => control switch
    {
        Button => true,
        ComboBox => true,
        DataGridView => true,
        TabControl => true,
        DarkTabHost => true,
        ListView => true,
        RichTextBox box when !box.ReadOnly => true,
        _ => false
    };

    private static string DefaultInteractiveHelp(Control control) => control switch
    {
        Button b when !string.IsNullOrWhiteSpace(b.AccessibleDescription) => b.AccessibleDescription,
        ComboBox => "Выпадающий список. Выбери нужный вариант; изменение применяется только после выбора пункта.",
        DataGridView => "Таблица данных. Наводи мышь на заголовки и ячейки для дополнительных пояснений; строку можно выбрать мышью.",
        TabControl => "Вкладки этой страницы. Переключай их, чтобы открыть другой вид данных без изменения настроек Watchdog.",
        DarkTabHost => "Вкладки этой страницы. Переключай их, чтобы открыть другой вид данных без изменения настроек Watchdog.",
        ListView => "Список событий. Выбери строку, чтобы удобнее прочитать её содержимое.",
        _ => ""
    };

    private void ResizeEventColumns()
    {
        if (_events.Columns.Count < 3) return;
        var width = Math.Max(260, _events.ClientSize.Width - 8);
        _events.Columns[0].Width = 82;
        _events.Columns[1].Width = Math.Min(150, Math.Max(110, width / 5));
        _events.Columns[2].Width = Math.Max(120, width - _events.Columns[0].Width - _events.Columns[1].Width - 6);
    }

    private void SetupGrid(DataGridView g)
    {
        g.ReadOnly = true;
        g.AllowUserToAddRows = false;
        g.AllowUserToDeleteRows = false;
        g.AllowUserToResizeRows = false;
        g.RowHeadersVisible = false;
        g.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        g.MultiSelect = false;
        g.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        g.BackgroundColor = Color.FromArgb(10, 18, 31);
        g.ForeColor = Color.FromArgb(232, 235, 240);
        g.GridColor = Color.FromArgb(35, 55, 85);
        g.BorderStyle = BorderStyle.None;
        g.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        g.RowTemplate.Height = 32;
        g.ColumnHeadersHeight = 36;
        g.DefaultCellStyle.BackColor = Color.FromArgb(13, 22, 38);
        g.DefaultCellStyle.ForeColor = Color.FromArgb(232, 235, 240);
        g.DefaultCellStyle.SelectionBackColor = Color.FromArgb(31, 93, 190);
        g.DefaultCellStyle.SelectionForeColor = Color.White;
        g.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(16, 26, 44);
        g.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(20, 37, 62);
        g.ColumnHeadersDefaultCellStyle.ForeColor = Color.White;
        g.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.True;
        g.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        g.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        g.EnableHeadersVisualStyles = false;
        g.ShowCellToolTips = false;
        DarkNativeTheme.Apply(g);
        g.CellMouseEnter += (_, e) =>
        {
            if (_toolTipsShuttingDown || IsDisposed || Disposing || !Visible ||
                !ContainsFocus || g.IsDisposed || g.Disposing || !g.IsHandleCreated ||
                e.ColumnIndex < 0 || e.ColumnIndex >= g.Columns.Count) return;
            var text = e.RowIndex >= 0 && e.RowIndex < g.Rows.Count
                ? g.Rows[e.RowIndex].Cells[e.ColumnIndex].ToolTipText
                : g.Columns[e.ColumnIndex].ToolTipText;
            if (string.IsNullOrWhiteSpace(text)) text = g.Columns[e.ColumnIndex].ToolTipText;
            ScheduleGridTip(g, e.RowIndex, e.ColumnIndex, text);
        };
        g.CellMouseLeave += (_, _) => CancelGridTip(g);
        g.CellMouseDown += (_, _) => CancelGridTip(g);
        g.CellBeginEdit += (_, _) => CancelGridTip(g);
        g.MouseLeave += (_, _) => CancelGridTip(g);
        g.Scroll += (_, _) => CancelGridTip(g);
        Tip(g, "Таблица данных. Выбери строку или наведи на нужный столбец для пояснения.");
    }

    private static bool IsGridListOpen(DataGridView grid) =>
        grid.EditingControl is ComboBox { DroppedDown: true };

    private void StyleGridEditors(DataGridView grid) => DarkGridEditorTheme.Apply(grid, combo =>
    {
        CancelGridTip(grid);
        _tips.Hide(combo);
    });

    private void ScheduleGridTip(DataGridView grid, int row, int column, string text)
    {
        CancelGridTip();
        if (IsGridListOpen(grid) || UiHelp.CellText(grid, row, column, text) is not { } help) return;
        _gridTipTarget = grid; _gridTipRow = row; _gridTipColumn = column; _gridTipText = help;
        _gridTipTimer.Start();
    }

    internal bool ExerciseGridTipSchedulingForSelfTest()
    {
        using var grid = new DataGridView();
        ScheduleGridTip(grid, 0, 0, "test");
        var armed = _gridTipTimer.Enabled && _gridTipTimer.Interval == 750 && ReferenceEquals(_gridTipTarget, grid);
        CancelGridTip(grid);
        var choice = new DataGridViewComboBoxColumn();
        choice.Items.Add("AI");
        grid.Columns.Add(choice);
        grid.Rows.Add("AI");
        ScheduleGridTip(grid, 0, 0, "AI");
        var duplicateSuppressed = !_gridTipTimer.Enabled && _gridTipTarget == null;
        using var table = new DataGridView { Size = new Size(420, 160), RowHeadersVisible = false, AllowUserToAddRows = false };
        table.DefaultCellStyle.WrapMode = DataGridViewTriState.False;
        const string caption = "Длинное название ноды";
        table.Columns.Add("node", "Нода");
        table.Rows.Add(caption);
        table.Columns[0].Width = 350;
        var fullTextHidden = UiHelp.CellText(table, 0, 0, caption) is null &&
            UiHelp.CellText(table, 0, 0, caption + Environment.NewLine + "Активна") == "Активна";
        table.Columns[0].Width = 42;
        var clippedTextShown = UiHelp.CellText(table, 0, 0, caption) == caption &&
            UiHelp.CellText(table, 0, 0, "Время замера") == "Время замера";
        if (!armed || !duplicateSuppressed || !fullTextHidden || !clippedTextShown)
            _log.Warn("GRID-TIP-SELFTEST", $"armed={armed}; duplicateSuppressed={duplicateSuppressed}; fullTextHidden={fullTextHidden}; clippedTextShown={clippedTextShown}; cell={table.GetCellDisplayRectangle(0, 0, true)}");
        using var button = new Button { Text = "Тест" };
        return armed && duplicateSuppressed && fullTextHidden && clippedTextShown && DefaultInteractiveHelp(button) == "";
    }

    private void CancelGridTip(DataGridView? grid = null)
    {
        if (grid != null && !ReferenceEquals(grid, _gridTipTarget)) return;
        _gridTipTimer.Stop();
        if (_gridTipVisible && !_toolTipsShuttingDown && _gridTipTarget is { IsDisposed: false, IsHandleCreated: true } target)
            try { _tips.Hide(target); } catch (InvalidOperationException) { }
        _gridTipVisible = false; _gridTipTarget = null; _gridTipText = "";
    }

    private void ShowScheduledGridTip()
    {
        _gridTipTimer.Stop();
        var grid = _gridTipTarget;
        if (_toolTipsShuttingDown || IsDisposed || Disposing || !Visible || !ContainsFocus ||
            grid is null || grid.IsDisposed || grid.Disposing || !grid.IsHandleCreated || !grid.Visible ||
            IsGridListOpen(grid)) { CancelGridTip(); return; }
        var point = grid.PointToClient(Cursor.Position);
        var hit = grid.HitTest(point.X, point.Y);
        if (hit.RowIndex != _gridTipRow || hit.ColumnIndex != _gridTipColumn) { CancelGridTip(); return; }
        _gridTipVisible = true;
        try { _tips.Show(_gridTipText, grid, point.X + 12, point.Y + 18, 12000); }
        catch (InvalidOperationException) { CancelGridTip(); }
    }

    private Control WrapGrid(DataGridView grid) => new DarkGridHost(grid);

    private void SetTransientUiActive(bool active)
    {
        if (_toolTipsShuttingDown || IsDisposed || Disposing) return;
        var effective = active && Visible && WindowState != FormWindowState.Minimized;
        var wasActive = _transientUiActive;
        _transientUiActive = effective;
        if (!effective) CancelGridTip();
        _tips.Active = effective;

        // At tray startup the UI was never active, so walking every child and sending native
        // ToolTip.Hide messages is wasted work on the UI thread. Only perform the exhaustive
        // dismissal when transitioning from an actually active UI to an inactive one.
        if (effective || !wasActive) return;

        var pending = new Stack<Control>();
        pending.Push(this);
        while (pending.Count > 0)
        {
            var control = pending.Pop();
            try { _tips.Hide(control); } catch { }
            foreach (Control child in control.Controls)
                pending.Push(child);
        }
    }

    private async Task SetSmartGroupFromUiAsync(string group)
    {
        if (_smartRouteCommandBusy || IsDisposed || Disposing) return;
        _smartRouteCommandBusy = true;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            // All selectors (window, compact, sidebar and tray) share this
            // path. A second click must not start an overlapping Mihomo PUT.
            var confirmed = await _engine.SetSmartGroupAsync(group, cancellation.Token);
            _sidebarRouteFeedback = confirmed
                ? "Маршрут подтверждён Mihomo"
                : "Не применено · Mihomo не подтвердил маршрут";
            _sidebarRouteFeedbackUntilUtc = DateTime.UtcNow.AddSeconds(8);
            if (!confirmed)
                _log.Warn("ROUTE-UI", "Smart route selection was not acknowledged by Mihomo.");
            if (!IsDisposed && !Disposing) UpdateSidebarQuickTiles(_snap);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            _log.Warn("ROUTE-UI", "Smart route change cancelled or timed out.");
            _sidebarRouteFeedback = "Маршрут не подтверждён · тайм-аут";
            _sidebarRouteFeedbackUntilUtc = DateTime.UtcNow.AddSeconds(8);
            if (!IsDisposed && !Disposing) UpdateSidebarQuickTiles(_snap);
        }
        finally { _smartRouteCommandBusy = false; }
    }

    private async Task ApplyUnmatchedSelectionAsync(bool desiredVpn)
    {
        if (_unmatchedCommandBusy) return;
        if (_pendingUnmatchedVpn.HasValue && _pendingUnmatchedVpn.Value == desiredVpn) return;
        if (!_pendingUnmatchedVpn.HasValue && TrafficFor(_snap) == (desiredVpn ? MainTrafficRoute.Vpn : MainTrafficRoute.Direct))
        {
            UpdateUnmatchedState(_snap);
            return;
        }

        _unmatchedCommandBusy = true;
        _trafficFailureUntil = default;
        _pendingUnmatchedVpn = desiredVpn;
        _pendingUnmatchedSinceUtc = DateTime.UtcNow;
        UpdateUnmatchedState(_snap);

        // This command is also available in the tray. A failed async API
        // call must neither escape an async-void menu handler nor create an
        // unowned Windows message box above a fullscreen game.
        bool ok;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            ok = await _engine.SetUnmatchedVpnAsync(desiredVpn, cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            _log.Warn("TRAFFIC-UI", "Main traffic change cancelled or timed out.");
            ok = false;
        }
        catch (Exception ex)
        {
            _log.Error("TRAFFIC-UI", "Cannot change unmatched route: " + ex);
            ok = false;
        }
        finally { _unmatchedCommandBusy = false; }
        if (IsDisposed || Disposing) return;
        // SetUnmatchedVpnAsync already read the selector back. Do not wait
        // for a visible-form refresh to consume its acknowledgement.
        _pendingUnmatchedVpn = null;
        _trafficFailureUntil = ok ? default : DateTime.UtcNow.AddSeconds(8);
        if (Visible && WindowState != FormWindowState.Minimized)
        {
            UpdateUnmatchedState(_snap, failed: !ok);
            SyncSelectors(_snap);
        }
        RefreshTray(_snap);
        if (!ok)
        {
            const string message =
                "Mihomo не подтвердил изменение маршрута. Открой «Диагностика» и проверь API/группу «Все остальное».";
            _log.Warn("TRAFFIC-UI", message);
            if (CanShowPassiveDialog())
                WatchdogDialog.Show(this, message, "Основной трафик",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void UpdateUnmatchedState(EngineSnapshot s, bool failed = false)
    {
        failed |= DateTime.UtcNow < _trafficFailureUntil;
        var observed = TrafficFor(s);
        _pendingBlink = !_pendingBlink;

        Color color;
        string text;
        if (failed)
        {
            color = Color.FromArgb(224, 92, 92);
            text = "не применено";
        }
        else if (_pendingUnmatchedVpn.HasValue)
        {
            color = _pendingBlink ? Color.FromArgb(238, 190, 70) : Color.FromArgb(130, 105, 42);
            text = "применяется…";
        }
        else if (!s.ApiOnline)
        {
            color = Color.FromArgb(150, 164, 185);
            text = "нет связи";
            if (observed is MainTrafficRoute.Vpn or MainTrafficRoute.Direct) text = "подтверждено";
        }
        else if (observed is MainTrafficRoute.Unknown or MainTrafficRoute.Other)
        {
            color = Muted;
            text = observed == MainTrafficRoute.Other ? "другой" : "нет данных";
        }
        else
        {
            color = Color.FromArgb(71, 198, 113);
            text = "применено";
        }

        _unmatchedStateDot.ForeColor = color;
        _compactUnmatchedStateDot.ForeColor = color;
        _unmatchedStateText.Text = text;

        var tip = _pendingUnmatchedVpn.HasValue
            ? "Мигающая жёлтая точка — Mihomo ещё применяет выбранный маршрут."
            : failed
                ? "Красная точка — выбранный маршрут не удалось подтвердить."
                : observed is MainTrafficRoute.Unknown or MainTrafficRoute.Other
                    ? TrafficCaption(observed) + ". " + LastTrafficRead()
                    : "Зелёная точка — выбранный маршрут уже подтверждён Mihomo.";
        SetTipIfChanged(_unmatchedStateDot, tip);
        SetTipIfChanged(_compactUnmatchedStateDot, tip);
    }

    private void RefreshDiagnosticNodes(EngineSnapshot s)
    {
        if (_diagnosticsTabs?.SelectedIndex != 1) return;
        var signature = NodeGridSignature(s);
        if (signature == _lastDiagnosticNodesSignature) return;
        _lastDiagnosticNodesSignature = signature;
        var selectedId = _diagNodes.SelectedRows.Count == 1
            ? _diagNodes.SelectedRows[0].Tag as string : null;
        var firstIndex = -1;
        try { firstIndex = _diagNodes.FirstDisplayedScrollingRowIndex; }
        catch (InvalidOperationException) { }
        var firstId = firstIndex >= 0 && firstIndex < _diagNodes.Rows.Count
            ? _diagNodes.Rows[firstIndex].Tag as string : null;
        var restoredSelection = -1;
        _diagNodes.SuspendLayout();
        try
        {
        var rows = new DataGridViewRow[s.Nodes.Count];
        var index = 0;
        foreach (var n in s.Nodes.OrderByDescending(n => n.Name == s.CurrentNode).ThenByDescending(n => n.Score))
        {
            var status = n.Name == s.CurrentNode ? "Текущая" : n.Quarantined ? "Карантин" : n.Alive ? "Работает" : n.TotalFail > 0 ? "Недоступна" : "Ожидает проверки";
            var q = n.Quarantined
                ? Math.Max(0, (n.QuarantineUntilUtc - DateTime.UtcNow).TotalMinutes).ToString("0.0") + " мин"
                : "—";
            var pingText = n.Alive && n.EwmaLatency > 0 ? $"{n.EwmaLatency:0} ms" : "—";
            var speedText = n.Alive && n.LastSpeedMbps > 0 ? $"{n.LastSpeedMbps:0.#} Mbps" : "—";
            var row = (DataGridViewRow)_diagNodes.RowTemplate.Clone();
            rows[index++] = row;
            var sampled = n.TotalSuccess > 0 || n.TotalFail > 0 || n.Alive || n.LastLatency > 0;
            row.CreateCells(_diagNodes,
                UiText.DisplayNode(n.Name),
                status,
                pingText,
                speedText,
                sampled ? n.Reliability.ToString("P1") : "—",
                n.Alive ? n.Score.ToString("0.0") : "—",
                n.FailStreak,
                q);
            row.Tag = n.Name;
            if (string.Equals(n.Name, selectedId, StringComparison.Ordinal))
                restoredSelection = index - 1;

            var rowToolTip =
                $"{UiText.DisplayNode(n.Name)} | status={(n.Alive ? "доступна" : "недоступна")} | ping={pingText} | " +
                $"speed={speedText} | reliability={n.Reliability:P0} | score={(n.Alive ? n.Score.ToString("0.#") : "—")} | " +
                $"fail={n.FailStreak} | quarantine={q}";
            foreach (DataGridViewCell cell in row.Cells)
                cell.ToolTipText = rowToolTip;

            if (n.Name == s.CurrentNode)
            {
                row.DefaultCellStyle.BackColor = Color.FromArgb(47, 78, 120);
                row.DefaultCellStyle.Font = _boldGridFont;
            }
            else if (n.Quarantined)
                row.DefaultCellStyle.ForeColor = Color.FromArgb(238, 157, 83);
            else if (!n.Alive)
                row.DefaultCellStyle.ForeColor = Color.FromArgb(224, 92, 92);
        }
        _diagNodes.Rows.Clear();
        if (rows.Length > 0) _diagNodes.Rows.AddRange(rows);
        // Rebuilding diagnostic rows while a user reads their failure history
        // must neither scroll to the first entry nor select a different node.
        _diagNodes.ClearSelection();
        if (restoredSelection >= 0)
            _diagNodes.Rows[restoredSelection].Selected = true;
        if (firstIndex >= 0 && _diagNodes.Rows.Count > 0 && _diagNodes.IsHandleCreated)
        {
            var found = !string.IsNullOrWhiteSpace(firstId)
                ? _diagNodes.Rows.Cast<DataGridViewRow>()
                    .FirstOrDefault(row => string.Equals(row.Tag as string, firstId, StringComparison.Ordinal))?.Index
                : null;
            try
            {
                _diagNodes.FirstDisplayedScrollingRowIndex =
                    found ?? Math.Min(firstIndex, _diagNodes.Rows.Count - 1);
            }
            catch (InvalidOperationException) { }
        }
        }
        finally { _diagNodes.ResumeLayout(false); }
    }

    private void RefreshSettingsEditors()
    {
        if (_settingsSummary.Columns.Count == 0 || _settingsAll.Columns.Count == 0) return;
        var allRow = _settingsAll.FirstDisplayedScrollingRowIndex;
        _loadingSettingsEditors = true;
        try
        {
            _speedSettingsHelp = SpeedExplanation(_settingsDirty ? _settingsDraft.Preview(_engine.Config) : _engine.Config);
            PopulateSimpleSettings();
            PopulateAllSettings();
        }
        finally
        {
            _loadingSettingsEditors = false;
        }
        RefreshSettingCount();
        if (allRow >= 0 && _settingsAll.RowCount > 0)
            _settingsAll.FirstDisplayedScrollingRowIndex = Math.Min(allRow, _settingsAll.RowCount - 1);
        UpdateSettingsState();
    }

    private void ShowAllSettingMatches()
    {
        if (!_offerAllSettings || _settingsTabs == null) return;
        _settingsCategory.SelectedIndex = 0;
        _settingsTabs.SelectTab(1);
    }

    private void RefreshSettingCount()
    {
        bool quick = _settingsTabs?.SelectedIndex == 0;
        var count = quick ? _settingsSummary.RowCount : _settingsAll.RowCount;
        var all = AllSettingFields();
        int total = quick ? QuickSettingNames.Length : all.Count();
        int matches = quick && count == 0 ? all.Count(pd => MatchesSettingFilter(pd, simpleMode: true)) : 0;
        _offerAllSettings = matches > 0;
        _settingsFilterCount.Text = _offerAllSettings ? $"0/{total} · Все ({matches}) →" : $"{count}/{total}";
        _settingsFilterCount.Cursor = _offerAllSettings ? Cursors.Hand : Cursors.Default;
        _settingsFilterCount.ForeColor = _offerAllSettings ? Color.LightSkyBlue : Muted;
        SetTipIfChanged(_settingsFilterCount, _offerAllSettings
            ? "В быстрых настройках совпадений нет. Нажмите здесь или Enter в строке поиска, чтобы открыть все совпадения без фильтра разделов."
            : $"На открытой вкладке найдено {count} из {total} параметров.");
    }

    // Exercise real WinForms text-change/category-change wiring in the
    // existing isolated Windows STA UI test, without saving a single setting.
    internal bool ExerciseSettingsFiltersForSelfTest()
    {
        if (_settingsSearch.IsDisposed || _settingsAll.Columns.Count == 0 ||
            _settingsSummary.Columns.Count == 0) return false;
        var originalQuery = _settingsSearch.Text;
        var originalCategory = _settingsCategory.SelectedIndex;
        var originalDirty = _settingsDirty;
        try
        {
            _settingsSearch.Clear();
            _settingsCategory.SelectedIndex = 0;
            _settingsFilterTimer.Stop();
            RefreshSettingsEditors();
            var initialCount = _settingsAll.Rows.Count;
            if (_settingsTabs is null) return false;
            var tab = _settingsTabs.SelectedIndex;
            try
            {
                _settingsTabs.SelectTab(0);
                if (_settingsFilterCount.Text != $"{QuickSettingNames.Length}/{QuickSettingNames.Length}") return false;
                _settingsSearch.Text = "SpeedAbsoluteMinMbps";
                _settingsFilterTimer.Stop();
                RefreshSettingsEditors();
                if (_settingsSummary.RowCount != 0 || !_offerAllSettings) return false;
                ShowAllSettingMatches();
                if (_settingsFilterCount.Text != $"1/{initialCount}") return false;
            }
            finally { _settingsTabs.SelectTab(tab); }
            if (initialCount <= 1) return false;
            _settingsSearch.Text = "__watchdog_no_such_setting_9D5F__";
            _settingsFilterTimer.Stop();
            RefreshSettingsEditors();
            if (_settingsAll.Rows.Count != 0 || _settingsSummary.Rows.Count != 0)
                return false;
            _settingsSearch.Text = "FailScansToSwitch";
            _settingsFilterTimer.Stop();
            RefreshSettingsEditors();
            if (!_settingsSummary.Rows.Cast<DataGridViewRow>()
                    .Any(row => string.Equals(row.Tag as string, "FailScansToSwitch",
                        StringComparison.OrdinalIgnoreCase)) ||
                !_settingsAll.Rows.Cast<DataGridViewRow>()
                    .Any(row => string.Equals(row.Tag as string, "FailScansToSwitch",
                        StringComparison.OrdinalIgnoreCase)))
                return false;
            _settingsSearch.Clear();
            _settingsFilterTimer.Stop();
            RefreshSettingsEditors();
            if (_settingsCategory.Items.Count > 1)
            {
                _settingsCategory.SelectedIndex = 1;
                var selectedCategory = _settingsCategory.SelectedItem as string;
                if (_settingsAll.Rows.Count == 0 ||
                    _settingsAll.Rows.Cast<DataGridViewRow>().Any(row =>
                        !string.Equals(Convert.ToString(row.Cells[0].Value),
                            selectedCategory, StringComparison.CurrentCultureIgnoreCase)))
                    return false;
            }
            return _settingsDirty == originalDirty;
        }
        finally
        {
            _settingsCategory.SelectedIndex = originalCategory < 0 ? 0 : originalCategory;
            _settingsSearch.Text = originalQuery;
            _settingsFilterTimer.Stop();
            RefreshSettingsEditors();
        }
    }

    private bool MatchesSettingFilter(PropertyDescriptor pd, bool simpleMode)
    {
        if (!simpleMode && _settingsCategory.SelectedItem is string category &&
            category != "Все разделы" &&
            !category.Equals(pd.Category, StringComparison.CurrentCultureIgnoreCase))
            return false;
        var term = _settingsSearch.Text.Trim();
        return term.Length == 0 ||
            new[] { pd.Name, pd.DisplayName, pd.Category, pd.Description }
                .Any(field => field?.Contains(term, StringComparison.CurrentCultureIgnoreCase) == true);
    }

    private void ConfigureSettingsGrid(DataGridView grid, bool simpleMode)
    {
        SetupGrid(grid);
        StyleGridEditors(grid);
        grid.Dock = DockStyle.Fill;
        grid.ReadOnly = false;
        grid.EditMode = DataGridViewEditMode.EditProgrammatically;
        grid.SelectionMode = DataGridViewSelectionMode.CellSelect;
        grid.MultiSelect = false;
        // DarkGridHost owns the vertical scroll bar and keeps it in the
        // native dark palette. Do not enable DataGridView's light scrollbar.
        grid.ScrollBars = ScrollBars.None;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
        grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
        grid.RowTemplate.Height = simpleMode ? 30 : 32;
        grid.DefaultCellStyle.WrapMode = DataGridViewTriState.False;
        grid.DefaultCellStyle.Padding = new Padding(4, 0, 4, 0);
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        grid.ColumnHeadersHeight = 32;

        if (simpleMode)
        {
            grid.Columns.Add("Parameter", "Параметр");
            grid.Columns.Add("Value", "Значение");
            grid.Columns.Add("Description", "Что это значит");
            grid.Columns[0].AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
            grid.Columns[0].Width = 260;
            grid.Columns[0].MinimumWidth = 180;
            grid.Columns[1].AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
            grid.Columns[1].Width = 200;
            grid.Columns[1].MinimumWidth = 130;
            grid.Columns[2].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            grid.Columns[2].MinimumWidth = 240;
            grid.Columns[0].ReadOnly = true;
            grid.Columns[2].ReadOnly = true;
        }
        else
        {
            grid.Columns.Add("Category", "Раздел");
            grid.Columns.Add("Parameter", "Параметр");
            grid.Columns.Add("Value", "Значение");
            grid.Columns.Add("Description", "Что это значит");
            grid.Columns[0].AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
            grid.Columns[0].Width = 155;
            grid.Columns[0].MinimumWidth = 110;
            grid.Columns[1].AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
            grid.Columns[1].Width = 245;
            grid.Columns[1].MinimumWidth = 170;
            grid.Columns[2].AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
            grid.Columns[2].Width = 190;
            grid.Columns[2].MinimumWidth = 125;
            grid.Columns[3].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            grid.Columns[3].MinimumWidth = 220;
            grid.Columns[0].ReadOnly = true;
            grid.Columns[1].ReadOnly = true;
            grid.Columns[3].ReadOnly = true;
        }

        // Use the grid's real client width, not the outer Form width.
        grid.SizeChanged += (_, _) => FitSettingsColumns(grid, simpleMode);
        FitSettingsColumns(grid, simpleMode);

        // Defer editor creation until mouse/keyboard event dispatch completes.
        // F2 and Enter provide a discoverable keyboard alternative.
        void ActivateEditor(int rowIndex)
        {
            if (rowIndex < 0 || rowIndex >= grid.Rows.Count) return;
            var propertyNameAtClick = grid.Rows[rowIndex].Tag as string;
            if (string.IsNullOrWhiteSpace(propertyNameAtClick)) return;
            var valueColumn = simpleMode ? 1 : 2;
            try
            {
                grid.BeginInvoke((Action)(() =>
                {
                    if (grid.IsDisposed || IsDisposed || Disposing ||
                        _currentPage != "settings" || rowIndex >= grid.Rows.Count) return;
                    // An asynchronous search/filter refresh must never
                    // silently change which setting the user is editing.
                    if (!string.Equals(grid.Rows[rowIndex].Tag as string,
                            propertyNameAtClick, StringComparison.Ordinal)) return;
                    try
                    {
                        if (simpleMode || grid.Rows[rowIndex].Cells[valueColumn] is DataGridViewComboBoxCell)
                            BeginInlineSettingEdit(grid, rowIndex, valueColumn);
                        else OpenSettingEditor(grid, rowIndex, valueColumn, valueColumn);
                    }
                    catch (Exception ex) { _log.Error("SETTINGS-UI", "Editor failed: " + ex); }
                }));
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            { _log.Warn("SETTINGS-UI", "Editor could not be queued: " + ex.Message); }
        }
        grid.CellClick += (_, e) =>
        {
            var valueColumn = simpleMode ? 1 : 2;
            if (e.ColumnIndex != valueColumn || e.RowIndex < 0 ||
                e.RowIndex >= grid.Rows.Count) return;
            var rowIndex = e.RowIndex;
            if (!simpleMode && grid.Rows[rowIndex].Cells[valueColumn] is not DataGridViewComboBoxCell) return;
            var propertyAtClick = grid.Rows[rowIndex].Tag as string;
            if (string.IsNullOrWhiteSpace(propertyAtClick)) return;
            // CellClick fires during DataGridView's own focus/selection code.
            // Opening the native editor in BeginInvoke avoids reentrant edits,
            // while still presenting the dropdown after the FIRST click.
            try
            {
                grid.BeginInvoke((Action)(() =>
                {
                    if (grid.IsDisposed || grid.Disposing || IsDisposed || Disposing ||
                        _currentPage != "settings" || rowIndex >= grid.Rows.Count ||
                        !string.Equals(grid.Rows[rowIndex].Tag as string,
                            propertyAtClick, StringComparison.Ordinal)) return;
                    BeginInlineSettingEdit(grid, rowIndex, valueColumn);
                }));
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            { _log.Warn("SETTINGS-UI", "Quick editor could not be queued: " + ex.Message); }
        };
        grid.CellDoubleClick += (_, e) =>
        {
            if (!simpleMode && e.ColumnIndex == 2 && e.RowIndex >= 0 &&
                grid.Rows[e.RowIndex].Cells[2] is not DataGridViewComboBoxCell) ActivateEditor(e.RowIndex);
        };
        grid.KeyDown += (_, e) =>
        {
            if (e.Modifiers != Keys.None || e.KeyCode is not (Keys.Enter or Keys.F2) ||
                grid.CurrentCell is null || grid.IsCurrentCellInEditMode) return;
            if (simpleMode)
                BeginInlineSettingEdit(grid, grid.CurrentCell.RowIndex, 1);
            else
                ActivateEditor(grid.CurrentCell.RowIndex);
            e.Handled = true;
            e.SuppressKeyPress = true;
        };
        {
            grid.CurrentCellDirtyStateChanged += (_, _) =>
            {
                if (!grid.IsCurrentCellDirty || grid.CurrentCell is not DataGridViewComboBoxCell) return;
                try
                {
                    grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
                    grid.EndEdit();
                }
                catch (Exception ex)
                {
                    _log.Warn("SETTINGS-UI", "Inline selector could not commit: " + ex.Message);
                }
            };
            grid.EditingControlShowing += (_, e) =>
            {
                if (e.Control is ComboBox combo)
                {
                    combo.DropDownStyle = ComboBoxStyle.DropDownList;
                    // Native dropdown replaces modal selection on first click.
                    grid.BeginInvoke((Action)(() =>
                    {
                        if (!grid.IsDisposed && !combo.IsDisposed &&
                            grid.IsCurrentCellInEditMode && ReferenceEquals(grid.EditingControl, combo)) combo.DroppedDown = true;
                    }));
                }
            };
            grid.CellBeginEdit += (_, _) =>
            {
                if (_saveSettings != null) _saveSettings.Enabled = true;
                if (_discardSettings != null) _discardSettings.Enabled = true;
            };
            grid.CellEndEdit += (_, e) => CommitInlineSettingEdit(grid, e.RowIndex, e.ColumnIndex);
            grid.CellEndEdit += (_, _) =>
            {
                if (!_loadingSettingsEditors && !IsDisposed && !Disposing) UpdateSettingsState();
            };
        }
        grid.AccessibleName = simpleMode ? "Быстрые настройки Watchdog" : "Все настройки Watchdog";
        grid.AccessibleDescription = simpleMode
            ? "Выберите значение одним кликом. Enter подтверждает ввод в черновик, Escape отменяет. Смена профиля сохраняется сразу."
            : "Списки: один клик по значению. Другие параметры: Enter или F2. Escape отменяет редактирование.";
        grid.DataError += (_, e) => { e.ThrowException = false; _log.Warn("SETTINGS-UI", "DataGridView edit error: " + e.Exception?.Message); };
        // Settings tables use bound-by-row cells (VirtualMode=false), therefore
        // CellToolTipTextNeeded is not guaranteed to fire. SetupGrid's custom
        // ToolTip reads each cell.ToolTipText directly; AddConfigRow populates it
        // with the complete, untruncated property description.
        grid.CellMouseEnter += (_, e) =>
        {
            if (_toolTipsShuttingDown || IsDisposed || Disposing || grid.IsDisposed ||
                grid.Disposing || !grid.IsHandleCreated || !Visible || !ContainsFocus ||
                e.RowIndex < 0 || e.ColumnIndex < 0 ||
                e.RowIndex >= grid.Rows.Count || e.ColumnIndex >= grid.Columns.Count) return;
            var row = grid.Rows[e.RowIndex];
            var descIndex = simpleMode ? 2 : 3;
            var description = Convert.ToString(row.Cells[descIndex].Value) ?? "";
            var full = Convert.ToString(row.Cells[e.ColumnIndex].Value) ?? "";
            ScheduleGridTip(grid, e.RowIndex, e.ColumnIndex, e.ColumnIndex == descIndex ? description :
                string.IsNullOrWhiteSpace(description) ? full : full + Environment.NewLine + description);
        };
    }

    // Long explanations live in the tooltips even when the last column is
    // hidden. Name/value columns always fill the actual viewport.
    private void FitSettingsColumns(DataGridView grid, bool simpleMode)
    {
        if (grid.IsDisposed || grid.Columns.Count < (simpleMode ? 3 : 4) ||
            grid.ClientSize.Width < LogicalToDeviceUnits(250)) return;
        int Px(int value) => LogicalToDeviceUnits(value);
        var available = grid.ClientSize.Width - SystemInformation.VerticalScrollBarWidth;
        if (simpleMode)
        {
            var showHelp = available >= Px(780);
            grid.Columns[2].Visible = showHelp;
            grid.Columns[0].MinimumWidth = Px(115);
            grid.Columns[1].MinimumWidth = Px(100);
            grid.Columns[2].MinimumWidth = Px(125);
            grid.Columns[0].FillWeight = showHelp ? 34 : 62;
            grid.Columns[1].FillWeight = showHelp ? 25 : 38;
            grid.Columns[2].FillWeight = 41;
        }
        else
        {
            var showGroup = available >= Px(690);
            var showHelp = available >= Px(935);
            grid.Columns[0].Visible = showGroup;
            grid.Columns[3].Visible = showHelp;
            grid.Columns[0].MinimumWidth = Px(90);
            grid.Columns[1].MinimumWidth = Px(115);
            grid.Columns[2].MinimumWidth = Px(100);
            grid.Columns[3].MinimumWidth = Px(135);
            grid.Columns[0].FillWeight = 19;
            grid.Columns[1].FillWeight = showGroup ? (showHelp ? 30 : 52) : 62;
            grid.Columns[2].FillWeight = showGroup ? (showHelp ? 20 : 29) : 38;
            grid.Columns[3].FillWeight = 31;
        }
        foreach (DataGridViewColumn column in grid.Columns)
            column.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
    }

    private static readonly string[] QuickSettingNames =
    [
        "Preset", "LatencyScanIntervalSec", "FailScansToSwitch", "FailureQuarantineSec", "ReentryHoldSec",
        "SpeedTestEnabled", "HistoryRetentionDays", "TrafficWebSocketEnabled", "AutoCheckUpdates", "CloseOldConnectionsOnSwitch"
    ];

    private void PopulateSimpleSettings()
    {
        _settingsSummary.Rows.Clear();
        var props = TypeDescriptor.GetProperties(_engine.Config);
        foreach (var name in QuickSettingNames)
        {
            var pd = props.Find(name, ignoreCase: false);
            if (pd == null || !pd.IsBrowsable || !MatchesSettingFilter(pd, simpleMode: true)) continue;
            AddConfigRow(_settingsSummary, pd, simpleMode: true);
        }
    }

    private IEnumerable<PropertyDescriptor> AllSettingFields() => TypeDescriptor.GetProperties(_engine.Config)
        .Cast<PropertyDescriptor>()
        .Where(p => p.IsBrowsable && !p.IsReadOnly &&
            p.Name is not ("ShowSwitchNotifications" or "ShowProviderNotifications" or "EnableTrueGlobalModeButton"));

    private void PopulateAllSettings()
    {
        _settingsAll.Rows.Clear();
        var props = AllSettingFields()
            .OrderBy(p => p.Category, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(p => p.DisplayName, StringComparer.CurrentCultureIgnoreCase);

        foreach (var pd in props)
            if (MatchesSettingFilter(pd, simpleMode: false))
                AddConfigRow(_settingsAll, pd, simpleMode: false);
    }

    private void AddConfigRow(DataGridView grid, PropertyDescriptor pd, bool simpleMode)
    {
        var value = _settingsDraft.Read(_engine.Config, pd);
        var display = DisplaySettingValue(pd.Name, value);
        var description = SettingDescription(pd);
        var rowIndex = simpleMode
            ? grid.Rows.Add(pd.DisplayName, display, description)
            : grid.Rows.Add(pd.Category, pd.DisplayName, display, description);

        var row = grid.Rows[rowIndex];
        row.Tag = pd.Name;
        var valueColumn = simpleMode ? 1 : 2;

        var isSecret = pd.Name.Equals("Secret", StringComparison.Ordinal);
        DataGridViewCell editor;
        if (!isSecret && (pd.PropertyType == typeof(bool) || pd.Name == "Preset"))
        {
            var combo = new DataGridViewComboBoxCell
            {
                DisplayStyle = DataGridViewComboBoxDisplayStyle.DropDownButton,
                FlatStyle = FlatStyle.Flat
            };
            var options = pd.Name == "Preset"
                ? _engine.Config.Presets.Keys.Select(UiText.FriendlyPreset).Distinct().ToArray()
                : new[] { "Включено", "Выключено" };
            combo.Items.AddRange(options.Cast<object>().ToArray());
            combo.Value = display;
            editor = combo;
        }
        else
        {
            editor = new DataGridViewTextBoxCell
            {
                Value = isSecret
                    ? (string.IsNullOrWhiteSpace(Convert.ToString(value)) ? "(не задан)" : "••••••••••")
                    : display
            };
        }
        editor.Style.BackColor = DarkUiPalette.Surface2;
        editor.Style.ForeColor = isSecret ? Muted : _settingsDraft.Contains(pd.Name) ? Color.SandyBrown : DarkUiPalette.Text;
        editor.Style.SelectionBackColor = DarkUiPalette.Hover;
        editor.Style.SelectionForeColor = Color.White;

        // WinForms forbids setting DataGridViewCell.ReadOnly before the cell belongs to a row.
        // Attach the cell first, then mark the API secret read-only.
        row.Cells[valueColumn] = editor;
        editor.ReadOnly = isSecret || (!simpleMode && editor is not DataGridViewComboBoxCell);
        // The quick-settings tab supports native per-cell editors.
        // Full settings retain the original modal for advanced/complex fields.

        foreach (DataGridViewCell cell in row.Cells)
            cell.ToolTipText = description;
    }

    private static string DisplaySettingValue(string propertyName, object? value)
    {
        if (propertyName.Equals("Preset", StringComparison.Ordinal))
            return UiText.FriendlyPreset(Convert.ToString(value) ?? "Balanced");
        if (value is bool b) return b ? "Включено" : "Выключено";
        if (value is double d) return d.ToString("0.###", CultureInfo.CurrentCulture);
        return Convert.ToString(value, CultureInfo.CurrentCulture) ?? "";
    }

    // One-click in-grid editor for the nine common settings. Keep the old
    // modal editor for advanced properties, where complex input needs context.
    private void BeginInlineSettingEdit(DataGridView grid, int rowIndex, int valueColumn)
    {
        if (_loadingSettingsEditors || _settingsEditorOpen || grid.IsDisposed ||
            grid.Disposing || rowIndex < 0 || rowIndex >= grid.Rows.Count ||
            valueColumn < 0 || valueColumn >= grid.Columns.Count) return;
        var cell = grid.Rows[rowIndex].Cells[valueColumn];
        if (cell.ReadOnly || grid.ReadOnly || !grid.Visible) return;
        try
        {
            grid.CurrentCell = cell;
            if (!grid.IsCurrentCellInEditMode)
                grid.BeginEdit(true);
        }
        catch (Exception ex)
        {
            _log.Warn("SETTINGS-UI", "Inline editor could not start: " + ex.Message);
        }
    }

    private void CommitInlineSettingEdit(DataGridView grid, int rowIndex, int valueColumn)
    {
        if (_loadingSettingsEditors || _settingsEditorOpen || IsDisposed || Disposing ||
            grid.IsDisposed || grid.Disposing || valueColumn != (ReferenceEquals(grid, _settingsSummary) ? 1 : 2) ||
            rowIndex < 0 || rowIndex >= grid.Rows.Count) return;
        if (grid.Rows[rowIndex].Tag is not string propertyName) return;
        var pd = TypeDescriptor.GetProperties(_engine.Config).Find(propertyName, ignoreCase: false);
        if (pd is null || pd.IsReadOnly || propertyName == "Secret") return;

        var raw = Convert.ToString(grid.Rows[rowIndex].Cells[valueColumn].Value,
            CultureInfo.CurrentCulture) ?? "";
        if (string.Equals(raw, DisplaySettingValue(propertyName, _settingsDraft.Read(_engine.Config, pd)),
                StringComparison.CurrentCulture)) return;

        if (!TryConvertSettingValue(pd, raw, out var value, out var error))
        {
            _log.Warn("SETTINGS-UI", "Invalid inline setting " + propertyName + ": " + error);
            WatchdogDialog.Show(this, error, "Некорректное значение",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            QueueSettingsGridRefresh();
            return;
        }

        try
        {
            EditSetting(pd, value);
            QueueSettingsGridRefresh();
        }
        catch (Exception ex)
        {
            _log.Error("SETTINGS", "Inline edit failed for " + propertyName + ": " + ex);
            WatchdogDialog.Show(this, ex.Message, "Настройки",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            QueueSettingsGridRefresh();
        }
    }

    private void QueueSettingsGridRefresh()
    {
        // CellEndEdit occurs inside DataGridView edit termination. Clearing or
        // rebuilding rows synchronously there can invalidate its active cell.
        if (IsDisposed || Disposing || !IsHandleCreated) return;
        try
        {
            BeginInvoke((Action)(() =>
            {
                if (!IsDisposed && !Disposing && !_loadingSettingsEditors &&
                    !_settingsSummary.IsCurrentCellInEditMode && !_settingsAll.IsCurrentCellInEditMode)
                    RefreshSettingsEditors();
            }));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            _log.Warn("SETTINGS-UI", "Deferred inline refresh unavailable: " + ex.Message);
        }
    }

    private void OpenSettingEditor(DataGridView grid, int rowIndex, int columnIndex, int valueColumn, Action<Form>? onDialogShownForSelfTest = null)
    {
        if (rowIndex < 0 || columnIndex != valueColumn || rowIndex >= grid.Rows.Count ||
            _loadingSettingsEditors || _settingsEditorOpen) return;
        if (grid.Rows[rowIndex].Tag is not string propertyName) return;
        var pd = TypeDescriptor.GetProperties(_engine.Config).Find(propertyName, ignoreCase: false);
        if (pd is null || pd.IsReadOnly || propertyName == "Secret") return;

        _settingsEditorOpen = true;
        _uiHang.MarkOperation("Settings editor: " + propertyName);
        try
        {
            using var dialog = new Form
            {
                Text = "Изменить: " + pd.DisplayName,
                // Sizable and DPI-aware: long descriptions must wrap rather than
                // disappear behind a fixed 66px label at 125-200% display scale.
                ClientSize = new Size(650, 350), MinimumSize = new Size(520, 330),
                StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.Sizable,
                MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false,
                BackColor = Surface, ForeColor = TextColor, Font = Font,
                AutoScaleMode = AutoScaleMode.Dpi
            };
            DarkTitleBar.Apply(dialog);
            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
                Padding = new Padding(16), BackColor = Surface
            };
            // Give the explanation the remaining client area at every DPI.
            // Editor and action row retain fixed logical heights after scaling.
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));
            dialog.Controls.Add(layout);
            var description = new Label
            {
                Text = SettingDescription(pd), Dock = DockStyle.Fill, AutoEllipsis = false,
                AutoSize = false, Padding = new Padding(4, 4, 4, 4),
                ForeColor = Muted, TextAlign = ContentAlignment.TopLeft
            };
            // Text is never intentionally truncated; tooltips preserve long
            // explanations on unexpectedly small displays or custom font sizes.
            Tip(description, description.Text);
            layout.Controls.Add(description, 0, 0);

            Control editor;
            if (pd.Name == "Preset" || pd.PropertyType == typeof(bool))
            {
                var select = new ComboBox
                {
                    Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList,
                    BackColor = Surface2, ForeColor = TextColor, FlatStyle = FlatStyle.Flat
                };
                if (pd.Name == "Preset")
                {
                    var options = UiText.PresetOptions(_engine.Config.Presets.Keys.OrderBy(x => x));
                    select.Items.AddRange(options.Cast<object>().ToArray());
                    select.SelectedItem = options.FirstOrDefault(x => string.Equals(x.Key,
                        _engine.Config.Preset, StringComparison.OrdinalIgnoreCase));
                }
                else
                {
                    select.Items.AddRange(new object[] { "Включено", "Выключено" });
                    select.SelectedItem = DisplaySettingValue(propertyName, _settingsDraft.Read(_engine.Config, pd));
                }
                editor = select;
            }
            else
            {
                editor = new TextBox
                {
                    Dock = DockStyle.Top, Text = DisplaySettingValue(propertyName, _settingsDraft.Read(_engine.Config, pd)),
                    BackColor = Surface2, ForeColor = TextColor, BorderStyle = BorderStyle.FixedSingle
                };
            }
            if (IsSpeedThreshold(pd.Name) && editor is TextBox input)
            {
                var preview = _settingsDraft.Preview(_engine.Config);
                input.TextChanged += (_, _) =>
                {
                    if (!TryConvertSettingValue(pd, input.Text, out var value, out var conversionError))
                    {
                        description.Text = conversionError;
                        Tip(description, description.Text);
                        return;
                    }
                    pd.SetValue(preview, value);
                    preview.Normalize();
                    description.Text = Equals(pd.GetValue(preview), value)
                        ? "Пример для введённого значения. " + SpeedExplanation(preview)
                        : $"Значение вне диапазона. Допустимый вариант — {pd.GetValue(preview)}.";
                    Tip(description, description.Text);
                };
            }
            layout.Controls.Add(editor, 0, 1);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            var apply = Btn(pd.Name == "Preset" ? "Сменить профиль" : "В черновик");
            apply.DialogResult = DialogResult.OK;
            var cancel = Btn("Отмена");
            cancel.DialogResult = DialogResult.Cancel;
            actions.Controls.Add(apply);
            actions.Controls.Add(cancel);
            var help = UiHelp.ForDialog(dialog);
            UiHelp.Set(help, apply, pd.Name == "Preset" ? "Сразу сохраняет профиль." : "Добавляет значение в черновик до нажатия «Сохранить».");
            UiHelp.Set(help, cancel, "Закрывает редактор и сохраняет прежнее значение.");
            layout.Controls.Add(actions, 0, 2);
            dialog.AcceptButton = apply;
            dialog.CancelButton = cancel;
            if (onDialogShownForSelfTest is not null)
                dialog.Shown += (_, _) => onDialogShownForSelfTest(dialog);

            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            // UiOption carries an invariant config key; translated display text
            // must never be reverse-parsed into persisted settings.
            var raw = editor is ComboBox c
                ? c.SelectedItem is UiOption option ? option.Key : Convert.ToString(c.SelectedItem) ?? ""
                : editor.Text;
            if (!TryConvertSettingValue(pd, raw, out var converted, out var error))
            {
                WatchdogDialog.Show(this, error, "Некорректное значение", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            try
            {
                EditSetting(pd, converted);
                RefreshSettingsEditors();
            }
            catch (Exception ex)
            {
                _log.Error("SETTINGS", ex.ToString());
                WatchdogDialog.Show(this, ex.Message, "Настройки", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        finally { _settingsEditorOpen = false; }
    }

    private bool TryConvertSettingValue(PropertyDescriptor pd, string raw, out object? value, out string error)
    {
        value = null;
        error = "";

        if (pd.Name.Equals("Preset", StringComparison.Ordinal))
        {
            var match = _engine.Config.Presets.Keys.FirstOrDefault(x =>
                x.Equals(raw, StringComparison.OrdinalIgnoreCase) ||
                UiText.FriendlyPreset(x).Equals(raw, StringComparison.CurrentCultureIgnoreCase));
            if (match == null)
            {
                error = "Выбери профиль из выпадающего списка.";
                return false;
            }
            value = match;
            return true;
        }

        if (pd.PropertyType == typeof(bool))
        {
            if (raw.Equals("Включено", StringComparison.CurrentCultureIgnoreCase) || raw.Equals("True", StringComparison.OrdinalIgnoreCase))
            {
                value = true;
                return true;
            }
            if (raw.Equals("Выключено", StringComparison.CurrentCultureIgnoreCase) || raw.Equals("False", StringComparison.OrdinalIgnoreCase))
            {
                value = false;
                return true;
            }
            error = "Для этого параметра выбери «Включено» или «Выключено».";
            return false;
        }

        if (pd.PropertyType == typeof(int))
        {
            if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.CurrentCulture, out var i) ||
                int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out i))
            {
                value = i;
                return true;
            }
            error = "Нужно целое число.";
            return false;
        }

        if (pd.PropertyType == typeof(double))
        {
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.CurrentCulture, out var d) ||
                double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
            {
                if (!double.IsFinite(d) || (pd.Name is "SpeedAbsoluteMinMbps" or "SpeedRecoveryMinMbps") && d < 0)
                {
                    error = "Введите конечное число. Порог скорости не может быть отрицательным.";
                    return false;
                }
                value = d;
                return true;
            }
            error = "Нужно число. Можно использовать запятую или точку как десятичный разделитель.";
            return false;
        }

        if (pd.PropertyType == typeof(string))
        {
            value = raw;
            return true;
        }

        try
        {
            value = pd.Converter.ConvertFromString(null, CultureInfo.CurrentCulture, raw);
            return true;
        }
        catch
        {
            error = "Это значение не удалось преобразовать к нужному типу.";
            return false;
        }
    }

    private void EditSetting(PropertyDescriptor pd, object? value)
    {
        if (pd.Name == "Preset") _engine.ChangePreset((string)value!);
        else _settingsDraft.Set(_engine.Config, pd, value);
    }

    private string SettingDescription(PropertyDescriptor pd)
    {
        string prefix = _settingsDraft.Contains(pd.Name) ? "Черновик. " : "";
        if (IsSpeedThreshold(pd.Name)) return prefix + _speedSettingsHelp;
        if (pd.Name == "SpeedTestEnabled") return prefix + pd.Description + " " + _speedSettingsHelp;
        return prefix + pd.Description;
    }

    private static bool IsSpeedThreshold(string name) =>
        name is "SpeedBadRelative" or "SpeedBadRoundsToSwitch" or "SpeedAbsoluteMinMbps" or
            "SpeedCandidateMinGainRatio" or "SpeedRecoveryMinMbps" or "SpeedTestTimeoutSec";

    private static string SpeedExplanation(AppConfig c)
    {
        const double baseline = 100, measured = 40;
        double relative = baseline * c.SpeedBadRelative;
        double required = Math.Max(c.SpeedRecoveryMinMbps, measured * c.SpeedCandidateMinGainRatio);
        string reason = (measured < c.SpeedAbsoluteMinMbps, measured < relative) switch
        {
            (true, true) => "сработают оба порога",
            (true, false) => "сработает абсолютный порог",
            (false, true) => "сработает относительный порог",
            _ => "падение не засчитается"
        };
        return $"Общий лимит {c.SpeedTestTimeoutSec} с, активный ручной замер до {Math.Min(8, c.SpeedTestTimeoutSec)} с. " +
            "«Максимальная скорость» и «Сбалансированный» учитывают надёжные замеры. " +
            $"Падение — ниже {c.SpeedAbsoluteMinMbps:0.###} Мбит/с или ниже {c.SpeedBadRelative * 100:0.##}% базы от 20 Мбит/с при том же источнике. " +
            $"Подтверждений подряд — {c.SpeedBadRoundsToSwitch}. Пример 100 → 40 Мбит/с — {reason} " +
            $"(относительная граница {relative:0.##}). При подтверждении для замены нужно ≥ {required:0.##} Мбит/с " +
            $"(большее из {c.SpeedRecoveryMinMbps:0.##} и 40 × {c.SpeedCandidateMinGainRatio:0.###}).";
    }

    private static bool SpeedExplanationSelfTest()
    {
        var help = SpeedExplanation(new AppConfig { SpeedAbsoluteMinMbps = 1 });
        return help.Contains("сработает относительный порог") && help.Contains("≥ 60 Мбит/с") &&
            help.Contains("до 8 с");
    }

    private async Task SaveSettingsDraftAsync()
    {
        if (_settingsLayout is null || !_settingsLayout.Enabled ||
            (_settingsSummary.IsCurrentCellInEditMode && !_settingsSummary.EndEdit()) ||
            (_settingsAll.IsCurrentCellInEditMode && !_settingsAll.EndEdit()) || !_settingsDirty) return;
        var changes = _settingsDraft.Changes.Select(edit =>
        {
            string delta = edit.Field.PropertyType == typeof(string) ? "текст изменён" :
                DisplaySettingValue(edit.Field.Name, edit.Field.GetValue(_engine.Config)) + " → " +
                DisplaySettingValue(edit.Field.Name, edit.Value);
            return $"• {edit.Field.DisplayName} — {delta}";
        });
        var restart = _settingsDraft.Contains("TrafficWebSocketEnabled") || _settingsDraft.Contains("MihomoLogWebSocketEnabled");
        var message = "Сохранить выбранные изменения?\r\n\r\n" + string.Join("\r\n", changes) +
            (restart ? "\r\n\r\nДля обновления телеметрии понадобится перезапуск." : "");
        if (WatchdogDialog.Show(this, message, "Сохранение настроек", MessageBoxButtons.YesNo,
            MessageBoxIcon.Question) != DialogResult.Yes) return;
        _settingsLayout.Enabled = false;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await _engine.WithConfigurationLockAsync(token =>
            {
                token.ThrowIfCancellationRequested();
                if (IsDisposed || Disposing || !_settingsDirty) return Task.FromResult(false);
                _settingsDraft.Apply(_engine.Config, next => next.Save());
                return Task.FromResult(true);
            }, limit.Token);
            if (IsDisposed || Disposing) return;
            _settingsRestartRequired |= restart;
            _uiTimer.Interval = Math.Max(500, _engine.Config.UiRefreshMs);
            RefreshSettingsEditors();
        }
        catch (Exception ex)
        {
            if (!IsDisposed && !Disposing)
                WatchdogDialog.Show(this, ex is OperationCanceledException ?
                    "Завершите смену маршрута и повторите сохранение. Черновик сохранён в окне." : ex.Message,
                    "Настройки", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally { if (!IsDisposed && !Disposing) _settingsLayout.Enabled = true; }
    }

    private void UpdateSettingsState()
    {
        if (_discardSettings != null) _discardSettings.Enabled = _settingsDirty;
        if (_saveSettings != null) _saveSettings.Enabled = _settingsDirty;
        if (_settingsDirty)
        {
            _settingsState.Text = $"● Черновик · {_settingsDraft.Count}";
            _settingsState.ForeColor = Color.FromArgb(238, 190, 70);
            Tip(_settingsState, "Нажмите «Сохранить», чтобы просмотреть и применить правки. Смена профиля и автозапуск применяются сразу.");
        }
        else if (_settingsRestartRequired)
        {
            _settingsState.Text = "● Нужен перезапуск";
            _settingsState.ForeColor = Color.FromArgb(238, 190, 70);
            Tip(_settingsState, "Настройки записаны, но изменения WebSocket-телеметрии вступят в силу после перезапуска Watchdog.");
        }
        else
        {
            _settingsState.Text = "● Сохранено";
            _settingsState.ForeColor = Color.FromArgb(71, 198, 113);
            Tip(_settingsState, "Текущие настройки записаны в config.json.");
        }
    }

    // Page navigation only changes the command band's visibility and the
    // workspace's top row. Do not remeasure every dashboard card, rebuild
    // column layouts and force four nested PerformLayout calls on every click.
    private void ApplyPageHeaderLayout()
    {
        if (_appliedMode == UiMode.Compact) return;
        int Px(int logical) => LogicalToDeviceUnits(logical);
        var narrow = ClientSize.Width < Px(1040);
        var headerTop = Px(narrow ? 100 : 98);
        var collapseQuick = _currentPage is
            "nodes" or "settings" or "connections" or "history" or "diag" or "logs" or "help" or "rules";
        var quickHeight = collapseQuick ? 0 : Px(112);
        if (_headerQuick.RowStyles[0].Height != Px(58))
            _headerQuick.RowStyles[0].Height = Px(58);
        // Visible can read false when the Form is hidden in the tray,
        // even if the child's local visibility flag is true. Always set
        // the intended state before the window is shown again.
        _headerQuick.Visible = !collapseQuick;
        // The initial header band is a Percent row. Switching only its
        // Height does nothing until WinForms changes the row to Absolute.
        // Keep the fast path identical to the former full layout geometry.
        if (_headerLayout.RowStyles[0].SizeType != SizeType.Absolute)
            _headerLayout.RowStyles[0].SizeType = SizeType.Absolute;
        if (_headerLayout.RowStyles[1].SizeType != SizeType.Absolute)
            _headerLayout.RowStyles[1].SizeType = SizeType.Absolute;
        if (_fullView.RowStyles.Count > 0 &&
            _fullView.RowStyles[0].SizeType != SizeType.Absolute)
            _fullView.RowStyles[0].SizeType = SizeType.Absolute;
        if (_headerLayout.RowStyles[0].Height != headerTop)
            _headerLayout.RowStyles[0].Height = headerTop;
        if (_headerLayout.RowStyles[1].Height != quickHeight)
            _headerLayout.RowStyles[1].Height = quickHeight;
        var headerHeight = headerTop + quickHeight + _header.Padding.Vertical;
        if (_fullView.RowStyles.Count > 0 &&
            _fullView.RowStyles[0].Height != headerHeight)
            _fullView.RowStyles[0].Height = headerHeight;
    }

    private void ApplyResponsiveLayout()
    {
        if (_appliedMode == UiMode.Compact) return;

        var w = Math.Max(1, ClientSize.Width);
        var h = Math.Max(1, ClientSize.Height);
        var layoutKey = (Width: w, Height: h, Dpi: DeviceDpi, Mode: _appliedMode);
        if (_lastResponsiveLayout == layoutKey) return;
        // These layout thresholds/sizes are authored in 96-DPI units.
        // Recalculate in physical pixels after monitor DPI switches.
        int Px(int logical) => LogicalToDeviceUnits(logical);
        var narrow = w < Px(1040);
        var veryNarrow = w < Px(860);

        // Full geometry update for resize/DPI/mode. Page-only navigation
        // instead takes the bounded ApplyPageHeaderLayout() fast path.
        ApplyPageHeaderLayout();

        var sidebarWidth = Px(w >= Px(1200) ? 224 : 184);
        if (_fullView.ColumnStyles.Count > 0 && _fullView.ColumnStyles[0].Width != sidebarWidth)
            _fullView.ColumnStyles[0].Width = sidebarWidth;

        foreach (var b in _navButtons.Values)
            b.MinimumSize = Size.Empty;

        // The 880x580 WinApp capture cut off Settings/Help while large mode
        // switches consumed space below the sidebar. Compact the navigation
        // at short heights; keep readable hit targets and fall back to scroll
        // for accessibility rather than clipping any item.
        var shortSidebar = h < Px(660);
        var sidebarModeHeight = shortSidebar ? 114 : 128;
        var navItemHeight = shortSidebar ? 22 : 28;
        var navItemGap = shortSidebar ? 4 : 6;
        // Keep full quick settings and icon tiles at every supported window size.
        var quickTilesHeight = shortSidebar ? 208 : w >= Px(1280) ? 290 : 238;
        if (_sideLayout.RowStyles.Count >= 4)
        {
            _sideLayout.RowStyles[2].SizeType = SizeType.Absolute;
            _sideLayout.RowStyles[2].Height = Px(quickTilesHeight);
            _sideLayout.RowStyles[3].SizeType = SizeType.Absolute;
            _sideLayout.RowStyles[3].Height = Px(sidebarModeHeight);
        }
        if (_modePanel.RowStyles.Count >= 4)
        {
            _modePanel.RowStyles[0].Height = Px(shortSidebar ? 19 : 21);
            for (var index = 1; index <= 3; index++)
                _modePanel.RowStyles[index].Height = Px(shortSidebar ? 29 : 34);
            // The button must fit the row after the 2px vertical margins.
            foreach (var button in _uiModeButtons.Values)
                button.MinimumSize = System.Drawing.Size.Empty;
        }
        foreach (var button in _navButtons.Values)
        {
            button.Height = Px(navItemHeight);
            button.Margin = new Padding(0, 0, 0, Px(navItemGap));
        }

        // Only scroll navigation if its actual button stack cannot fit.
        var visibleNav = _navButtons.Values.Count(x => x.Visible);
        var requiredNavHeight = visibleNav * Px(navItemHeight + navItemGap) + Px(4);
        var availableNavHeight = Math.Max(0, _sidebar.ClientSize.Height - Px(80 + quickTilesHeight + sidebarModeHeight));
        var navNeedsScroll = requiredNavHeight > availableNavHeight;
        _nav.AutoScroll = navNeedsScroll;
        if (!navNeedsScroll) _nav.AutoScrollPosition = Point.Empty;
        FitNavigationButtons();

        // Advanced Overview is data-first: metrics -> charts/events ->
        // explanations -> less-frequently-used dashboard shortcuts.
        // Previously duplicated status cards pushed both charts below the
        // fold on 880px and 1040px windows. Basic mode retains its teaching
        // order with the explanatory summary first.
        var dataFirst = _appliedMode == UiMode.Advanced;
        if (_dashboardSummary is not null && _dashboardMetrics is not null)
        {
            var summaryRow = dataFirst ? 2 : 0;
            var metricRow = dataFirst ? 0 : 1;
            var chartRow = dataFirst ? 1 : 2;
            if (_dashboardRoot.GetRow(_dashboardSummary) != summaryRow)
                _dashboardRoot.SetRow(_dashboardSummary, summaryRow);
            if (_dashboardRoot.GetRow(_dashboardMetrics) != metricRow)
                _dashboardRoot.SetRow(_dashboardMetrics, metricRow);
            if (_dashboardRoot.GetRow(_dashboardLower) != chartRow)
                _dashboardRoot.SetRow(_dashboardLower, chartRow);
        }
        _dashboardRoot.RowStyles[0].Height = Px(dataFirst ? 96 : 180);
        _dashboardRoot.RowStyles[1].Height = Px(dataFirst ? (narrow ? 300 : 310) : narrow ? 130 : 112);
        _dashboardRoot.RowStyles[2].SizeType = SizeType.Absolute;
        _dashboardRoot.RowStyles[2].Height = Px(dataFirst ? 186 : narrow ? 214 : 224);
        _dashboardRoot.RowStyles[3].SizeType = SizeType.Absolute;
        _dashboardRoot.RowStyles[3].Height = Px(narrow ? 274 : 222);

        var pageWidth = Math.Max(Px(420), w - sidebarWidth - Px(28));
        FitDashboardSummaryHeight(pageWidth);
        var compactMetrics = pageWidth < Px(940);
        foreach (var (key, caption) in _metricCaptions)
        {
            var title = key switch
            {
                "node" => compactMetrics ? "Нода" : "Текущая нода",
                "speed" => compactMetrics ? "Скорость" : "Последняя скорость",
                "traffic" => compactMetrics ? "Сейчас ↓ / ↑" : "Трафик сейчас ↓ / ↑",
                _ => caption.Tag as string ?? caption.Text
            };
            SetTextIfChanged(caption, title);
        }
        foreach (var value in _cards.Values)
        {
            var font = compactMetrics ? _metricFontCompact : _metricFontNormal;
            if (!ReferenceEquals(value.Font, font)) value.Font = font;
        }
        if (_settingsLayout is not null)
        {
            _settingsLayout.RowStyles[0].Height = 0;
            _settingsLayout.RowStyles[2].Height = Px(pageWidth < Px(620) ? 82 : 56);
        }
        // 880x580: show the list first, not a second copy of onboarding.
        // More spacious windows retain the concise explanatory headline.
        var smallestProxy = h < Px(660);
        if (_proxyLayout is not null && _proxyLayout.RowStyles.Count >= 6)
        {
            _proxyLayout.RowStyles[0].Height = Px(smallestProxy ? 0 : 72);
            _proxyLayout.RowStyles[1].Height = Px(smallestProxy ? 82 : 102);
            _proxyLayout.RowStyles[2].Height = Px(46);
            _proxyLayout.RowStyles[3].Height = Px(52);
            if (_proxyIntro is not null) _proxyIntro.Visible = !smallestProxy;
            if (_autoModeDescription is not null) _autoModeDescription.Visible = !smallestProxy;
            if (_manualModeDescription is not null) _manualModeDescription.Visible = !smallestProxy;
        }
        UpdateProxyScrollableHeight();
        UpdateSettingsScrollableHeight();
        AdjustResponsiveTables(pageWidth);

        _fullView.PerformLayout();
        _header.PerformLayout();
        _headerQuick.PerformLayout();
        _body.PerformLayout();
        _lastResponsiveLayout = layoutKey;
        _responsiveLayoutPassCount++;
    }

    private void FitDashboardSummaryHeight(int pageWidth)
    {
        if (_dashboardSummary is null || _dashboardMetrics is null) return;

        // Real status and explanation texts vary with the current Mihomo state.
        // A fixed 136px summary row clipped them on narrow windows even though
        // the page itself was scrollable. Measure the translated text instead.
        int Px(int logical) => LogicalToDeviceUnits(logical);
        var available = Math.Max(Px(300), pageWidth - _dashboardRoot.Padding.Horizontal - Px(12));
        var statusWidth = Math.Max(Px(120), (int)(available * .5f) - Px(52));
        var explanationWidth = Math.Max(Px(120), (int)(available * .5f) - Px(50));

        int WrappedHeight(Label label, int width)
        {
            if (string.IsNullOrWhiteSpace(label.Text)) return Px(20);
            return TextRenderer.MeasureText(label.Text, label.Font,
                new Size(width, Px(1200)),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + Px(4);
        }

        // Card padding, fixed heading rows, and the last narrative lines
        // must all fit. Keep a minimum for visual rhythm at short messages.
        var statusHeight = Px(42 + 31 + 32) + WrappedHeight(_dashLastSwitch, statusWidth);
        // The two description rows have 62%/38% of the remaining area.
        // A sum alone is insufficient: a long explanation could still be
        // truncated even with plenty of unused space in the advice row.
        var explanationBody = (int)Math.Ceiling(Math.Max(
            WrappedHeight(_whatHappening, explanationWidth) / .62,
            WrappedHeight(_actionAdvice, explanationWidth) / .38));
        var explanationHeight = Px(26 + 22 + 28 + 12) + explanationBody;
        var required = Math.Max(Px(186), Math.Max(statusHeight, explanationHeight));
        var row = _appliedMode == UiMode.Advanced ? 2 : 0;
        if (Math.Abs(_dashboardRoot.RowStyles[row].Height - required) > 1)
            _dashboardRoot.RowStyles[row].Height = required;

        FitDashboardQuickSettingsFold();
    }

    private void FitDashboardQuickSettingsFold()
    {
        int Px(int logical) => LogicalToDeviceUnits(logical);
        // Keep the first Overview screen focused on status and monitoring.
        // Shortcuts remain reachable by scrolling, in both full UI modes.
        if (_dashboardRoot.GetControlFromPosition(0, 3) is Control quickSettings &&
            _dashboardRoot.Parent is Control viewport)
        {
            var contentAbove = _dashboardRoot.RowStyles.Cast<RowStyle>().Take(3).Sum(x => (int)x.Height);
            var gap = Math.Max(Px(24), viewport.ClientSize.Height - _dashboardRoot.Padding.Top - contentAbove + Px(8));
            if (quickSettings.Margin.Top != gap) quickSettings.Margin = new Padding(0, gap, 0, 0);
            var quickHeight = gap + Px(viewport.ClientSize.Width < Px(1040) ? 250 : 198);
            if (_dashboardRoot.RowStyles[3].Height != quickHeight) _dashboardRoot.RowStyles[3].Height = quickHeight;
        }

        var rootHeight = _dashboardRoot.RowStyles.Cast<RowStyle>().Sum(x => (int)x.Height) +
            _dashboardRoot.Padding.Vertical + Px(6);
        if (_dashboardRoot.Height != rootHeight)
            _dashboardRoot.Height = rootHeight;
    }

    private void UpdateSettingsScrollableHeight()
    {
        if (_settingsScrollHost is null || _settingsLayout is null || _settingsLayout.IsDisposed) return;
        // Short windows scroll to the editable grid instead of clipping it.
        var targetHeight = Math.Max(LogicalToDeviceUnits(510), _settingsScrollHost.ClientSize.Height - 4);
        if (_settingsLayout.Height != targetHeight) _settingsLayout.Height = targetHeight;
        _settingsLayout.Width = Math.Max(1, _settingsScrollHost.ClientSize.Width -
            (_settingsScrollHost.VerticalScroll.Visible ? SystemInformation.VerticalScrollBarWidth : 0));
    }

    private void AdjustResponsiveTables(int pageWidth)
    {
        int Px(int logical) => LogicalToDeviceUnits(logical);
        var narrowPage = pageWidth < Px(760);
        var mediumPage = pageWidth < Px(940);
        var compactNodeHeaders = pageWidth < Px(1200);

        if (_diagnostics.Columns.Count >= 3)
        {
            _diagnostics.Columns[0].Width = Px(76);
            _diagnostics.Columns[1].Width = Px(narrowPage ? 150 : mediumPage ? 185 : 220);
        }

        if (_diagNodes.Columns.Count >= 8)
        {
            // Keep the everyday columns readable. Secondary failure/quarantine details
            // are hidden only in a genuinely narrow page; their data remains in the
            // full proxy page and row tooltips.
            _diagNodes.Columns[6].Visible = !narrowPage;
            _diagNodes.Columns[7].Visible = !narrowPage;
            _diagNodes.Columns[0].FillWeight = narrowPage ? 190 : 210;
            _diagNodes.Columns[1].FillWeight = 75;
            _diagNodes.Columns[2].FillWeight = 65;
            _diagNodes.Columns[3].FillWeight = 85;
            _diagNodes.Columns[4].FillWeight = 90;
            _diagNodes.Columns[5].FillWeight = 72;
        }

        FitSettingsColumns(_settingsSummary, simpleMode: true);
        FitSettingsColumns(_settingsAll, simpleMode: false);

        // Preserve identifying columns on narrow screens. Full data is still
        // available in row tooltips; wide mode restores all eight columns.
        if (_connections.Columns.Count >= 8)
        {
            _connections.Columns[2].Visible = !mediumPage;
            _connections.Columns[5].Visible = !narrowPage;
            _connections.Columns[6].Visible = !narrowPage;
            var weights = narrowPage
                ? new float[] { 24, 34, 0, 24, 20, 0, 0, 14 }
                : new float[] { 21, 26, 8, 16, 17, 12, 12, 12 };
            for (var i = 0; i < weights.Length; i++)
            {
                if (weights[i] > 0) _connections.Columns[i].FillWeight = weights[i];
            }
            _connections.Columns[0].MinimumWidth = Px(92);
            _connections.Columns[1].MinimumWidth = Px(140);
            _connections.Columns[3].MinimumWidth = Px(94);
            _connections.Columns[4].MinimumWidth = Px(92);
            _connections.Columns[7].MinimumWidth = Px(88);
        }

        if (_nodes.Columns.Count >= 13)
        {
            // Short, still unambiguous captions at laptop width. Full meanings
            // remain available through the existing column header tooltips.
            _nodes.Columns[2].HeaderText = compactNodeHeaders ? "Дост." : "Доступна";
            _nodes.Columns[7].HeaderText = narrowPage ? "Надёжн." : "Надёжность";
            _nodes.Columns[12].HeaderText = compactNodeHeaders ? "Карант." : "Карантин";
            _nodes.Columns[0].FillWeight = 265;
            _nodes.Columns[0].MinimumWidth = Px(170);
            foreach (var i in Enumerable.Range(1, _nodes.Columns.Count - 1))
                _nodes.Columns[i].FillWeight = i == 6 || i == 7 ? 105 : 72;
            var advancedWide = _appliedMode == UiMode.Advanced && !mediumPage;
            foreach (var i in new[] { 4, 5, 8, 9, 10, 11 })
                _nodes.Columns[i].Visible = advancedWide;
        }
    }

    private void BuildTray(bool showIcon = true)
    {
        _tray.Visible = false;
        DarkMenu.Apply(_trayMenu);
        _tray.Icon = SystemIcons.Shield;
        _tray.Text = $"Clash Smart Watchdog V{BuildInfo.Version}";
        _tray.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) OpenMonitorFromTray("double-click");
        };
        _tray.MouseClick += (_, e) =>
        {
            // Some shells fail to deliver the double-click notification. Opening
            // on a normal left click keeps the tray UI reliably discoverable.
            if (e.Button == MouseButtons.Left) OpenMonitorFromTray("left-click");
            else if (e.Button == MouseButtons.Right)
                _log.Info("TRAY", "Right click received; opening tray context menu.");
        };

        _trayStatusHeader = new ToolStripLabel("○ Watchdog: запуск...") { ForeColor = Color.FromArgb(146, 173, 206) };
        _trayMenu.Items.Add(_trayStatusHeader);

        _trayNetworkHeader = new ToolStripLabel("Сеть: собираю данные") { ForeColor = Color.FromArgb(146, 173, 206) };
        _trayMenu.Items.Add(_trayNetworkHeader);
        _trayMenu.Items.Add(new ToolStripSeparator());

        var open = new ToolStripMenuItem("Открыть Watchdog") { ToolTipText = "Открывает полный интерфейс Watchdog в последнем выбранном режиме." };
        open.Click += (_, _) => { SetUiMode(_uiPrefs.FullMode); ShowMonitor(); };
        _trayMenu.Items.Add(open);

        var compact = new ToolStripMenuItem("Открыть компактный вид") { ToolTipText = "Открывает небольшое окно с текущей нодой, ping, скоростью и надёжностью." };
        compact.Click += (_, _) => { SetUiMode(UiMode.Compact); ShowMonitor(); };
        _trayMenu.Items.Add(compact);

        var mode = new ToolStripMenuItem("Режим интерфейса") { ToolTipText = "Переключает простой, расширенный или компактный интерфейс." };
        foreach (var entry in new[] { UiMode.Basic, UiMode.Advanced, UiMode.Compact })
        {
            var item = new ToolStripMenuItem(entry switch
            {
                UiMode.Basic => "Простой",
                UiMode.Advanced => "Расширенный",
                _ => "Компактный"
            }) { Tag = entry };
            item.Click += (_, _) => SetUiMode((UiMode)item.Tag);
            mode.DropDownItems.Add(item);
            _trayModeItems[entry] = item;
        }
        _trayMenu.Items.Add(mode);

        _trayMenu.Items.Add(new ToolStripSeparator());

        var routes = new ToolStripMenuItem("Smart-маршрут") { ToolTipText = "Выбирает семейство прокси, внутри которого Watchdog автоматически подбирает ноду." };
        foreach (var option in UiText.RouteOptions)
        {
            var item = new ToolStripMenuItem(option.Label) { Tag = option.Key, ToolTipText = option.Help };
            item.Click += async (_, _) => await RunUiActionSafelyAsync("Tray smart route", () =>
                SetSmartGroupFromUiAsync((string)item.Tag));
            routes.DropDownItems.Add(item);
            _trayRouteItems[option.Key] = item;
        }
        _trayMenu.Items.Add(routes);

        var presets = new ToolStripMenuItem("Профиль поведения") { ToolTipText = "Меняет приоритет алгоритма: стабильность, задержка, скорость или игры." };
        foreach (var option in UiText.PresetOptions(_engine.Config.Presets.Keys.OrderBy(x => x)))
        {
            var item = new ToolStripMenuItem(option.Label) { Tag = option.Key, ToolTipText = option.Help };
            item.Click += (_, _) =>
            {
                try { _engine.ChangePreset((string)item.Tag); RefreshSettingsEditors(); }
                catch (Exception ex) { _log.Error("PRESET-TRAY", ex.ToString()); }
            };
            presets.DropDownItems.Add(item);
            _trayPresetItems[option.Key] = item;
        }
        _trayMenu.Items.Add(presets);

        _trayUnmatched = new ToolStripMenuItem("Основной трафик") { ToolTipText = "Куда отправлять трафик, дошедший до финального MATCH «Все остальное»." };
        var directTraffic = new ToolStripMenuItem("Напрямую (DIRECT)") { Tag = false, ToolTipText = "Финальный MATCH «Все остальное» идёт напрямую без VPN." };
        directTraffic.Click += async (_, _) => await ApplyUnmatchedSelectionAsync(false);
        var vpnTraffic = new ToolStripMenuItem("Через VPN (Relay-сервера)") { Tag = true, ToolTipText = "Финальный MATCH «Все остальное» идёт через выбранный Relay-сервера." };
        vpnTraffic.Click += async (_, _) => await ApplyUnmatchedSelectionAsync(true);
        _trayUnmatched.DropDownItems.Add(directTraffic);
        _trayUnmatched.DropDownItems.Add(vpnTraffic);
        _trayMenu.Items.Add(_trayUnmatched);

        var diag = new ToolStripMenuItem("Диагностика") { ToolTipText = "Открывает диагностику и запускает безопасную проверку основных компонентов." };
        diag.Click += async (_, _) =>
        {
            SetUiMode(_uiPrefs.FullMode);
            ShowMonitor();
            ShowPage("diag");
            await RunDiagnostics();
        };
        _trayMenu.Items.Add(diag);

        _trayMenu.Items.Add(new ToolStripSeparator());

        var restart = new ToolStripMenuItem("Перезапустить Watchdog") { ToolTipText = "Перезапускает приложение Watchdog. Настройки и история сохраняются." };
        restart.Click += (_, _) => RestartSelf();
        _trayMenu.Items.Add(restart);

        var exit = new ToolStripMenuItem("Выход и остановка Watchdog") { ToolTipText = "Полностью закрывает Watchdog. Снова запустить его можно через Пуск → Clash Smart Watchdog." };
        exit.Click += (_, _) => { _allowExit = true; Close(); };
        _trayMenu.Items.Add(exit);

        _trayMenu.Opening += (_, _) => _log.Info("TRAY", "Context menu opening event received.");
        _tray.ContextMenuStrip = _trayMenu;
        RefreshTray(_snap); // Initial colored icon, including hidden/tray-only launch.
        _tray.Visible = showIcon;
    }

    private void WireEvents()
    {
        _engine.SnapshotChanged += OnSnapshotChanged;

        Activated += (_, _) =>
        {
            SetTransientUiActive(true);
            if (_currentPage == "settings") _ = RefreshAutostartAsync();
            if (_firstRunTutorialPending && IsHandleCreated)
                BeginInvoke((Action)TryShowFirstRunTutorial);
        };
        Deactivate += (_, _) => SetTransientUiActive(false);
        VisibleChanged += (_, _) => SetTransientUiActive(Visible && ContainsFocus);

        FormClosing += (_, e) =>
        {
            if (e.CloseReason is CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing)
            {
                _allowExit = true;
            }
            if (!_allowExit)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            // Only real exit, never close-to-tray, disables tooltip handlers.
            _toolTipsShuttingDown = true;
            _gridTipTimer.Stop();
        };

        DpiChanged += (_, e) =>
        {
            _uiHang.MarkOperation("DPI changed");
            _lastResponsiveLayout = null;
            // WinForms moves/scales the visible Form using SuggestedRectangle.
            // Only the HIDDEN full-size bounds need additional scaling:
            // without this, restoring from Compact after changing monitors
            // opens the full window at the OLD monitor's physical size.
            if (_appliedMode == UiMode.Compact &&
                _normalBounds.Width > 0 && _normalBounds.Height > 0 &&
                e.DeviceDpiOld > 0 && e.DeviceDpiNew > 0)
            {
                var destination = Screen.FromRectangle(e.SuggestedRectangle).WorkingArea;
                _normalBounds = UiWindowPlacement.Restore(_normalBounds,
                    e.DeviceDpiOld, e.DeviceDpiNew, destination,
                    new Size(LogicalToDeviceUnits(1289), LogicalToDeviceUnits(936)));
            }
            if (!IsDisposed && !Disposing && IsHandleCreated) BeginInvoke((Action)(() =>
            {
                if (IsDisposed || Disposing) return;
                // The old handler repainted only the expanded layout, leaving
                // custom compact cards and dark grid hosts stale after a move.
                ApplyWindowSizeConstraints(_appliedMode);
                _fullView.PerformLayout();
                _compactView.PerformLayout();
                ApplyResponsiveLayout();
                Invalidate(true);
            }));
        };

        Resize += (_, _) =>
        {
            if (_hidingToTray) return;
            if (WindowState == FormWindowState.Minimized)
            {
                HideToTray();
                return;
            }
            ApplyResponsiveLayout();
        };
    }

    // Hide the TOP-LEVEL window before touching taskbar visibility. Changing
    // ShowInTaskbar on a visible WinForms Form calls RecreateHandle(), which can
    // visibly tear down its children one by one. Keep this sequence idempotent:
    // Resize/VisibleChanged can be raised during the transition.
    private void HideToTray()
    {
        if (_hidingToTray || IsDisposed || Disposing) return;
        _hidingToTray = true;
        try
        {
            _trayRestoreRefreshTimer.Stop();
            bool wasVisible = Visible;
            if (wasVisible) Hide();
            // A 30-day SQLite chart query can still be running after Hide().
            // The background Watchdog engine must continue, but the UI-only
            // history read should not compete with engine persistence.
            _archiveCancellation?.Cancel();
            _chartQueryCancellation?.Cancel();
            if (ShowInTaskbar) ShowInTaskbar = false;
            SetTransientUiActive(false);
            if (wasVisible)
            {
                _pagePreferenceSaveTimer.Stop();
                _uiPrefs.Save();
                SaveWindowState();
            }
        }
        finally
        {
            _hidingToTray = false;
        }
    }

    private void OnSnapshotChanged(EngineSnapshot snapshot) => _snap = snapshot;

    private bool IsPageAllowed(string key)
    {
        if (_appliedMode == UiMode.Advanced) return true;
        return key is "dash" or "nodes" or "diag" or "help" or "rules";
    }

    private void ShowPage(string key)
    {
        if (!IsPageAllowed(key)) key = "dash";
        if (!_pages.TryGetValue(key, out var target)) return;
        var changed = !string.Equals(_currentPage, key, StringComparison.Ordinal) ||
            !target.Visible;
        if (!changed) return;

        _uiHang.MarkOperation("Page: " + key);
        var previousKey = _currentPage;
        _pages.TryGetValue(previousKey, out var previous);
        // Avoid a blank intermediate page. Each child control on eight
        // separate pages used to receive Visible=false, then the destination
        // was shown, then ALL responsive grids were laid out again.
        // WinForms can paint those intermediate states as visual "layers".
        var navigationPaint = PagePaintBatch.Begin(_pageHost);
        _fullView.SuspendLayout();
        _headerLayout.SuspendLayout();
        _pageHost.SuspendLayout();
        try
        {
            _currentPage = key;
            ApplyPageHeaderLayout();
            target.Visible = true;
            if (!ReferenceEquals(previous, target))
            {
                target.BringToFront();
                // Never inspect previous.Visible here: it reads false while
                // the parent window is hidden, potentially leaving two pages
                // locally visible after a tray restore.
                if (previous is not null) previous.Visible = false;
            }
        }
        finally
        {
            try
            {
                _headerLayout.ResumeLayout(true);
                _fullView.ResumeLayout(true);
                _pageHost.ResumeLayout(true);
            }
            finally { navigationPaint.Dispose(); }
        }

        if (key == "connections" && previousKey != "connections")
            _lastConnectionsRefreshUtc = DateTime.MinValue;
        if (key == "logs" && previousKey != "logs" && _logFilterTimer.Enabled)
        {
            _logFilterTimer.Stop();
            _logViewDirty = true;
        }
        if (key == "nodes" && previousKey != "nodes")
        {
            if (_proxyScrollHost is { IsDisposed: false })
                _proxyScrollHost.AutoScrollPosition = Point.Empty;
            UpdateProxyScrollableHeight();
        }
        if (key == "settings" && previousKey != "settings")
        {
            _ = RefreshAutostartAsync();
            _settingsFilterTimer.Stop();
            RefreshSettingsEditors();
            if (_settingsScrollHost is { IsDisposed: false })
                _settingsScrollHost.AutoScrollPosition = Point.Empty;
            UpdateSettingsScrollableHeight();
        }
        foreach (var kv in _navButtons)
        {
            if (_navigationStyleInitialized && kv.Key != previousKey && kv.Key != key) continue;
            var selected = kv.Key == key;
            if (kv.Value is DarkFlatButton nav)
            {
                nav.IsCurrentPage = selected;
                nav.FlatAppearance.MouseOverBackColor = selected ? Color.FromArgb(44, 106, 202) : DarkUiPalette.Hover;
            }
            var color = selected ? Color.FromArgb(31, 93, 190) : Color.FromArgb(16, 24, 39);
            if (kv.Value.BackColor != color) kv.Value.BackColor = color;
            var font = selected ? _boldGridFont : Font;
            if (!ReferenceEquals(kv.Value.Font, font)) kv.Value.Font = font;
            var foreground = selected ? Color.White : Color.FromArgb(222, 232, 246);
            if (kv.Value.ForeColor != foreground) kv.Value.ForeColor = foreground;
        }
        _navigationStyleInitialized = true;

        _uiPrefs.LastPage = key;
        _pagePreferenceSaveTimer.Stop();
        _pagePreferenceSaveTimer.Start();

        if (key == "diag" && _diagnostics.Rows.Count == 0 && !_layoutSelfTestActive)
            _ = RunDiagnostics();
        // SQLite is already queried on a worker thread. Obsolete chart
        // requests must still be cancelled as soon as the page changes.
        if (key != "history") _archiveCancellation?.Cancel();
        else RefreshHistoryNodeList(_snap);
        if (key == "history" || (key == "dash" && _appliedMode == UiMode.Advanced))
            RefreshCharts();
        else
            _chartQueryCancellation?.Cancel();
        QueuePageRefresh();
    }

    // Paint the new page shell before scheduling expensive snapshot/grid work.
    // Navigation bursts share a single pending refresh for the last destination.
    // This also avoids showing up to one timer interval of stale status after
    // a page change, without blocking the native tab-click handler.
    private void QueuePageRefresh()
    {
        if (_pageRefreshQueued || !_uiTimer.Enabled || !IsHandleCreated ||
            IsDisposed || Disposing || !Visible) return;
        _pageRefreshQueued = true;
        try
        {
            BeginInvoke((Action)(() =>
            {
                _pageRefreshQueued = false;
                if (IsDisposed || Disposing || !Visible ||
                    WindowState == FormWindowState.Minimized) return;
                try { RefreshUi(); }
                catch (Exception ex)
                {
                    var now = DateTime.UtcNow;
                    if ((now - _lastUiRefreshErrorLogUtc).TotalSeconds < 15) return;
                    _lastUiRefreshErrorLogUtc = now;
                    _log.Error("UI-REFRESH", "Deferred page refresh failed: " + ex);
                }
            }));
        }
        catch (InvalidOperationException)
        {
            _pageRefreshQueued = false;
        }
    }

    // Shortcuts are active only in the foreground Watchdog window. They cannot
    // intercept keyboard input in full-screen games while the app is in tray.
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (Visible && !IsDisposed && !Disposing)
        {
            if (keyData == Keys.F1)
            {
                // Help remains reachable from the otherwise navigation-free mini UI.
                if (_appliedMode == UiMode.Compact) SetUiMode(UiMode.Basic);
                ShowPage("help");
                return true;
            }

            if (_appliedMode != UiMode.Compact &&
                (keyData & Keys.Modifiers) == Keys.Control)
            {
                var index = (keyData & Keys.KeyCode) switch
                {
                    Keys.D1 or Keys.NumPad1 => 0,
                    Keys.D2 or Keys.NumPad2 => 1,
                    Keys.D3 or Keys.NumPad3 => 2,
                    Keys.D4 or Keys.NumPad4 => 3,
                    Keys.D5 or Keys.NumPad5 => 4,
                    Keys.D6 or Keys.NumPad6 => 5,
                    Keys.D7 or Keys.NumPad7 => 6,
                    Keys.D8 or Keys.NumPad8 => 7,
                    Keys.D9 or Keys.NumPad9 => 8,
                    _ => -1
                };
                if (index >= 0)
                {
                    var page = KeyboardShortcutPages[index];
                    // Never open advanced-only pages behind the basic UI.
                    if (IsPageAllowed(page))
                    {
                        ShowPage(page);
                        if (_navButtons.TryGetValue(page, out var button) && button.CanFocus)
                            button.Focus();
                        return true;
                    }
                }
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // Fixed normal shell at the requested 1289x936 96-DPI reference size.
    // Compact keeps its previous independent size and resize behavior.
    private void ApplyWindowSizeConstraints(UiMode mode)
    {
        MaximumSize = System.Drawing.Size.Empty;
        if (_layoutSelfTestActive)
        {
            MinimumSize = new Size(560, 360);
            MaximizeBox = true;
            return;
        }
        if (mode == UiMode.Compact)
        {
            MinimumSize = new Size(560, 360);
            MaximizeBox = true;
            return;
        }
        var fullSize = new Size(LogicalToDeviceUnits(1289), LogicalToDeviceUnits(936));
        MinimumSize = fullSize;
        MaximumSize = fullSize;
        MaximizeBox = false;
        if (WindowState == FormWindowState.Maximized)
            WindowState = FormWindowState.Normal;
        if (Size != fullSize) Size = fullSize;
        // A saved window can be legal at its old dimensions but extend below
        // the working area once the fixed full-size geometry is restored.
        var visible = Screen.FromRectangle(Bounds).WorkingArea;
        var clamped = UiWindowPlacement.ClampFixedToWorkArea(Bounds, visible);
        if (Bounds != clamped) Bounds = clamped;
    }

    private void SetUiMode(UiMode mode)
    {
        ApplyUiMode(mode, resizeWindow: true);
    }

    private void ApplyUiMode(UiMode mode, bool resizeWindow)
    {
        if (_appliedMode == mode) return;

        // A Compact→Full transition may restore exactly the same pixel
        // dimensions and DPI, yet the full tree was hidden/rearranged.
        // Force one complete responsive pass rather than reusing geometry
        // cached before the mode switch.
        _lastResponsiveLayout = null;

        var restoringFromCompact = _appliedMode == UiMode.Compact && mode != UiMode.Compact;
        if (_appliedMode != UiMode.Compact && mode == UiMode.Compact)
            _normalBounds = Bounds;

        _uiPrefs.CurrentMode = mode;
        _uiPrefs.Save();
        _appliedMode = mode;

        var compact = mode == UiMode.Compact;
        _compactView.Visible = compact;
        _fullView.Visible = !compact;

        if (compact)
        {
            _compactView.BringToFront();
            // The 430px compact window made the last TableLayoutPanel row
            // absorb excess height, stretching two 42px buttons into giant
            // rectangles. The shorter window preserves every control while
            // keeping those actions close to their intended size.
            ApplyWindowSizeConstraints(mode);
            if (resizeWindow)
            {
                var x = Bounds.X;
                var y = Bounds.Y;
                Bounds = new Rectangle(x, y, 700, 370);
            }
        }
        else
        {
            ApplyWindowSizeConstraints(mode);
            if (resizeWindow && _layoutSelfTestActive &&
                _normalBounds.Width >= 880 && _normalBounds.Height >= 580)
                Bounds = _normalBounds;
            else if (resizeWindow && restoringFromCompact &&
                     _normalBounds.Width > 0 && _normalBounds.Height > 0)
            {
                // Restore the LAST full-mode monitor and position, not the
                // compact window's movable top-left corner.
                var candidate = new Rectangle(_normalBounds.Location, Size);
                var work = Screen.FromRectangle(_normalBounds).WorkingArea;
                Bounds = UiWindowPlacement.ClampFixedToWorkArea(candidate, work);
            }
            _fullView.BringToFront();
        }

        var advanced = mode == UiMode.Advanced;
        _advancedOverview.Visible = advanced;
        _basicOverview.Visible = !advanced;

        foreach (var key in new[] { "connections", "history", "settings", "logs" })
            if (_navButtons.TryGetValue(key, out var button)) button.Visible = advanced;


        if (!advanced && _currentPage is "connections" or "history" or "settings" or "logs")
            ShowPage("dash");

        SetNodeColumnVisibility(advanced);
        _nav.AutoScrollPosition = Point.Empty;

        foreach (var kv in _uiModeButtons)
        {
            kv.Value.BackColor = kv.Key == mode ? Color.FromArgb(31, 93, 190) : Color.FromArgb(16, 24, 39);
            kv.Value.ForeColor = kv.Key == mode ? Color.White : Color.FromArgb(220, 228, 240);
        }

        foreach (var kv in _trayModeItems) kv.Value.Checked = kv.Key == mode;
        ApplyResponsiveLayout();
        // Mode changes while staying on Overview also change which charts
        // exist. Refresh now instead of leaving stale Advanced-mode graphs.
        if (_currentPage == "dash")
            RefreshCharts();
    }

    private void SetNodeColumnVisibility(bool advanced)
    {
        if (_nodes.Columns.Count < 13) return;
        foreach (var i in new[] { 4, 5, 8, 9, 10, 11 })
            _nodes.Columns[i].Visible = advanced;
    }

    private void RefreshUi()
    {
        _uiHang.MarkOperation("Refresh: " + _currentPage);
        var s = _snap;

        ReconcileTraffic();
        // A tray-resident process does not need to rebuild two DataGridViews, event rows,
        // history selectors and hundreds of ToolTip associations every refresh tick. Keeping
        // hidden-mode work tiny prevents UI-message starvation and keeps NotifyIcon clicks live.
        if (!Visible || WindowState == FormWindowState.Minimized)
        {
            RefreshTray(s);
            if (ConsumeShowUiRequest())
            {
                ShowMonitor();
                BeginInvoke((Action)RefreshUi);
            }
            return;
        }
        var cur = s.Nodes.FirstOrDefault(n => n.Name == s.CurrentNode);
        var signal = StatusPresentation.Describe(s);
        var network = UiText.NetworkBadge(s);
        var narrowStatus = ClientSize.Width < LogicalToDeviceUnits(1100);
        var displayedTitle = narrowStatus ? StatusPresentation.NarrowTitle(signal) : signal.Title;
        var program = new UiBadge(narrowStatus
            ? StatusPresentation.BadgeText(signal)
            : "Watchdog: " + StatusPresentation.BadgeText(signal), signal.Color, signal.Detail);
        var networkIndicator = narrowStatus
            ? new UiBadge(StatusPresentation.NetworkBadgeShort(network.Text), network.Color, network.Details)
            : network;
        var confidence = UiText.ConfidenceBadge(s);

        // Color and symbol are supplementary; accessibility announces the
        // complete state and explanatory text to screen readers.
        _status.AccessibleName = signal.Title;
        _status.AccessibleDescription = signal.Detail;
        _dashHeadline.AccessibleName = "Последнее решение";
        _dashHeadline.AccessibleDescription = signal.Detail;
        _compactStatus.AccessibleName = signal.Title;
        _compactStatus.AccessibleDescription = signal.Detail;
        SetTextIfChanged(_status, signal.Symbol + " " + displayedTitle);
        if (_status.ForeColor != signal.Color) _status.ForeColor = signal.Color;
        SetTipIfChanged(_status, signal.Detail);
        SetTextIfChanged(_route, $"{UiText.FriendlyGroup(s.ManagedGroup)}  →  {UiText.DisplayNode(s.CurrentNode)}");
        var profileDecision = s.DecisionText.StartsWith("Профиль «", StringComparison.Ordinal)
            ? s.DecisionText
            : null;
        SetTextIfChanged(_headerSummary, !s.ApiOnline ? signal.Detail : s.ManualNodePinned
            ? $"Нода закреплена вручную: {UiText.DisplayNode(s.CurrentNode)}. Автоматические переключения приостановлены."
            : profileDecision ?? UiText.WhatHappening(s, cur));

        SetBadge(_programBadge, program);
        SetBadge(_networkBadge, networkIndicator);
        SetBadge(_confidenceBadge, confidence);

        var showProgress = s.CalibrationTotal > 0 && s.Status is EngineStatus.Calibrating or EngineStatus.Verifying or EngineStatus.Switching;
        if (_progress.Visible != showProgress) _progress.Visible = showProgress;
        if (_operationProgress.Visible != showProgress) _operationProgress.Visible = showProgress;
        if (_progress.Visible)
        {
            _progress.Minimum = 0;
            _progress.Maximum = Math.Max(1, s.CalibrationTotal);
            var progressValue = Math.Clamp(s.CalibrationDone, 0, _progress.Maximum);
            if (_progress.Value != progressValue) _progress.Value = progressValue;
            SetTextIfChanged(_operationProgress, $"{s.CalibrationDone}/{s.CalibrationTotal}");
        }

        SetTextIfChanged(_dashHeadline, "Последнее решение");
        if (_dashHeadline.ForeColor != signal.Color) _dashHeadline.ForeColor = signal.Color;
        SetTipIfChanged(_dashHeadline, signal.Detail);
        SetTextIfChanged(_dashRoute, $"{UiText.FriendlyGroup(s.ManagedGroup)}  →  {UiText.DisplayNode(s.CurrentNode)}");
        SetTextIfChanged(_dashLastSwitch, s.ManualNodePinned && !string.IsNullOrEmpty(s.CurrentNode)
            ? $"Ручная фиксация · {UiText.DisplayNode(s.CurrentNode)}. Управление в разделе «Прокси»."
            : s.LastSwitchUtc == default
                ? Short(string.IsNullOrWhiteSpace(s.DecisionText) ? signal.Detail : s.DecisionText, 145)
                : $"Последняя смена · {s.LastSwitchUtc.ToLocalTime():dd.MM HH:mm} — {UiText.HumanSwitchReason(s.LastSwitchReason)}");
        SetTextIfChanged(_whatHappening, profileDecision ?? UiText.WhatHappening(s, cur));
        SetTextIfChanged(_actionAdvice, UiText.ActionAdvice(s));
        SetTipIfChanged(_headerSummary, _headerSummary.Text);
        SetTipIfChanged(_route, _route.Text);
        SetTipIfChanged(_dashRoute, _dashRoute.Text);
        SetTipIfChanged(_dashLastSwitch, _dashLastSwitch.Text);
        SetTipIfChanged(_whatHappening, _whatHappening.Text);
        SetTipIfChanged(_actionAdvice, _actionAdvice.Text);
        if (_currentPage == "dash" && _appliedMode != UiMode.Compact)
            FitDashboardSummaryHeight(Math.Max(LogicalToDeviceUnits(420), _dashboardRoot.ClientSize.Width));

        SetTextIfChanged(_cards["node"], Short(UiText.DisplayNode(s.CurrentNode), 26));
        SetTipIfChanged(_cards["node"], UiText.DisplayNode(s.CurrentNode));
        SetTextIfChanged(_cards["latency"], cur != null && cur.EwmaLatency > 0 ? $"{cur.EwmaLatency:0} ms" : "—");
        var measured = SpeedValue(cur);
        var age = SpeedAge(cur, DateTime.UtcNow);
        SetTextIfChanged(_cards["speed"], measured);
        SetTextIfChanged(_metricCaptions["speed"], age.Length > 0 ? "Замер · " + age : "Скорость");
        var speedDetail = cur == null ? "Нет замеров" : NodeSpeedTooltip(cur);
        SetTipIfChanged(_cards["speed"], speedDetail);
        SetTipIfChanged(_metricCaptions["speed"], speedDetail);
        SetTextIfChanged(_cards["reliability"], cur != null ? $"{cur.Reliability:P1}" : "—");
        var compactTraffic = _dashboardRoot.ClientSize.Width < LogicalToDeviceUnits(940);
        SetTextIfChanged(_cards["traffic"], compactTraffic
            ? $"↓ {s.DownMbps:0.#}\n↑ {s.UpMbps:0.#}"
            : $"↓ {s.DownMbps:0.#}  ↑ {s.UpMbps:0.#} Mbps");
        SetTipIfChanged(_cards["traffic"],
            $"Загрузка: {s.DownMbps:0.#} Mbps. Отдача: {s.UpMbps:0.#} Mbps.");

        SetTextIfChanged(_basicDetail,
            "Нода — это один конкретный прокси/сервер внутри выбранного Smart-маршрута; Watchdog сам выбирает подходящую ноду. " +
            $"Сейчас используется профиль «{UiText.FriendlyPreset(_engine.Config.Preset)}». " +
            $"Проверка задержки выполняется примерно каждые {_engine.Config.LatencyScanIntervalSec} сек, " +
            $"а активный speed-test запускается только по расписанию и при подходящих условиях. " +
            $"Если текущая нода кратковременно дёрнется, гистерезис и карантин не дают Watchdog сразу прыгать туда-сюда.");

        UpdateUnmatchedState(s);
        // Mihomo mode is read-only in Watchdog. To avoid accidental rule
        // bypass, routing mode is changed only in Clash Verge itself.

        SetTextIfChanged(_compactStatus, signal.Symbol + " " + signal.Title);
        if (_compactStatus.ForeColor != signal.Color) _compactStatus.ForeColor = signal.Color;
        SetTipIfChanged(_compactStatus, signal.Detail);
        SetTextIfChanged(_compactNetwork, network.Text);
        if (_compactNetwork.ForeColor != network.Color) _compactNetwork.ForeColor = network.Color;
        SetTextIfChanged(_compactRoute, UiText.FriendlyGroup(s.ManagedGroup));
        SetTextIfChanged(_compactNode, "Сервер: " + UiText.DisplayNode(s.CurrentNode));
        SetTipIfChanged(_compactNode, "Текущая нода (конкретный прокси/сервер): " + UiText.DisplayNode(s.CurrentNode));
        SetTipIfChanged(_compactRoute, _compactRoute.Text);
        SetTextIfChanged(_compactLatency, "Задержка\r\n" + (cur != null && cur.EwmaLatency > 0 ? $"{cur.EwmaLatency:0} ms" : "—"));
        SetTextIfChanged(_compactSpeed, "Скорость" + (age.Length > 0 ? " · " + age : "") + "\r\n" + measured);
        SetTipIfChanged(_compactSpeed, speedDetail);
        SetTextIfChanged(_compactReliability, "Надёжность\r\n" + (cur != null ? $"{cur.Reliability:P1}" : "—"));
        if (_compactProgress.Visible != _progress.Visible) _compactProgress.Visible = _progress.Visible;
        if (_compactProgress.Visible)
        {
            _compactProgress.Minimum = 0;
            _compactProgress.Maximum = Math.Max(1, s.CalibrationTotal);
            _compactProgress.Value = Math.Clamp(s.CalibrationDone, 0, _compactProgress.Maximum);
        }

        SyncSelectors(s);
        RefreshDashboardNodeChoices(s);
        if (_currentPage == "nodes") RefreshNodes(s);
        if (_currentPage == "diag") RefreshDiagnosticNodes(s);
        if (_currentPage == "connections") RefreshConnections(s);
        RefreshEvents(s);
        RefreshLogs();
        RefreshTray(s);
        if (_currentPage == "history") RefreshHistoryNodeList(s);
        else if (_currentPage == "dash" && _appliedMode == UiMode.Advanced &&
            _dashboardChartTarget != CurrentHistoryTarget(s)) RefreshCharts();

        if (ConsumeShowUiRequest())
            ShowMonitor();
    }

    private static bool ConsumeShowUiRequest()
    {
        var showUi = Path.Combine(Paths.Root, "SHOW_UI");
        if (!File.Exists(showUi)) return false;
        try { File.Delete(showUi); } catch { }
        return true;
    }

    private void SampleUiHeartbeat()
    {
        // Called only by a WinForms Timer: a moving pulse proves message dispatch.
        // Snapshot WinForms properties on their owning STA thread, never from Task.Run.
        var pulse = Interlocked.Increment(ref _uiPulseCount);
        _uiHang.Pulse(_currentPage, Visible, DeviceDpi);
        var now = DateTime.UtcNow;
        if (pulse == 1)
            _log.Info("UI-LOOP", $"First periodic UI pulse; threadId={Environment.CurrentManagedThreadId}; handleReady={IsHandleCreated}; trayReady={TrayReady}");

        if ((now - _lastUiHeartbeatAttemptUtc).TotalMilliseconds < 1000) return;
        if (Interlocked.CompareExchange(ref _uiHeartbeatWritePending, 1, 0) != 0) return;
        _lastUiHeartbeatAttemptUtc = now;

        var snapshot = new
        {
            phase = "RESPONSIVE",
            pid = Environment.ProcessId,
            version = BuildInfo.Version,
            heartbeatUtc = now,
            pulse,
            uiThreadId = Environment.CurrentManagedThreadId,
            visible = Visible,
            minimized = WindowState == FormWindowState.Minimized,
            trayReady = TrayReady
        };

        // Writing a file (including retry/backoff) must not block tray click processing.
        _ = Task.Run(() =>
        {
            try
            {
                Paths.AtomicWriteJson(Paths.UiRuntime, snapshot);
                Interlocked.Increment(ref _uiHeartbeatSaved);
            }
            catch (Exception ex)
            {
                var ticks = DateTime.UtcNow.Ticks;
                var previous = Interlocked.Read(ref _lastUiHeartbeatErrorLogTicks);
                if (ticks - previous > TimeSpan.FromSeconds(10).Ticks &&
                    Interlocked.CompareExchange(ref _lastUiHeartbeatErrorLogTicks, ticks, previous) == previous)
                    _log.Error("UI-HEARTBEAT", $"Cannot write {Paths.UiRuntime}: {ex}");
            }
            finally { Interlocked.Exchange(ref _uiHeartbeatWritePending, 0); }
        });
    }

    private void SyncSelectors(EngineSnapshot s)
    {
        _syncingControls = true;
        try
        {
            SelectRouteOption(_routeCombo, s.ManagedGroup);
            SelectRouteOption(_compactRouteCombo, s.ManagedGroup);
            SelectRouteOption(_proxyRouteCombo, s.ManagedGroup);
            UpdateSidebarQuickTiles(s);
            SelectOption(_preset, _engine.Config.Preset);
            if (!_dashboardPresetPending) SelectOption(_dashboardPresetCombo, _engine.Config.Preset);
            var observed = TrafficFor(s);
            var index = _pendingUnmatchedVpn.HasValue ? (_pendingUnmatchedVpn.Value ? 1 : 0) :
                observed == MainTrafficRoute.Vpn ? 1 : observed == MainTrafficRoute.Direct ? 0 : -1;
            var missing = observed == MainTrafficRoute.Other ? "Другой" : "Неизвестно";
            foreach (var selector in new[] { _dashboardTrafficCombo, _unmatchedCombo, _compactUnmatchedCombo })
                if (selector.EmptyText != missing) { selector.EmptyText = missing; selector.Invalidate(); }
            if (!_dashboardTrafficPending) SetComboIndexUnlessOpen(_dashboardTrafficCombo, index);
            SetComboIndexUnlessOpen(_unmatchedCombo, index);
            SetComboIndexUnlessOpen(_compactUnmatchedCombo, index);
        }
        finally
        {
            _syncingControls = false;
        }
    }

    private static void SetComboIndexUnlessOpen(ComboBox combo, int index)
    {
        if (!combo.DroppedDown && combo.SelectedIndex != index)
            combo.SelectedIndex = index;
    }

    private static void SelectOption(ComboBox combo, string key)
    {
        // Timer snapshots may not reset an open dropdown's hover row.
        if (combo.DroppedDown) return;
        foreach (var item in combo.Items)
        {
            if (item is UiOption option && option.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                if (!ReferenceEquals(combo.SelectedItem, item)) combo.SelectedItem = item;
                return;
            }
        }
    }

    // A manually selected / externally managed route is not in the four
    // Smart options. Never leave a misleading stale Smart selection or a
    // seemingly broken blank selector when Mihomo reports a different route.
    private static void SelectRouteOption(ComboBox combo, string key)
    {
        if (combo.DroppedDown) return;
        var isKnown = UiText.RouteOptions.Any(x =>
            string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase));
        UiOption? observed = null;
        for (var i = combo.Items.Count - 1; i >= 0; i--)
        {
            if (combo.Items[i] is not UiOption option ||
                UiText.RouteOptions.Any(x => string.Equals(x.Key, option.Key, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (!isKnown && string.Equals(option.Key, key, StringComparison.OrdinalIgnoreCase))
                observed = option;
            else
                combo.Items.RemoveAt(i);
        }
        if (isKnown)
        {
            SelectOption(combo, key);
            return;
        }
        if (string.IsNullOrWhiteSpace(key))
        {
            if (combo.SelectedIndex != -1) combo.SelectedIndex = -1;
            return;
        }
        if (observed is null)
        {
            observed = new UiOption(key, "Вне Smart: " + UiText.FriendlyGroup(key),
                "Этот маршрут выбран извне, Watchdog не управляет его нодами автоматически.");
            combo.Items.Add(observed);
        }
        if (!ReferenceEquals(combo.SelectedItem, observed))
            combo.SelectedItem = observed;
    }

    private static void SetTextIfChanged(Control control, string value)
    {
        if (!string.Equals(control.Text, value, StringComparison.Ordinal))
            control.Text = value;
    }

    private void SetTipIfChanged(Control control, string text)
    {
        if (_toolTipsShuttingDown || IsDisposed || Disposing || control.IsDisposed || control.Disposing) return;
        if (!string.Equals(_tips.GetToolTip(control), text, StringComparison.Ordinal))
            _tips.SetToolTip(control, text);
    }

    private void SetBadge(Label label, UiBadge badge)
    {
        SetTextIfChanged(label, "●  " + badge.Text);
        if (label.BackColor != DarkUiPalette.Surface2) label.BackColor = DarkUiPalette.Surface2;
        if (label.ForeColor != badge.Color) label.ForeColor = badge.Color;
        label.AccessibleName = badge.Text;
        label.AccessibleDescription = badge.Details;
        SetTipIfChanged(label, badge.Details);
    }

    // Fingerprint only the data painted by the node grids. A stable snapshot
    // doesn't need another expensive Rows.Clear()/Rows.Add() cycle on the STA.
    private static string NodeGridSignature(EngineSnapshot snapshot, DateTime? clockUtc = null)
    {
        var b = new StringBuilder(snapshot.Nodes.Count * 100 + 32);
        var now = clockUtc ?? DateTime.UtcNow;
        b.Append(snapshot.CurrentNode);
        foreach (var n in snapshot.Nodes)
        {
            b.Append('|').Append(n.Name).Append(':').Append(n.Alive)
             .Append(':').Append(n.PingStale).Append(':').Append(n.Score).Append(':').Append(n.LastLatency)
             .Append(':').Append(n.EwmaLatency).Append(':').Append(n.JitterEwma)
             .Append(':').Append(n.LastSpeedMbps).Append(':').Append(n.LastSpeedMeasurementUtc.Ticks)
             .Append(':').Append(n.LastSpeedReliable).Append(':').Append(n.LastSpeedEndpoint).Append(':').Append(n.Reliability)
             .Append(':').Append(n.Reliability10m).Append(':').Append(n.Reliability1h)
             .Append(':').Append(n.Reliability24h).Append(':').Append(n.FailStreak)
             .Append(':').Append(Math.Min(n.TotalSuccess, 2)).Append(':').Append(n.TotalFail > 0)
             .Append(':').Append(n.QuarantineUntilUtc.Ticks)
             // A countdown is the only grid value that can change with
             // unchanged engine data. Repaint on the displayed 0.1-minute
             // boundary, not every arbitrary 10 seconds forever.
             .Append(':').Append(n.QuarantineUntilUtc > now
                 ? Math.Max(0, (n.QuarantineUntilUtc - now).TotalMinutes).ToString("0.0")
                 : "—");
        }
        return b.ToString();
    }

    internal static bool NodeGridSignatureSelfTest()
    {
        var start = new DateTime(2026, 10, 24, 10, 0, 0, DateTimeKind.Utc);
        var node = new NodeStats { Name = "synthetic", Alive = true, Score = 70 };
        var stable = new EngineSnapshot
        {
            CurrentNode = "synthetic",
            Nodes = new[] { node }
        };
        if (NodeGridSignature(stable, start) != NodeGridSignature(stable, start.AddDays(1)))
            return false;
        var beforeSpeedTime = NodeGridSignature(stable, start);
        node.LastSpeedMeasurementUtc = start;
        if (beforeSpeedTime == NodeGridSignature(stable, start) ||
            node.CloneForSnapshot().LastSpeedMeasurementUtc != start ||
            System.Text.Json.JsonSerializer.Deserialize<NodeStats>(System.Text.Json.JsonSerializer.Serialize(node))?.LastSpeedMeasurementUtc != start ||
            System.Text.Json.JsonSerializer.Deserialize<NodeStats>("{\"LastSpeedMbps\":12}")?.LastSpeedMeasurementUtc != default(DateTime))
            return false;
        if (SpeedValue(node) != "—" || SpeedValue(null) != "—") return false;
        node.LastSpeedMbps = 12;
        if (!SpeedValue(node).StartsWith("≈ ") || SpeedAge(node, start.AddMinutes(17)) != "17 мин назад") return false;
        node.Alive = true;
        if (!NodeSpeedTooltip(node).Contains(start.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss"), StringComparison.Ordinal)) return false;
        node.LastSpeedMeasurementUtc = default;
        if (!NodeSpeedTooltip(node).Contains("неизвестна", StringComparison.Ordinal)) return false;
        node.QuarantineUntilUtc = start.AddMinutes(4);
        var initial = NodeGridSignature(stable, start);
        return initial != NodeGridSignature(stable, start.AddSeconds(7)) &&
            initial != NodeGridSignature(stable, start.AddMinutes(5)) &&
            NodeGridSignature(stable, start.AddMinutes(5)) ==
                NodeGridSignature(stable, start.AddMinutes(7));
    }

    private static string SpeedValue(NodeStats? node) =>
        node is { LastSpeedMbps: > 0 } ? $"{(node.LastSpeedReliable ? "" : "≈ ")}{node.LastSpeedMbps:0.#} Мбит/с" : "—";

    private static string SpeedAge(NodeStats? node, DateTime now)
    {
        if (node == null || node.LastSpeedMbps <= 0) return "";
        if (node.LastSpeedMeasurementUtc == default || node.LastSpeedMeasurementUtc > now.AddSeconds(5)) return "дата неизвестна";
        var elapsed = now - node.LastSpeedMeasurementUtc;
        return elapsed.TotalMinutes < 1 ? "сейчас" : elapsed.TotalHours < 1 ? $"{elapsed.Minutes} мин назад" :
            elapsed.TotalDays < 1 ? $"{elapsed.Hours} ч назад" : $"{elapsed.Days} д назад";
    }

    private static string SpeedServerLabel(string endpoint) =>
        endpoint is "Hetzner DE" or "Hetzner FI" or "Cloudflare" or "OVH"
            ? endpoint + " (.NET)" : endpoint;

    internal static string NodeSpeedTooltip(NodeStats n) => !n.Alive && n.TotalFail > 0
        ? "Нода недоступна. Замеры скорости возобновятся, когда она снова ответит."
        : n.LastSpeedMbps > 0
        ? n.LastSpeedMeasurementUtc == default
            ? $"{n.LastSpeedMbps:0.0} Мбит/с. Дата старого замера неизвестна. Выберите ноду и нажмите «Проверить скорость»."
            : $"{(n.LastSpeedReliable ? "" : "≈ ")}{n.LastSpeedMbps:0.0} Мбит/с. Последний замер: {n.LastSpeedMeasurementUtc.ToLocalTime():dd.MM.yyyy HH:mm:ss} (местное время)." +
              (string.IsNullOrEmpty(n.LastSpeedEndpoint) ? "" : $" Сервер: {SpeedServerLabel(n.LastSpeedEndpoint)}.") +
              (n.LastSpeedReliable ? " Достаточная длительность передачи." : " Приблизительный замер; сам по себе не меняет рейтинг и маршрут.")
        : "Скорость пока неизвестна: тест ещё не выполнялся, был отложен или не завершился. Это не означает нулевую скорость. Ноды проверяются постепенно, когда сеть свободна.";

    private sealed record ProxyGroupRow(string Name, bool Unavailable = false);
    private static readonly ProxyGroupRow UnavailableProxyGroup = new("Недоступные ноды", Unavailable: true);
    private static readonly Color ProxySelectedColor = Color.FromArgb(29, 57, 58);
    private static readonly Color ProxyActiveSelectedColor = Color.FromArgb(35, 72, 65);
    private readonly HashSet<string> _proxyFamilyExceptions = new(StringComparer.Ordinal);
    private readonly HashSet<string> _proxyMembers = new(StringComparer.Ordinal);
    private readonly HashSet<string> _proxyUnavailableMembers = new(StringComparer.Ordinal);
    private bool _groupProxyFamilies;
    private bool _proxyFamiliesCollapsed;
    private bool _groupUnavailableProxyNodes;
    private bool _proxyUnavailableCollapsed;
    private bool _proxyLayoutDirty;
    private string _proxyActiveNode = "";
    private string _proxyLayoutGroup = "";

    private bool IsProxyFamilyCollapsed(string name) => _proxyFamiliesCollapsed != _proxyFamilyExceptions.Contains(name);

    private void SetProxyFamiliesCollapsed(bool collapsed)
    {
        _proxyFamiliesCollapsed = collapsed;
        _proxyFamilyExceptions.Clear();
        _proxyLayoutDirty = true;
    }

    private bool ToggleProxyGroup(DataGridViewRow row)
    {
        if (row.Tag is not ProxyGroupRow group) return false;
        if (group.Unavailable) _proxyUnavailableCollapsed = !_proxyUnavailableCollapsed;
        else if (!_proxyFamilyExceptions.Add(group.Name)) _proxyFamilyExceptions.Remove(group.Name);
        RefreshProxyLayout();
        return true;
    }

    private void RefreshProxyLayout()
    {
        var sortMode = _groupProxyFamilies || _groupUnavailableProxyNodes
            ? DataGridViewColumnSortMode.NotSortable : DataGridViewColumnSortMode.Automatic;
        foreach (DataGridViewColumn column in _nodes.Columns)
            if (column.SortMode != sortMode) column.SortMode = sortMode;
        _proxyLayoutDirty = true;
        RefreshNodes(_engine.Snapshot);
    }

    private void RefreshNodes(EngineSnapshot s)
    {
        UpdateManualNodeStatus();
        var signature = NodeGridSignature(s);
        if (!_proxyLayoutDirty && signature == _lastNodesSignature && _proxyLayoutGroup == s.ManagedGroup) return;
        _lastNodesSignature = signature;
        var byName = s.Nodes.ToDictionary(n => n.Name, StringComparer.Ordinal);
        var unavailable = _groupUnavailableProxyNodes && !_groupProxyFamilies
            ? s.Nodes.Where(n => n.Name != s.CurrentNode && IsUnavailableProxy(n))
                .Select(n => n.Name).ToHashSet(StringComparer.Ordinal)
            : null;
        if (!_proxyLayoutDirty && _proxyLayoutGroup == s.ManagedGroup &&
            _proxyActiveNode == s.CurrentNode && _proxyMembers.SetEquals(byName.Keys) &&
            (unavailable == null ? _proxyUnavailableMembers.Count == 0 : _proxyUnavailableMembers.SetEquals(unavailable)))
        {
            foreach (DataGridViewRow row in _nodes.Rows)
                if (row.Tag is string name) UpdateProxyRow(row, byName[name], name == s.CurrentNode);
            return;
        }
        var wantSameGroup = _proxyLayoutGroup == s.ManagedGroup;
        _proxyLayoutDirty = false;
        _proxyLayoutGroup = s.ManagedGroup;
        _proxyActiveNode = s.CurrentNode;
        _proxyMembers.Clear();
        _proxyMembers.UnionWith(byName.Keys);
        _proxyUnavailableMembers.Clear();
        if (unavailable != null) _proxyUnavailableMembers.UnionWith(unavailable);
        var previouslySelected = wantSameGroup ? _selectedNodeName : null;
        var firstNodeIndex = _nodes.FirstDisplayedScrollingRowIndex;
        // The active row moves to the top. Keep the next visible row as the
        // anchor if the former top row has just become active.
        var anchorIndex = firstNodeIndex;
        if (anchorIndex > 0 && anchorIndex + 1 < _nodes.Rows.Count &&
            Equals(_nodes.Rows[anchorIndex].Tag, s.CurrentNode)) anchorIndex++;
        var anchor = anchorIndex > 0 ? _nodes.Rows[anchorIndex].Tag : null;
        var focusedGroup = _nodes.CurrentRow?.Tag as ProxyGroupRow;
        _rebuildingNodeRows = true;
        _nodes.SuspendLayout();
        try
        {
            var rows = new List<DataGridViewRow>();
            void AddNode(NodeStats n)
            {
                var row = (DataGridViewRow)_nodes.RowTemplate.Clone();
                row.CreateCells(_nodes);
                row.Tag = n.Name;
                UpdateProxyRow(row, n, n.Name == s.CurrentNode);
                rows.Add(row);
            }
            void AddGroup(ProxyGroupRow group, NodeStats[] members, bool collapsed)
            {
                var header = (DataGridViewRow)_nodes.RowTemplate.Clone();
                header.CreateCells(_nodes, $"{(collapsed ? "▸" : "▾")} {UiText.DisplayNode(group.Name)}  ({members.Length})");
                header.Cells[0].ToolTipText = "Двойной щелчок или Enter сворачивает и раскрывает группу.";
                header.Tag = group;
                header.DefaultCellStyle.BackColor = DarkUiPalette.Surface2;
                header.DefaultCellStyle.SelectionBackColor = ProxySelectedColor;
                header.DefaultCellStyle.Font = _boldGridFont;
                rows.Add(header);
                if (!collapsed) foreach (var node in members) AddNode(node);
            }
            if (byName.TryGetValue(s.CurrentNode, out var active)) AddNode(active);
            var alternatives = s.Nodes.Where(n => n.Name != s.CurrentNode).OrderByDescending(n => n.Score);
            if (_groupProxyFamilies)
            {
                foreach (var family in alternatives.GroupBy(n => WatchdogEngine.SpeedFamily(n.Name), StringComparer.Ordinal))
                {
                    var members = family.ToArray();
                    if (members.Length == 1) AddNode(members[0]);
                    else AddGroup(new ProxyGroupRow(family.Key), members, IsProxyFamilyCollapsed(family.Key));
                }
            }
            else if (unavailable is { Count: > 0 })
            {
                var offline = new List<NodeStats>(unavailable.Count);
                foreach (var node in alternatives)
                {
                    if (unavailable.Contains(node.Name)) offline.Add(node);
                    else AddNode(node);
                }
                AddGroup(UnavailableProxyGroup, offline.ToArray(), _proxyUnavailableCollapsed);
            }
            else foreach (var node in alternatives) AddNode(node);

            _nodes.Rows.Clear();
            if (rows.Count > 0) _nodes.Rows.AddRange(rows.ToArray());
            var selection = rows.FindIndex(row => previouslySelected != null && Equals(row.Tag, previouslySelected) ||
                focusedGroup != null && Equals(row.Tag, focusedGroup));
            _nodes.CurrentCell = selection >= 0 ? rows[selection].Cells[0] : null;
            _nodes.ClearSelection();
            if (selection >= 0) rows[selection].Selected = true;
            _selectedNodeName = selection >= 0 ? rows[selection].Tag as string : null;
            if (firstNodeIndex >= 0 && rows.Count > 0 && _nodes.IsHandleCreated)
            {
                var restored = anchor == null ? -1 : rows.FindIndex(row => Equals(row.Tag, anchor));
                _nodes.FirstDisplayedScrollingRowIndex = restored >= 0 ? restored : Math.Min(firstNodeIndex, rows.Count - 1);
            }
        }
        finally
        {
            _nodes.ResumeLayout(false);
            _rebuildingNodeRows = false;
            UpdateManualNodeStatus();
        }
    }

    private static bool IsUnavailableProxy(NodeStats n) => !n.Alive && n.TotalFail > 0;

    private void UpdateProxyRow(DataGridViewRow row, NodeStats n, bool current)
    {
        var q = n.Quarantined
            ? Math.Max(0, (n.QuarantineUntilUtc - DateTime.UtcNow).TotalMinutes).ToString("0.0") + " мин"
            : "—";
        var sampled = n.TotalSuccess > 0 || n.TotalFail > 0 || n.Alive || n.LastLatency > 0;
        object[] values = [
            (current ? "● " : "") + UiText.DisplayNode(n.Name),
            n.Alive ? n.Score.ToString("0.0") : "—",
            n.PingStale ? "Давно" : n.Alive ? "Да" : sampled ? "Нет" : "—",
            n.Alive && n.LastLatency > 0 ? n.LastLatency.ToString("0") : "—",
            n.Alive && n.EwmaLatency > 0 ? n.EwmaLatency.ToString("0") : "—",
            n.Alive && (n.TotalSuccess >= 2 || n.JitterEwma > 0) ? n.JitterEwma.ToString("0.0") : "—",
            n.Alive && n.LastSpeedMbps > 0 ? (n.LastSpeedReliable ? "" : "≈") + n.LastSpeedMbps.ToString("0.0") : "—",
            sampled ? n.Reliability.ToString("P1") : "—",
            sampled ? n.Reliability10m.ToString("P0") : "—",
            sampled ? n.Reliability1h.ToString("P0") : "—",
            sampled ? n.Reliability24h.ToString("P0") : "—",
            n.FailStreak,
            q];
        for (int i = 0; i < values.Length; i++)
            if (!Equals(row.Cells[i].Value, values[i])) row.Cells[i].Value = values[i];
        var nameTip = current ? "Активная нода · " + UiText.DisplayNode(n.Name) : (string)values[0];
        if (row.Cells[0].ToolTipText != nameTip) row.Cells[0].ToolTipText = nameTip;
        var healthTip = n.PingStale
            ? "Нода давно не проверялась. Перед плановым выбором нужна контрольная проверка." : "";
        if (row.Cells[2].ToolTipText != healthTip) row.Cells[2].ToolTipText = healthTip;
        var speedTip = NodeSpeedTooltip(n);
        if (row.Cells[6].ToolTipText != speedTip) row.Cells[6].ToolTipText = speedTip;
        var background = current ? Color.FromArgb(22, 49, 49) : Color.Empty;
        var foreground = IsUnavailableProxy(n) ? Color.FromArgb(224, 92, 92) :
            n.Quarantined ? Color.FromArgb(238, 157, 83) : Color.Empty;
        var style = row.DefaultCellStyle;
        if (style.BackColor != background) style.BackColor = background;
        if (style.ForeColor != foreground) style.ForeColor = foreground;
        var selection = current ? ProxyActiveSelectedColor : ProxySelectedColor;
        var selectedText = foreground.IsEmpty ? _nodes.DefaultCellStyle.ForeColor : foreground;
        if (style.SelectionBackColor != selection) style.SelectionBackColor = selection;
        if (style.SelectionForeColor != selectedText) style.SelectionForeColor = selectedText;
        var font = current ? _boldGridFont : null;
        if (style.Font != font) style.Font = font;
    }

    internal bool ExerciseManualNodeSelectionForSelfTest()
    {
        // UI-only regression exercise. No Mihomo request, no config writes, and no
        // production node can be selected by this synthetic data.
        if (!Visible || InvokeRequired || _nodeCommandBusy) return false;
        var previousPage = _currentPage;
        var previousSelection = _selectedNodeName;
        const string alpha = "UI-TEST-ALPHA";
        const string beta = "UI-TEST-BETA";
        try
        {
            ShowPage("nodes");
            var mark = _brandBlock.Controls.OfType<WatchdogBrandMark>().SingleOrDefault();
            mark?.PerformClick();
            if (_currentPage != "dash") return false;
            ShowPage("nodes");
            _selectedNodeName = null;
            _lastNodesSignature = "";
            var initial = new EngineSnapshot
            {
                CurrentNode = alpha,
                Nodes = new[]
                {
                    new NodeStats { Name = alpha, Score = 80, Alive = true },
                    new NodeStats { Name = beta, Score = 70, Alive = true }
                }
            };
            RefreshNodes(initial);
            if (_nodes.Rows.Count != 2 || _nodes.SelectedRows.Count != 0) return false;
            var originalRow = _nodes.Rows[0];
            if (originalRow.DefaultCellStyle.SelectionBackColor != ProxyActiveSelectedColor ||
                _nodes.Rows[1].DefaultCellStyle.SelectionBackColor != ProxySelectedColor) return false;
            ShowPage("help");
            ShowPage("nodes");
            RefreshNodes(initial);
            if (!ReferenceEquals(originalRow, _nodes.Rows[0])) return false;
            _nodes.CurrentCell = _nodes.Rows[1].Cells[0];
            _nodes.Rows[1].Selected = true;
            if (_selectedNodeName != beta) return false;
            var betaRow = _nodes.Rows[1];
            initial.Nodes[1].LastLatency = 37;
            RefreshNodes(initial);
            if (!ReferenceEquals(betaRow, _nodes.Rows[1]) ||
                !Equals(betaRow.Cells[3].Value, "37") || _selectedNodeName != beta) return false;

            _lastNodesSignature = "";
            RefreshNodes(new EngineSnapshot
            {
                CurrentNode = beta,
                Nodes = new[]
                {
                    new NodeStats { Name = beta, Score = 85, Alive = true },
                    new NodeStats { Name = alpha, Score = 75, Alive = true }
                }
            });
            if (_nodes.SelectedRows.Count != 1 ||
                _nodes.SelectedRows[0].Tag as string != beta || _selectedNodeName != beta)
                return false;

            var many = Enumerable.Range(0, 60).Select(i => new NodeStats
                { Name = $"UI-SCROLL-{i:00}", Score = 100 - i, Alive = true }).ToArray();
            _lastNodesSignature = "";
            RefreshNodes(new EngineSnapshot { CurrentNode = many[0].Name, Nodes = many });
            _nodes.FirstDisplayedScrollingRowIndex = 20;
            var previousTop = _nodes.FirstDisplayedScrollingRowIndex;
            var moved = _nodes.Rows[previousTop].Tag as string;
            var nextVisible = _nodes.Rows[previousTop + 1].Tag;
            _lastNodesSignature = "";
            RefreshNodes(new EngineSnapshot { CurrentNode = moved ?? "", Nodes = many });
            if (!Equals(_nodes.Rows[_nodes.FirstDisplayedScrollingRowIndex].Tag, nextVisible)) return false;
            _nodes.FirstDisplayedScrollingRowIndex = 0;
            _lastNodesSignature = "";
            RefreshNodes(new EngineSnapshot { CurrentNode = many[^1].Name, Nodes = many });
            if (_nodes.FirstDisplayedScrollingRowIndex != 0) return false;

            var familyFixture = new EngineSnapshot
            {
                CurrentNode = alpha,
                Nodes =
                [
                    new() { Name = alpha, Alive = true }, new() { Name = "Plafi (1)", TotalFail = 1 },
                    new() { Name = "Plafi (2)", TotalFail = 2 }, new() { Name = "Tinor (1)", Alive = true },
                    new() { Name = "Tinor (2)" }
                ]
            };
            var groupingBefore = _groupProxyFamilies;
            var unavailableBefore = _groupUnavailableProxyNodes;
            var unavailableCollapsedBefore = _proxyUnavailableCollapsed;
            try
            {
                _groupProxyFamilies = true;
                SetProxyFamiliesCollapsed(false);
                RefreshNodes(familyFixture);
                if (_nodes.Rows.Count != 7 || _nodes.Rows[1].Tag is not ProxyGroupRow { Name: "Plafi" }) return false;
                SetProxyFamiliesCollapsed(true);
                RefreshNodes(familyFixture);
                if (_nodes.Rows.Count != 3 || !Equals(_nodes.Rows[0].Tag, alpha)) return false;
                SetProxyFamiliesCollapsed(false);
                RefreshNodes(familyFixture);
                if (_nodes.Rows.Count != 7) return false;

                _groupProxyFamilies = false;
                _groupUnavailableProxyNodes = _proxyUnavailableCollapsed = true;
                _proxyLayoutDirty = true;
                RefreshNodes(familyFixture);
                if (_nodes.Rows.Count != 4 || !Equals(_nodes.Rows[3].Tag, UnavailableProxyGroup) ||
                    !Equals(_nodes.Rows[2].Tag, "Tinor (2)")) return false;
                familyFixture.Nodes[1].Alive = true;
                RefreshNodes(familyFixture);
                if (_nodes.Rows.Count != 5 || !Equals(_nodes.Rows[4].Tag, UnavailableProxyGroup)) return false;
                _proxyUnavailableCollapsed = false;
                _proxyLayoutDirty = true;
                RefreshNodes(familyFixture);
                var red = _nodes.Rows[5];
                if (!Equals(red.Tag, "Plafi (2)") ||
                    red.DefaultCellStyle.SelectionForeColor != red.DefaultCellStyle.ForeColor) return false;
            }
            finally
            {
                _groupProxyFamilies = groupingBefore;
                _groupUnavailableProxyNodes = unavailableBefore;
                _proxyUnavailableCollapsed = unavailableCollapsedBefore;
                SetProxyFamiliesCollapsed(false);
            }

            _lastNodesSignature = "";
            RefreshNodes(new EngineSnapshot
            {
                CurrentNode = alpha,
                Nodes = new[] { new NodeStats { Name = alpha, Score = 80, Alive = true } }
            });
            return _nodes.SelectedRows.Count == 0 && _selectedNodeName == null;
        }
        finally
        {
            // Leave the real UI untouched after the test, even on failed assertions.
            _selectedNodeName = previousSelection;
            _lastNodesSignature = "";
            RefreshNodes(_engine.Snapshot);
            ShowPage(previousPage);
        }
    }

    private void RefreshConnections(EngineSnapshot s)
    {
        _uiHang.MarkOperation("Connections: snapshot/render");
        if (_currentPage != "connections") return;
        var now = DateTime.UtcNow;
        // Mihomo can report thousands of connections. Rebuilding DataGridView cells every
        // second on the STA thread starves the message pump and freezes the entire tray.
        // Virtual mode keeps only a bounded immutable view, and WinForms requests values
        // only for cells which it actually paints. This does not limit engine telemetry.
        var fresh = CanUseConnections(s);
        var stamp = s.ConnectionsUtc == default ? "Нет данных" :
            (fresh ? "Обновлено" : "Устарело") + $" · {s.ConnectionsUtc.ToLocalTime():HH:mm:ss}";
        SetTextIfChanged(_connectionsFreshness, stamp);
        _connectionsFreshness.ForeColor = fresh ? Muted : Color.FromArgb(238, 190, 70);
        SetTipIfChanged(_connectionsFreshness, s.ConnectionsUtc == default ? "Успешного опроса ещё не было." :
            $"Последний успешный опрос {s.ConnectionsUtc.ToLocalTime():dd.MM HH:mm:ss}." +
            (fresh ? "" : " Список устарел. До следующего успешного опроса закрытие недоступно."));
        if ((now - _lastConnectionsRefreshUtc).TotalMilliseconds < 2400 && fresh == _lastConnectionsFresh) return;
        _lastConnectionsFresh = fresh;
        _lastConnectionsRefreshUtc = now;

        var selectedId = _connections.SelectedRows.Count > 0 &&
                         (uint)_connections.SelectedRows[0].Index < (uint)_visibleConnections.Length
            ? _visibleConnections[_connections.SelectedRows[0].Index].Id
            : null;
        var oldFirstIndex = -1;
        try { oldFirstIndex = _connections.FirstDisplayedScrollingRowIndex; }
        catch (InvalidOperationException) { }
        var oldFirstId = ConnectionDisplay.SelectedId(_visibleConnections, oldFirstIndex);
        // Filter all connections before the virtual display cap: low-traffic
        // matches must never be hidden by the initial top-350 ranking.
        TrackRecentlyClosedConnections(s);
        var query = _connectionsSearch.Text.Trim();
        var source = _showClosedConnections ? (IEnumerable<ConnectionInfo>)_recentClosedConnections : s.Connections;
        var matching = source.Where(c => ConnectionDisplay.SearchMatches(c, query)).ToArray();
        var visible = (_showClosedConnections
            ? matching.Take(MaxVisibleConnections)
            : matching.OrderByDescending(c => c.Download + (double)c.Upload)
                .Take(MaxVisibleConnections)).ToArray();
        if (ConnectionDisplay.SameConnectionOrder(_visibleConnections, visible))
        {
            // Mihomo updated counters or ages, but every visible row still
            // denotes the same connection. Keep native selection, keyboard
            // focus and scrollbar untouched. CellValueNeeded reads the new
            // immutable snapshot after we swap its view.
            _visibleConnections = visible;
        }
        else
        {
            _connectionsRebindCount++;
            _connectionsRebinding = true;
            _connections.SuspendLayout();
            try
            {
                _visibleConnections = visible;
                // Only a genuinely changed row set may alter RowCount and
                // require identity-based selection/scroll restoration.
                if (_connections.RowCount != visible.Length)
                    _connections.RowCount = visible.Length;
                _connections.ClearSelection();
                if (!string.IsNullOrWhiteSpace(selectedId))
                {
                    var idx = Array.FindIndex(visible, c => string.Equals(c.Id, selectedId, StringComparison.Ordinal));
                    if (idx >= 0 && idx < _connections.Rows.Count)
                        _connections.Rows[idx].Selected = true;
                }
                var nextFirst = ConnectionDisplay.RestoreViewportIndex(visible, oldFirstId, oldFirstIndex);
                if (nextFirst >= 0 && _connections.IsHandleCreated)
                {
                    try { _connections.FirstDisplayedScrollingRowIndex = nextFirst; }
                    catch (InvalidOperationException) { }
                }
            }
            finally
            {
                _connections.ResumeLayout(false);
                _connectionsRebinding = false;
            }
        }
        UpdateConnectionActionState();
        _connectionsCount.Text = query.Length == 0
            ? _showClosedConnections
                ? $"Закрытых: {visible.Length:N0}"
                : (s.Connections.Count > MaxVisibleConnections
                    ? $"{visible.Length:N0} / {s.Connections.Count:N0}"
                    : $"Активных: {visible.Length:N0}")
            : $"{visible.Length:N0} / {matching.Length:N0}";
        SetTipIfChanged(_connectionsCount,
            _showClosedConnections
                ? $"Недавно закрытые, замеченные при сравнении снимков текущего сеанса: {_recentClosedConnections.Count:N0}. Это не постоянный журнал."
                : $"Весь снимок: {s.Connections.Count:N0}; совпадений: {matching.Length:N0}; " +
                    $"показано до {MaxVisibleConnections:N0} соединений с наибольшим трафиком.");
        _connections.Invalidate();
    }

    // Mihomo GET /connections exposes only CURRENT connections. This is a
    // bounded session-local observation cache, not a fabricated server history.
    private void TrackRecentlyClosedConnections(EngineSnapshot snapshot)
    {
        if (!CanUseConnections(snapshot))
        {
            _hasLiveConnectionBaseline = false;
            _previousLiveConnections.Clear();
            return;
        }

        var current = new Dictionary<string, ConnectionInfo>(StringComparer.Ordinal);
        foreach (var connection in snapshot.Connections)
            if (!string.IsNullOrWhiteSpace(connection.Id))
                current[connection.Id] = connection;

        if (_hasLiveConnectionBaseline && snapshot.ConnectionsEpoch == _observedConnectionEpoch &&
            snapshot.ConnectionsUtc > _lastSeenConnectionUtc &&
            snapshot.ConnectionsUtc - _lastSeenConnectionUtc <= TimeSpan.FromMilliseconds(Math.Max(10000, 3 * _engine.Config.LoopIntervalMs)))
        {
            foreach (var pair in _previousLiveConnections)
            {
                if (current.ContainsKey(pair.Key)) continue;
                _recentClosedConnections.RemoveAll(c => string.Equals(c.Id, pair.Key, StringComparison.Ordinal));
                _recentClosedConnections.Insert(0, pair.Value.ClosedBetween(_lastSeenConnectionUtc, snapshot.ConnectionsUtc));
            }
            if (_recentClosedConnections.Count > MaxRecentClosedConnections)
                _recentClosedConnections.RemoveRange(MaxRecentClosedConnections,
                    _recentClosedConnections.Count - MaxRecentClosedConnections);
        }
        _lastSeenConnectionUtc = snapshot.ConnectionsUtc;
        _observedConnectionEpoch = snapshot.ConnectionsEpoch;
        _previousLiveConnections = current;
        _hasLiveConnectionBaseline = true;
    }

    // Executed by the isolated staged message-loop test with synthetic data.
    // It must never contact Mihomo or change the Watchdog engine state.
    internal bool ExerciseConnectionsStressForSelfTest()
    {
        const int generatedCount = 5000;
        var connections = Enumerable.Range(0, generatedCount).Select(i => new ConnectionInfo
        {
            Id = "staged-" + i,
            Process = "test.exe",
            Destination = i == 0 ? "needle.only.test:443" : "example.test:443",
            Network = "tcp",
            Rule = "MATCH",
            Chain = "staged-proxy",
            Download = i * 1024L,
            Upload = i * 32L,
            Start = DateTime.UtcNow.AddSeconds(-i)
        }).ToArray();
        var oldPage = _currentPage;
        var oldMode = _appliedMode;
        var oldSnapshot = _snap;
        try
        {
            // Isolate action-state checks from the running engine snapshot.
            _snap = new EngineSnapshot { ApiOnline = true };
            if (_appliedMode != UiMode.Advanced)
                ApplyUiMode(UiMode.Advanced, resizeWindow: false);
            ShowPage("connections");
            // One low-traffic item (index zero) must be discoverable after
            // the full list is filtered, even though it is not in top 350.
            var snapshot = new EngineSnapshot { Connections = connections, ApiOnline = true,
                ConnectionsUtc = DateTime.UtcNow, ConnectionsEpoch = _engine.ConnectionEpoch, ConnectionsValidUntilUtc = DateTime.UtcNow.AddMinutes(1) };
            _snap = snapshot;
            _connectionsSearch.Clear();
            _lastConnectionsRefreshUtc = DateTime.MinValue;
            RefreshConnections(snapshot);
            var passed = _connections.VirtualMode &&
                _connections.RowCount == MaxVisibleConnections &&
                _connectionsCount.Text.Contains(generatedCount.ToString("N0"), StringComparison.Ordinal) &&
                _connectionCloseButton is { Enabled: false };
            // An unchanged ranking may update counters without recreating
            // virtual rows, losing focus or jumping back to the first row.
            var beforeRebinds = _connectionsRebindCount;
            _connections.Rows[20].Selected = true;
            var stableId = _visibleConnections[20].Id;
            _lastConnectionsRefreshUtc = DateTime.MinValue;
            RefreshConnections(snapshot);
            var unchangedRanking = beforeRebinds == _connectionsRebindCount &&
                _connections.SelectedRows.Count == 1 &&
                ConnectionDisplay.SelectedId(_visibleConnections,
                    _connections.SelectedRows[0].Index) == stableId;
            // Re-rank a *selected* connection without changing its ID. The
            // action button must still target that ID after the move.
            var target = _visibleConnections[20];
            _connections.Rows[20].Selected = true;
            target.Download = long.MaxValue / 4;
            _lastConnectionsRefreshUtc = DateTime.MinValue;
            RefreshConnections(snapshot);
            var stableSelection = _connections.SelectedRows.Count == 1 &&
                ConnectionDisplay.SelectedId(_visibleConnections,
                    _connections.SelectedRows[0].Index) == target.Id &&
                _connectionCloseButton is { Enabled: true };
            _connectionsSearch.Text = "NEEDLE.ONLY.TEST";
            _lastConnectionsRefreshUtc = DateTime.MinValue;
            RefreshConnections(snapshot);
            var searchPassed = _connections.RowCount == 1 &&
                _visibleConnections.Length == 1 && _visibleConnections[0].Id == "staged-0";
            if (searchPassed)
            {
                _connections.Rows[0].Selected = true;
                searchPassed = _connectionCloseButton is { Enabled: true } &&
                    ConnectionDisplay.SelectedId(_visibleConnections, _connections.SelectedRows[0].Index) == "staged-0";
            }
            _connectionsSearch.Text = "__no_matching_connection__";
            _lastConnectionsRefreshUtc = DateTime.MinValue;
            RefreshConnections(snapshot);
            var missingPassed = _connections.RowCount == 0 &&
                _connectionCloseButton is { Enabled: false };
            // Offline status must disable destructive actions even if a
            // previously captured Mihomo connection remains selected.
            _connectionsSearch.Clear();
            _lastConnectionsRefreshUtc = DateTime.MinValue;
            RefreshConnections(snapshot);
            _connections.Rows[0].Selected = true;
            snapshot.ApiOnline = false;
            UpdateConnectionActionState();
            var offlineSafe = _connectionCloseButton is { Enabled: false };
            snapshot.ApiOnline = true;
            snapshot.ConnectionsValidUntilUtc = default;
            UpdateConnectionActionState();
            if (_connectionCloseButton is not { Enabled: false } || _connectionCloseAllButton is not { Enabled: false }) return false;
            TrackRecentlyClosedConnections(snapshot);
            var before = _recentClosedConnections.Count;
            var recovered = new EngineSnapshot { ApiOnline = true, ConnectionsUtc = DateTime.UtcNow,
                ConnectionsValidUntilUtc = DateTime.UtcNow.AddMinutes(1), ConnectionsEpoch = _engine.ConnectionEpoch };
            TrackRecentlyClosedConnections(recovered);
            if (!_hasLiveConnectionBaseline || _recentClosedConnections.Count != before) return false;
            var closed = target.ClosedBetween(snapshot.ConnectionsUtc, snapshot.ConnectionsUtc.AddSeconds(2));
            if (closed.LastSeenUtc != snapshot.ConnectionsUtc || closed.MissingUtc != snapshot.ConnectionsUtc.AddSeconds(2) ||
                target.MissingUtc != default) return false;
            return passed && unchangedRanking && stableSelection && searchPassed &&
                missingPassed && offlineSafe && ConnectionDisplay.RunSelfTest();
        }
        finally
        {
            _snap = oldSnapshot;
            ShowPage(oldPage);
            _connectionsSearch.Clear();
            _lastConnectionsRefreshUtc = DateTime.MinValue;
            _visibleConnections = Array.Empty<ConnectionInfo>();
            _connections.RowCount = 0;
            UpdateConnectionActionState();
            if (_appliedMode != oldMode && oldMode != (UiMode)(-1))
                ApplyUiMode(oldMode, resizeWindow: false);
        }
    }

    private void RefreshEvents(EngineSnapshot s)
    {
        if (_appliedMode != UiMode.Advanced || _currentPage != "dash") return;
        // Event rows are immutable until the most recent 40 messages change.
        var recent = s.RecentEvents.TakeLast(40).ToArray();
        var signature = string.Join("|", recent.Select(e => $"{e.Time.Ticks}:{e.Level}:{e.Kind}:{e.Message}"));
        if (signature == _lastEventsSignature) return;
        _lastEventsSignature = signature;
        _events.BeginUpdate();
        try
        {
            _events.Items.Clear();

        // Collapse consecutive retry floods in the dashboard only. The
        // original events remain fully available in the technical journal.
        foreach (var entry in DashboardEventDisplay.GroupRecent(recent))
        {
            var ev = entry.Event;
            var item = new ListViewItem(ev.Time.ToString("HH:mm:ss"));
            item.SubItems.Add(UiText.FriendlyEventKind(ev.Kind));
            var message = UiText.FriendlyEventMessage(ev);
            item.SubItems.Add(entry.Count > 1 ? message + $"  ×{entry.Count}" : message);
            item.ForeColor = ev.Level.Equals("ERROR", StringComparison.OrdinalIgnoreCase)
                ? Color.FromArgb(243, 129, 135)
                : ev.Level.Equals("WARN", StringComparison.OrdinalIgnoreCase)
                    ? Color.FromArgb(244, 178, 101)
                    : TextColor;
            item.ToolTipText = entry.Count > 1
                ? $"Повторяющихся сообщений: {entry.Count}. Исходные записи сохранены в журнале."
                : ev.Message;
            _events.Items.Add(item);
        }
        }
        catch
        {
            // A partial repaint must be retried on the next UI snapshot.
            // Never strand the native ListView in BeginUpdate after a fault.
            _lastEventsSignature = string.Empty;
            throw;
        }
        finally { _events.EndUpdate(); }
    }

    private void ApplyLogView()
    {
        if (_logs.IsDisposed) return;
        _archiveSearch?.Cancel();
        if (_logPeriod.SelectedIndex > 0) { _ = SearchArchivesAsync(); return; }
        var view = LogViewFormatter.Format(_lastRawLogTail, _logSearch.Text, _logCollapseWs.Checked);
        RenderLog(view, false);
    }

    private async Task SearchArchivesAsync()
    {
        using var search = new CancellationTokenSource();
        _archiveSearch = search;
        var query = _logSearch.Text;
        var collapse = _logCollapseWs.Checked;
        var level = _logLevel.SelectedIndex switch { 1 => "[INFO]", 2 => "[WARN]", 3 => "[ERROR]", _ => "" };
        var since = _logPeriod.SelectedIndex switch
        {
            2 => DateTime.Now.AddMinutes(-15), 3 => DateTime.Now.AddHours(-1),
            4 => DateTime.Now.AddDays(-1), 5 => DateTime.Now.AddDays(-7), _ => DateTime.MinValue
        };
        _logRange.Text = "Поиск в архивах…";
        try
        {
            var result = await Task.Run(() => LogViewFormatter.Archives(Paths.Log, _log, query, collapse, level, since, search.Token), search.Token);
            if (!search.IsCancellationRequested && ReferenceEquals(search, _archiveSearch) && !IsDisposed && !Disposing)
                RenderLog(result, true);
        }
        catch (OperationCanceledException) when (search.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!IsDisposed && !Disposing && ReferenceEquals(search, _archiveSearch)) _logRange.Text = "Не удалось прочитать архив. Повторю поиск.";
        }
        finally
        {
            if (ReferenceEquals(search, _archiveSearch))
            {
                _archiveSearch = null;
                _archiveRefreshUtc = DateTime.UtcNow.AddSeconds(15);
            }
        }
    }

    private void RenderLog(LogViewResult view, bool archive)
    {
        if (!string.Equals(_logs.Text, view.Text, StringComparison.Ordinal))
        {
            // Preserve an earlier scroll position, selection and clipboard
            // reading flow; auto-follow only when the reader was already
            // viewing the end of the log. In-place filtering stays reversible.
            var viewport = LogTextViewport.Capture(_logs);
            _logs.SuspendLayout();
            try
            {
                _logs.Text = view.Text;
                LogTextViewport.Restore(_logs, viewport);
            }
            finally { _logs.ResumeLayout(false); }
        }
        _logViewCount.Text = $"{view.Shown} строк";
        var scope = archive ? $"Архив · файлов {view.Files}" : "Фрагмент";
        var range = $"{scope} · {view.Range}";
        _logRange.Text = view.Partial ? "Поиск неполный · часть файлов недоступна" :
            archive && view.Files == 0 ? "Архивы недоступны" :
            view.Matches == 0 && _logSearch.Text.Trim().Length != 0
                ? (archive ? "Не найдено в проверенных архивах" : "Не найдено в этом фрагменте") :
            view.Matches > view.Shown + view.Suppressed ? $"Последние {view.Shown} из {view.Matches} · {view.Range}" : range;
        var hint = $"{range}. Прочитано {view.Total}, найдено {view.Matches}, показано {view.Shown}, свёрнуто повторов {view.Suppressed}.";
        SetTipIfChanged(_logRange, hint);
        SetTipIfChanged(_logViewCount, hint);
    }

    private void RefreshLogs()
    {
        if (_currentPage != "logs") return;
        if (_logPeriod.SelectedIndex > 0)
        {
            if (_archiveSearch == null && !_logFilterTimer.Enabled && (_logViewDirty || DateTime.UtcNow >= _archiveRefreshUtc))
            {
                _logViewDirty = false;
                ApplyLogView();
            }
            return;
        }
        try
        {
            var info = new FileInfo(Paths.Log);
            if (!info.Exists)
            {
                if (_logReadInFlight) return;
                _logViewDirty = false;
                if (_lastLogLength != 0 || _lastRawLogTail.Length != 0)
                {
                    _lastRawLogTail = string.Empty;
                    ApplyLogView();
                }
                _lastLogLength = 0;
                _lastLogWriteUtc = DateTime.MinValue;
                return;
            }
            info.Refresh();
            if (info.Length == _lastLogLength && info.LastWriteTimeUtc == _lastLogWriteUtc)
            {
                if (_logViewDirty)
                {
                    ApplyLogView();
                    _logViewDirty = false;
                }
                return;
            }
            if (_logReadInFlight) return;
            _logReadInFlight = true;
            _ = LoadLogTailAsync(info.Length, info.LastWriteTimeUtc);
        }
        catch (Exception ex)
        {
            _logViewCount.Text = "Ошибка чтения";
            SetTipIfChanged(_logViewCount, ex.Message);
        }
    }

    private async Task LoadLogTailAsync(long expectedLength, DateTime expectedWriteUtc)
    {
        try
        {
            // Read at most 512 KiB on a worker; the UI thread handles only
            // the resulting short visible tail. Do not pass any WinForms
            // controls, mutable filters or chart objects to Task.Run.
            var content = await Task.Run(() => ReadLogTail(Paths.Log, 300, 512 * 1024));
            if (IsDisposed || Disposing) return;
            var latest = new FileInfo(Paths.Log);
            latest.Refresh();
            // A rotated/deleted/replaced journal can finish reading after a
            // newer file appears. Never label that old content as current.
            if (!latest.Exists || latest.Length != expectedLength ||
                latest.LastWriteTimeUtc != expectedWriteUtc) return;
            if (_logPeriod.SelectedIndex > 0) return;
            _lastRawLogTail = content;
            _lastLogLength = expectedLength;
            _lastLogWriteUtc = expectedWriteUtc;
            if (_currentPage == "logs" && Visible)
            {
                ApplyLogView();
                _logViewDirty = false;
            }
            else
                _logViewDirty = true;
        }
        catch (Exception ex)
        {
            if (!IsDisposed && !Disposing)
            {
                SetTextIfChanged(_logViewCount, "Ошибка чтения");
                SetTipIfChanged(_logViewCount, ex.Message);
                _log.Warn("UI-LOG", "Unable to load the journal tail: " + ex.Message);
            }
        }
        finally { _logReadInFlight = false; }
    }

    private static string ReadLogTail(string path, int maxLines, int maxBytes)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var count = (int)Math.Min(stream.Length, maxBytes);
        if (count == 0) return "";
        stream.Seek(-count, SeekOrigin.End);
        var buffer = new byte[count];
        stream.ReadExactly(buffer);
        var text = Encoding.UTF8.GetString(buffer);
        if (stream.Length > count)
        {
            var firstBreak = text.IndexOf('\n');
            if (firstBreak >= 0) text = text[(firstBreak + 1)..];
        }
        var lines = text.Replace("\r\n", "\n").Split('\n');
        return string.Join(Environment.NewLine, lines.TakeLast(maxLines));
    }

    private void RefreshTray(EngineSnapshot s)
    {
        var signal = StatusPresentation.Describe(s);
        var total = signal.Kind == TraySignalKind.Working ? s.CalibrationTotal : 0;
        var done = total > 0 ? s.CalibrationDone : 0;
        if (_lastIconKind != signal.Kind || _lastIconColorArgb != signal.Color.ToArgb() ||
            _lastIconCalDone != done || _lastIconCalTotal != total)
        {
            var newIcon = IconFactory.Make(signal, done, total);
            var previousIcon = _dynamicIcon;
            _tray.Icon = newIcon;
            // The taskbar and title-bar icon convey the same state as the tray.
            Icon = newIcon;
            _dynamicIcon = newIcon;
            previousIcon?.Dispose();
            _lastIconKind = signal.Kind;
            _lastIconColorArgb = signal.Color.ToArgb();
            _lastIconCalDone = done;
            _lastIconCalTotal = total;
        }

        var cur = s.Nodes.FirstOrDefault(n => n.Name == s.CurrentNode);
        var lat = cur is { EwmaLatency: > 0 } ? $"{cur.EwmaLatency:0} мс" : "—";
        var spd = SpeedValue(cur);
        var age = SpeedAge(cur, DateTime.UtcNow);
        var network = UiText.NetworkBadge(s);
        var nodeName = UiText.DisplayNode(s.CurrentNode);
        var trayCaption = Short($"Watchdog: {signal.Title} | {UiText.FriendlyGroup(s.ManagedGroup)} | {nodeName}", 120);
        if (!string.Equals(_tray.Text, trayCaption, StringComparison.Ordinal))
            _tray.Text = trayCaption;

        if (_trayStatusHeader != null)
        {
            var caption = Short($"{signal.Symbol} {signal.Title} • {UiText.FriendlyGroup(s.ManagedGroup)} • {nodeName}", 110);
            if (_trayStatusHeader.Text != caption) _trayStatusHeader.Text = caption;
            if (_trayStatusHeader.ForeColor != signal.Color) _trayStatusHeader.ForeColor = signal.Color;
            if (_trayStatusHeader.ToolTipText != signal.Detail) _trayStatusHeader.ToolTipText = signal.Detail;
        }

        if (_trayNetworkHeader != null)
        {
            var caption = $"{network.Text} • {lat} • {spd}" + (age.Length == 0 ? "" : " · " + age);
            if (_trayNetworkHeader.Text != caption) _trayNetworkHeader.Text = caption;
            if (_trayNetworkHeader.ForeColor != network.Color) _trayNetworkHeader.ForeColor = network.Color;
            if (_trayNetworkHeader.ToolTipText != network.Details) _trayNetworkHeader.ToolTipText = network.Details;
        }

        if (_trayUnmatched != null)
        {
            var actual = TrafficFor(s);
            var trafficLabel = "Основной трафик: " + (_pendingUnmatchedVpn.HasValue
                ? "применяется…" : DateTime.UtcNow < _trafficFailureUntil ? "не подтверждено" : TrafficCaption(actual));
            _trayUnmatched.ToolTipText = LastTrafficRead() + ". Для соединений без отдельного правила.";
            if (_trayUnmatched.Text != trafficLabel) _trayUnmatched.Text = trafficLabel;

            if (_trayUnmatched.DropDownItems.Count >= 2)
            {
                SetMenuChecked((ToolStripMenuItem)_trayUnmatched.DropDownItems[0],
                    actual == MainTrafficRoute.Direct && !_pendingUnmatchedVpn.HasValue);
                SetMenuChecked((ToolStripMenuItem)_trayUnmatched.DropDownItems[1],
                    actual == MainTrafficRoute.Vpn && !_pendingUnmatchedVpn.HasValue);
            }
        }

        foreach (var kv in _trayRouteItems)
            SetMenuChecked(kv.Value, kv.Key.Equals(s.ManagedGroup, StringComparison.Ordinal));
        foreach (var kv in _trayPresetItems)
            SetMenuChecked(kv.Value, kv.Key.Equals(_engine.Config.Preset, StringComparison.OrdinalIgnoreCase));
        foreach (var kv in _trayModeItems)
            SetMenuChecked(kv.Value, kv.Key == _appliedMode);
    }

    private static void SetMenuChecked(ToolStripMenuItem item, bool checkedValue)
    {
        // ToolStrip invalidates its owner menu on Checked assignment even
        // when the logical value is unchanged. Tray mode refreshes at 2 Hz.
        if (item.Checked != checkedValue) item.Checked = checkedValue;
    }

    private static HistoryTarget? CurrentHistoryTarget(EngineSnapshot snapshot) =>
        string.IsNullOrWhiteSpace(snapshot.CurrentNode) || string.IsNullOrWhiteSpace(snapshot.ManagedGroup)
            ? null : new(snapshot.ManagedGroup, snapshot.CurrentNode);

    private void RefreshHistoryNodeList(EngineSnapshot s)
    {
        if (_historyNode.IsDisposed || _historyNode.DroppedDown) return;
        var selected = _historyNode.SelectedItem as HistoryTarget;
        var names = _archiveTargets ?? s.Nodes.OrderBy(n => n.Name)
            .Select(n => new HistoryTarget(s.ManagedGroup, n.Name)).ToArray();
        var unchanged = _historyNode.Items.Count == names.Length &&
            names.SequenceEqual(_historyNode.Items.Cast<HistoryTarget>());
        var current = CurrentHistoryTarget(s);
        var wanted = selected != null && names.Contains(selected) ? selected :
            current != null && names.Contains(current) ? current : names.FirstOrDefault();
        if (unchanged && wanted == selected) return;

        _updatingHistoryNodeList = true;
        _historyNode.BeginUpdate();
        try
        {
            if (!unchanged)
            {
                _historyNode.Items.Clear();
                _historyNode.Items.AddRange(names);
            }
            _historyNode.SelectedItem = wanted;
        }
        finally
        {
            _historyNode.EndUpdate();
            _updatingHistoryNodeList = false;
        }
        if (wanted != selected)
            RefreshCharts();
    }

    private static bool IsSameInFlightChartQuery(
        CancellationTokenSource? pending,
        (string Page, HistoryTarget Target, TimeSpan Range)? active,
        (string Page, HistoryTarget Target, TimeSpan Range) wanted) =>
        pending is { IsCancellationRequested: false } && active == wanted;

    internal static bool ChartCoalescingRunSelfTest()
    {
        using var pending = new CancellationTokenSource();
        var first = (Page: "history", Target: new HistoryTarget("A", "node-a"), Range: TimeSpan.FromDays(7));
        var differentNode = (Page: "history", Target: new HistoryTarget("A", "node-b"), Range: TimeSpan.FromDays(7));
        var differentRange = (Page: "history", Target: new HistoryTarget("A", "node-a"), Range: TimeSpan.FromHours(1));
        var differentGroup = (Page: "history", Target: new HistoryTarget("B", "node-a"), Range: TimeSpan.FromDays(7));
        var differentPage = (Page: "dash", Target: new HistoryTarget("A", "node-a"), Range: TimeSpan.FromDays(7));
        if (!IsSameInFlightChartQuery(pending, first, first) ||
            IsSameInFlightChartQuery(pending, first, differentNode) ||
            IsSameInFlightChartQuery(pending, first, differentGroup) ||
            IsSameInFlightChartQuery(pending, first, differentRange) ||
            IsSameInFlightChartQuery(pending, first, differentPage) ||
            IsSameInFlightChartQuery(null, first, first))
            return false;
        pending.Cancel();
        return !IsSameInFlightChartQuery(pending, first, first);
    }

    private void RefreshCharts()
    {
        // Never start SQLite chart work for a tray-only or minimized UI.
        // Showing the window requests a new view immediately.
        if (IsDisposed || Disposing || !Visible ||
            WindowState == FormWindowState.Minimized)
        {
            _chartQueryCancellation?.Cancel();
            return;
        }
        var page = _currentPage;
        if ((page != "history" && (page != "dash" || _appliedMode != UiMode.Advanced)))
        {
            _chartQueryCancellation?.Cancel();
            return;
        }

        var target = page == "history" ? _historyNode.SelectedItem as HistoryTarget : CurrentHistoryTarget(_snap);
        if (page == "dash" && _dashboardChartTarget != target)
        {
            _dashboardChartTarget = target;
            _latChart.SetPoints([]);
            _speedChart.SetPoints([], dots: true);
        }
        if (target == null)
        {
            _chartQueryCancellation?.Cancel();
            if (page == "history")
            {
                _historyChartTarget = null;
                ResetHistoryView("нет данных", "Нет замеров");
            }
            return;
        }
        if (page == "history") SetTipIfChanged(_historyNode, target.ToString());
        var range = page == "dash" ? TimeSpan.FromHours(1) : _historyRange.SelectedIndex switch
        {
            0 => TimeSpan.FromMinutes(5),
            1 => TimeSpan.FromHours(1),
            2 => TimeSpan.FromHours(6),
            3 => TimeSpan.FromHours(24),
            4 => TimeSpan.FromDays(7),
            5 => TimeSpan.FromDays(30),
            _ => TimeSpan.FromHours(24)
        };

        // The timer fires every 10s. If the previous SQLite query is still
        // running for the SAME parameters, cancelling/restarting it forever
        // would leave an empty graph on large databases. Let that one finish.
        // Actual changes of page/node/range still cancel stale requests.
        var key = (Page: page, Target: target, Range: range);
        if (page == "history" && _historyChartTarget != (target, range))
        {
            _historyChartTarget = (target, range);
            ResetHistoryView("Загрузка…", "Загрузка…");
        }
        if (IsSameInFlightChartQuery(_chartQueryCancellation, _activeChartRequest, key))
            return;
        _chartQueryCancellation?.Cancel();
        var request = new CancellationTokenSource();
        _chartQueryCancellation = request;
        _activeChartRequest = key;
        _ = RefreshChartsAsync(page, target, range, request);
    }

    private void ResetHistoryView(string label, string speed)
    {
        _latChartClone.SetPoints([]);
        _scoreChartClone.SetPoints([]);
        _speedChartClone.SetPoints([], dots: true);
        _archiveChart.SetPoints([], archive: true);
        _historyLatencySummary.Text = _historyScoreSummary.Text = label;
        _historySpeedSummary.Text = speed;
        _historyPurpose.Text = HistoryLegend;
        SetTipIfChanged(_historyPurpose, HistoryLegend);
    }

    private async Task RefreshChartsAsync(
        string page, HistoryTarget target, TimeSpan range, CancellationTokenSource request)
    {
        var entered = false;
        try
        {
            await _chartQueryGate.WaitAsync(request.Token);
            entered = true;
            var series = await Task.Run(() =>
            {
                request.Token.ThrowIfCancellationRequested();
                using var reader = SqliteStore.OpenHistoryReader(request.Token);
                return ChartHistoryQuery.GetSeries(reader, target, range, DateTimeOffset.UtcNow,
                    includeArchive: page == "history", dashboard: page == "dash");
            }, request.Token);

            // Await resumes on the WinForms synchronization context. Never
            // touch UI from Task.Run or apply a superseded page/range result.
            if (request.IsCancellationRequested || IsDisposed || Disposing ||
                !ReferenceEquals(_chartQueryCancellation, request) || _currentPage != page)
                return;

            var sample = _engine.Config.SampleIntervalSec;
            var fleet = _engine.Config.FleetSampleIntervalSec;
            if (page == "dash")
            {
                if (_appliedMode != UiMode.Advanced || CurrentHistoryTarget(_snap) != target) return;
                _latChart.SetPoints(series.Latency, series, sample, fleet);
                _speedChart.SetPoints(series.Speed, series, dots: true);
            }
            else
            {
                if (_historyNode.SelectedItem as HistoryTarget != target) return;
                _latChartClone.SetPoints(series.Latency, series, sample, fleet);
                _speedChartClone.SetPoints(series.Speed, series, dots: true);
                _scoreChartClone.SetPoints(series.Score, series, sample, fleet);
                _archiveChart.SetPoints(series.Archive, series, sample, fleet, archive: true);
                _historyLatencySummary.Text = series.MeanLatency is double latency ? $"{latency:0.#} мс" : "нет данных";
                _historySpeedSummary.Text = series.MeanSpeed is double speed ? $"{speed:0.#} Мбит/с" :
                    series.Approximate > 0 ? "Только ≈" : "Нет замеров";
                _historyScoreSummary.Text = series.MeanScore is double score ? $"{score:0.#} / 100" : "нет данных";
                var total = series.Reliable + series.Approximate;
                var capped = series.Speed.Count < total ? $" · последние {series.Speed.Count} на графике" : "";
                _historyPurpose.Text = $"Замеров {total}  ·  надёжных {series.Reliable}  ·  приблизительных (○) {series.Approximate}{capped}\r\n" +
                    HistoryLegend;
                SetTipIfChanged(_historyPurpose, _historyPurpose.Text);
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!request.IsCancellationRequested && !IsDisposed && !Disposing &&
                ReferenceEquals(_chartQueryCancellation, request))
            {
                var now = DateTime.UtcNow;
                if ((now - _lastChartQueryErrorLogUtc).TotalSeconds >= 30)
                {
                    _lastChartQueryErrorLogUtc = now;
                    _log.Error("UI-CHART", "History load failed; UI remains responsive: " + ex);
                }
                if (page == "history" && _currentPage == "history")
                {
                    ResetHistoryView("ошибка истории", "ошибка истории");
                    _historyPurpose.Text = "Не удалось обновить историю. Проверьте состояние базы в диагностике.";
                }
            }
        }
        finally
        {
            if (entered) _chartQueryGate.Release();
            if (ReferenceEquals(_chartQueryCancellation, request))
            {
                _chartQueryCancellation = null;
                _activeChartRequest = null;
            }
            request.Dispose();
        }
    }

    private void ShowDiagnosticProgress(string name, string detail)
    {
        _diagnosticsTabs?.SelectTab(0);
        _diagnosticsSummary.ForeColor = Muted;
        _diagnosticsSummary.Text = "Проверка выполняется…";
        _diagnostics.Rows.Clear();
        _diagnostics.Rows.Add("…", name, detail);
    }

    private void ShowDiagnosticResults(IReadOnlyList<DiagnosticResult> results)
    {
        var apiUnavailable = results.Any(r => r.Name == "Mihomo API" && r.Status == "FAIL");
        _diagnosticsSummary.Text = DiagnosticPresentation.Summary(results);
        _diagnosticsSummary.ForeColor = results.Any(r => r.Status == "FAIL") ? Color.FromArgb(232, 112, 112)
            : results.Any(r => r.Status == "WARN") ? Color.FromArgb(238, 157, 83) : Muted;
        var rows = new DataGridViewRow[results.Count];
        for (var i = 0; i < results.Count; i++)
        {
            var item = results[i];
            var next = DiagnosticPresentation.NextStep(item, apiUnavailable);
            var detail = string.IsNullOrEmpty(next) ? item.Details : item.Details + Environment.NewLine + "Что делать: " + next;
            var row = new DataGridViewRow();
            row.CreateCells(_diagnostics, DiagnosticPresentation.StatusLabel(item.Status), item.Name, detail);
            row.Cells[0].Style.ForeColor = item.Status switch
            {
                "OK" => Color.FromArgb(104, 209, 137),
                "WARN" => Color.FromArgb(238, 157, 83),
                "FAIL" => Color.FromArgb(232, 112, 112),
                _ => Color.FromArgb(167, 192, 221)
            };
            row.Cells[2].ToolTipText = detail;
            rows[i] = row;
        }
        using var paint = PagePaintBatch.Begin(_diagnostics);
        _diagnostics.Rows.Clear();
        if (rows.Length != 0) _diagnostics.Rows.AddRange(rows);
    }

    private async Task RunDiagnostics()
    {
        // The first ShowPage("diag") starts a scan automatically, while the
        // navigation button / toolbar may start the same scan again. Keep it
        // single-flight: the previous result must never be overwritten by
        // a slower duplicate probe.
        if (_diagnosticsBusy || IsDisposed || Disposing) return;
        _diagnosticsBusy = true;
        _diagnosticCancelled = _diagnosticFailed = false;
        _diagnosticsQuick.Enabled = false;
        if (_diagnosticsRunButton is { IsDisposed: false } diagButtonAtStart)
        {
            diagButtonAtStart.Enabled = true;
            diagButtonAtStart.Text = "Остановить";
            SetTipIfChanged(diagButtonAtStart, "Отменить текущую проверку. Предыдущий отчёт останется доступен.");
        }
        using var cancellation = new CancellationTokenSource();
        _diagnosticsCancellation = cancellation;
        try
        {
            ShowDiagnosticProgress("Проверка", "Выполняется…");
            var progress = new Progress<string>(text =>
            {
                if (IsDisposed || Disposing || !ReferenceEquals(_diagnosticsCancellation, cancellation) ||
                    cancellation.IsCancellationRequested || _diagnostics.Rows.Count != 1) return;
                _diagnostics.Rows[0].Cells[2].Value = text;
            });
            var result = await Task.Run(() => Diagnostics.RunAllAsync(_engine, cancellation.Token, progress: progress), cancellation.Token);

            if (cancellation.IsCancellationRequested || IsDisposed || Disposing) return;
            _completedDiagnosticReport = DiagnosticPresentation.CompletedReport(result, DateTime.UtcNow);
            ShowDiagnosticResults(result);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Closing Watchdog cancels pending Mihomo requests; no modal error
            // dialog may outlive the form or appear over another application.
        }
        catch (Exception ex)
        {
            _log.Error("DIAGNOSTICS-UI", "Diagnostic scan failed: " + ex);
            if (IsDisposed || Disposing || cancellation.IsCancellationRequested) return;
            DiagnosticResult[] error = [new DiagnosticResult { Status = "FAIL", Name = "Диагностика",
                Details = "Не удалось завершить проверку. Подробности записаны в журнал." }];
            _diagnosticFailed = true;
            ShowDiagnosticResults(error);
        }
        finally
        {
            if (ReferenceEquals(_diagnosticsCancellation, cancellation))
                _diagnosticsCancellation = null;
            _diagnosticsBusy = false;
            if (!IsDisposed && !Disposing)
            {
                _diagnosticCancelled = cancellation.IsCancellationRequested;
                if (_diagnosticCancelled)
                {
                    _diagnostics.Rows.Clear();
                    _diagnosticsSummary.Text = "Проверка отменена. Для повтора нажмите «Проверить всё».";
                }
                _diagnosticsQuick.Enabled = true;
                if (_diagnosticsRunButton is { IsDisposed: false } diagButtonAtEnd)
                {
                    diagButtonAtEnd.Enabled = true;
                    diagButtonAtEnd.Text = "Проверить всё";
                    SetTipIfChanged(diagButtonAtEnd, DiagnosticStartTip);
                }
            }
        }
    }

    // Manual-only diagnosis: unlike routine health checks, this sends ONE
    // anonymous HTTPS request through the running local Mihomo HTTP listener.
    // Share the regular diagnostic cancellation/single-flight guard so the
    // normal report cannot be overwritten by a slow second scan.
        private bool _geminiRouteBusy;

    private async Task SetGeminiRouteFromUiAsync(string target)
    {
        if (_geminiRouteBusy || IsDisposed || Disposing) return;
        _geminiRouteBusy = true;
        try
        {
            // Only alter the dedicated Gemini group. Never modify root,
            // VPN mode, DNS or the unrelated MATCH/Все остальное selector.
            var group = await _engine.Api.GetProxyAsync("Gemini", CancellationToken.None);
            if (!group.All.Contains(target, StringComparer.Ordinal))
            {
                if (CanShowPassiveDialog())
                    WatchdogDialog.Show(this,
                        "Текущий профиль Mihomo не содержит вариант «" + target +
                        "» для Gemini. Примени обновлённый Profile Script в Clash Verge и проверь список групп.",
                        "Gemini — маршрут", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (string.Equals(group.Now, target, StringComparison.Ordinal)) return;
            // A ToolStrip drop-down may own focus even while the main form
            // briefly loses ContainsFocus. Only the explicit foreground menu
            // command may open this confirmation; never show it over games.
            if (!Visible || !User32Api.IsCurrentProcessForeground()) return;
            var label = target == "Relay-сервера"
                ? "Направить трафик Gemini через Relay VPN? Выбор DNS останется прежним."
                : "Направить трафик Gemini напрямую? Выбор DNS останется прежним.";
            if (WatchdogDialog.Show(this, label, "Маршрут Gemini",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            await _engine.Api.SetProxyAsync("Gemini", target, CancellationToken.None);
            var confirmed = await _engine.Api.GetProxyAsync("Gemini", CancellationToken.None);
            if (!string.Equals(confirmed.Now, target, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    "Mihomo не подтвердил выбранный Gemini-маршрут; проверь текущую конфигурацию.");
            _log.Info("GEMINI-ROUTE", "Manually confirmed Gemini selector: " + target);
            if (CanShowPassiveDialog())
                WatchdogDialog.Show(this, "Mihomo подтвердил: Gemini → " + target +
                    ". Обнови вкладку Gemini и запусти диагностику ещё раз.\n" +
                    "При обновлении профиля Clash Verge выбор может вернуться к DIRECT.",
                    "Gemini — маршрут", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        finally { _geminiRouteBusy = false; }
    }

    private void CopyDiagnosticReport()
    {
        var report = DiagnosticPresentation.ShareReport(_completedDiagnosticReport, _diagnosticsBusy, _diagnosticCancelled, _diagnosticFailed);
        DiagnosticReport.ShowPreview(this, [report]);
    }

    private void ShowNodeDecision()
    {
        using var dialog = new NodeDecisionForm(_engine.Snapshot, _engine.Config.Preset);
        dialog.ShowDialog(this);
    }

    private async Task UpdateProviders()
    {
        // Users may double-click this action or reopen the menu while the API
        // call is pending. Never run two batches against the same providers.
        if (_providerUpdateBusy || IsDisposed || Disposing) return;
        _providerUpdateBusy = true;
        if (_providerUpdateMenuItem is { IsDisposed: false } menuItemAtStart)
        {
            menuItemAtStart.Enabled = false;
            menuItemAtStart.Text = "Обновление providers…";
        }
        using var cancellation = new CancellationTokenSource();
        _providerUpdateCancellation = cancellation;
        try
        {
            using var response = await _engine.Api.GetProvidersAsync(cancellation.Token);
            var names = response.RootElement.TryGetProperty("providers", out var providers) &&
                providers.ValueKind == System.Text.Json.JsonValueKind.Object
                    ? providers.EnumerateObject().Select(x => x.Name).ToArray()
                    : Array.Empty<string>();

            if (cancellation.IsCancellationRequested || IsDisposed || Disposing) return;
            if (names.Length == 0)
            {
                ShowProviderResult("Proxy providers не найдены. Возможно, подписка содержит только отдельные proxies.",
                    MessageBoxIcon.Information);
                return;
            }

            var updated = new List<string>(names.Length);
            var failures = 0;
            foreach (var name in names)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                try
                {
                    await _engine.Api.UpdateProviderAsync(name, cancellation.Token);
                    updated.Add(name);
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    failures++;
                    _log.Warn("PROVIDER-UI", "Update failed for " + name + ": " + ex.Message);
                }
            }

            if (_providerUpdateMenuItem is { IsDisposed: false } checkingItem)
                checkingItem.Text = "Проверяю доступность нод…";
            var results = await _engine.Api.CheckUpdatedProvidersAsync(updated, cancellation.Token);
            int healthWarnings = 0;
            for (int i = 0; i < results.Length; i++)
            {
                if (results[i] is not { } reason) continue;
                healthWarnings++;
                _log.Warn("PROVIDER-UI", $"Проверка источника «{updated[i]}» не подтверждена: {reason}");
            }

            var summary = $"Обновлено источников: {updated.Count} из {names.Length}, ошибок обновления: {failures}. " +
                $"Подтверждены проверки: {updated.Count - healthWarnings} из {updated.Count}.";
            _log.Info("PROVIDER-UI", summary);
            ShowProviderResult(summary,
                failures > 0 || healthWarnings > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _log.Error("PROVIDER-UI", "Provider refresh failed: " + ex);
            ShowProviderResult("Ошибка обновления providers: " + ex.Message, MessageBoxIcon.Error);
        }
        finally
        {
            if (ReferenceEquals(_providerUpdateCancellation, cancellation))
                _providerUpdateCancellation = null;
            _providerUpdateBusy = false;
            if (_providerUpdateMenuItem is { IsDisposed: false } menuItemAtEnd)
            {
                menuItemAtEnd.Enabled = true;
                menuItemAtEnd.Text = "Обновить источники нод и проверить доступность";
            }
        }
    }

    private void ShowProviderResult(string message, MessageBoxIcon icon)
    {
        // An update can complete after the user switched to a fullscreen game.
        // Keep its outcome in the journal without opening a surprise dialog.
        if (CanShowPassiveDialog())
            WatchdogDialog.Show(this, message, "Providers", MessageBoxButtons.OK, icon);
        else
            _log.Info("PROVIDER-UI", "Result available in journal: " + message);
    }

    private void RunInstalledTool(string name)
    {
        var path = Path.Combine(Paths.Root, name);
        if (!File.Exists(path))
        {
            WatchdogDialog.Show(this, "Файл не найден: " + path,
                "Сервисное действие", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _log.Error("UI-TOOLS", "Cannot start " + name + ": " + ex);
            WatchdogDialog.Show(this, "Не удалось выполнить сервисное действие: " + ex.Message,
                "Сервисное действие", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async Task CloseAllConnections()
    {
        if (_connectionCloseBusy || IsDisposed || Disposing || _showClosedConnections ||
            !CanUseConnections(_snap) || _snap.Connections.Count == 0) return;
        var observed = _snap;
        var count = observed.Connections.Count;
        if (WatchdogDialog.Show(this,
                $"Закрыть все {count:N0} активных соединений Mihomo?\r\n\r\n" +
                "Программы и игры могут автоматически переподключиться.",
                "Закрыть все соединения", MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        if (!observed.ConnectionsFresh || !CanUseConnections(_snap) || observed.ConnectionsEpoch != _snap.ConnectionsEpoch ||
            _showClosedConnections || IsDisposed || Disposing) return;
        _connectionCloseBusy = true;
        UpdateConnectionActionState();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        _connectionCloseCancellation = cancellation;
        try
        {
            await _engine.Api.DeleteAllConnectionsAsync(cancellation.Token);
            _log.Info("CONNECTION-UI", $"Close-all requested for {count:N0} active connections.");
            _lastConnectionsRefreshUtc = DateTime.MinValue;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            _log.Warn("CONNECTION-UI", "Close-all cancelled or timed out.");
        }
        catch (Exception ex)
        {
            _log.Error("CONNECTION-UI", "Cannot close all connections: " + ex);
            if (!IsDisposed && !Disposing && Visible && ContainsFocus)
                WatchdogDialog.Show(this, "Не удалось закрыть все соединения. Подробности записаны в журнал.",
                    "Соединения", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            if (ReferenceEquals(_connectionCloseCancellation, cancellation))
                _connectionCloseCancellation = null;
            _connectionCloseBusy = false;
            if (!IsDisposed && !Disposing) UpdateConnectionActionState();
        }
    }

    private async Task CloseSelectedConnection()
    {
        // The same action is offered by a button and context menu. Take one
        // snapshot of the selected connection ID, then block concurrent
        // DELETEs so a double click cannot produce a misleading 404 error.
        if (_connectionCloseBusy || IsDisposed || Disposing ||
            _showClosedConnections || !CanUseConnections(_snap) ||
            _connections.SelectedRows.Count != 1) return;
        var id = ConnectionDisplay.SelectedId(_visibleConnections, _connections.SelectedRows[0].Index);
        if (string.IsNullOrWhiteSpace(id) || !_snap.Connections.Any(c => c.Id == id)) return;

        _connectionCloseBusy = true;
        if (_connectionCloseButton is { IsDisposed: false } closeButtonAtStart)
            closeButtonAtStart.Enabled = false;
        if (_connectionCloseMenuItem is { IsDisposed: false } closeMenuAtStart)
            closeMenuAtStart.Enabled = false;
        // A stalled Mihomo DELETE must not permanently disable the action.
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        _connectionCloseCancellation = cancellation;
        try
        {
            await _engine.Api.DeleteConnectionAsync(id, cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            _log.Warn("CONNECTION-UI", "Close selected connection cancelled or timed out.");
        }
        catch (Exception ex)
        {
            _log.Error("CONNECTION-UI", "Cannot close selected connection: " + ex);
            if (!IsDisposed && !Disposing && Visible && ContainsFocus)
                WatchdogDialog.Show(this, "Не удалось закрыть соединение. Подробности записаны в журнал.",
                    "Соединение", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            if (ReferenceEquals(_connectionCloseCancellation, cancellation))
                _connectionCloseCancellation = null;
            _connectionCloseBusy = false;
            if (_connectionCloseButton is { IsDisposed: false } closeButtonAtEnd)
                closeButtonAtEnd.Enabled = true;
            if (_connectionCloseMenuItem is { IsDisposed: false } closeMenuAtEnd)
                closeMenuAtEnd.Enabled = true;
            UpdateConnectionActionState();
        }
    }

    private void TryShowFirstRunTutorial()
    {
        if (!_firstRunTutorialPending || _firstRunTutorialShowing ||
            !CanShowPassiveDialog()) return;
        _firstRunTutorialPending = false;
        _firstRunTutorialShowing = true;
        try { ShowOnboarding(); }
        finally { _firstRunTutorialShowing = false; }
    }

    private void ShowOnboarding()
    {
        // Explicit opening from Help supersedes any queued first-run dialog.
        _firstRunTutorialPending = false;
        using var onboarding = new OnboardingForm(() =>
        {
            _uiPrefs.OnboardingCompleted = true;
            _uiPrefs.Save();
        });
        onboarding.ShowDialog(this);
    }

    private const string ProfileUpdateCaption = "Обновить профиль подписки";
    private const string ProfileUpdateSuccess = "Обновление профиля успешно";
    private bool _profileUpdateBusy;
    private Button ProfileUpdateButton(string caption = ProfileUpdateCaption)
    {
        var button = Btn(caption);
        ConfigureToolbarButton(button);
        button.Width = Math.Max(button.Width, TextRenderer.MeasureText(ProfileUpdateSuccess, Font).Width +
            button.Padding.Horizontal + LogicalToDeviceUnits(16));
        var resetCaption = CaptionReset(button, caption, "Обновляет активную подписку штатной кнопкой Clash Verge и проверяет дату её обновления.");
        button.Click += async (_, _) =>
        {
            if (_profileUpdateBusy) return;
            _profileUpdateBusy = true;
            resetCaption.Stop();
            button.Enabled = false;
            button.Text = "Обновляю…";
            try
            {
                await ProfileRefresh.RunAsync(this);
                if (!IsDisposed && !button.IsDisposed)
                {
                    button.Text = ProfileUpdateSuccess;
                    resetCaption.Start();
                }
            }
            catch (Exception ex)
            {
                if (!button.IsDisposed) button.Text = caption;
                if (!IsDisposed) WatchdogDialog.Show(this, ex is OperationCanceledException ? "Clash Verge не подтвердил обновление за 50 секунд. Проверьте состояние подписки." : ex is InvalidOperationException ? ex.Message : "Не удалось проверить профиль. Откройте раздел «Профили» в Clash Verge.", "Обновление профиля");
            }
            finally
            {
                _profileUpdateBusy = false;
                if (!button.IsDisposed) button.Enabled = true;
            }
        };
        return button;
    }

    private async void OpenClashVerge()
    {
        try
        {
            if (await ClashVergeWindow.TryShowAsync(ClashSetup.DefaultDirectory, CancellationToken.None)) return;
            var window = IntPtr.Zero;
            foreach (var process in Process.GetProcesses())
            {
                try
                {
                    if (process.ProcessName.Contains("clash", StringComparison.OrdinalIgnoreCase) &&
                        process.ProcessName.Contains("verge", StringComparison.OrdinalIgnoreCase) &&
                        process.MainWindowHandle != IntPtr.Zero)
                    {
                        window = process.MainWindowHandle;
                        break;
                    }
                }
                catch { }
                finally { process.Dispose(); }
            }

            if (window != IntPtr.Zero)
            {
                User32Api.ShowWindowAsync(window, 9);
                User32Api.SetForegroundWindow(window);
                return;
            }

            // A second instance asks Verge's own singleton server to restore its tray window.
            foreach (var process in Process.GetProcessesByName("clash-verge"))
            {
                using (process)
                {
                    string? executable;
                    try { executable = process.MainModule?.FileName; }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { continue; }
                    if (executable is null || !string.Equals(Path.GetFileName(executable), "clash-verge.exe", StringComparison.OrdinalIgnoreCase)) continue;
                    Process.Start(new ProcessStartInfo(executable) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden });
                    return;
                }
            }
            if (CanShowPassiveDialog())
                WatchdogDialog.Show(this,
                    "Запущенное окно Clash Verge не найдено. Открой Clash Verge обычным способом — Watchdog продолжает работать независимо от того, открыто его окно или свёрнуто в трей.",
                    "Clash Verge", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            _log.Error("CLASH-VERGE-UI", ex.ToString());
            if (CanShowPassiveDialog())
                WatchdogDialog.Show(this, ex.Message, "Clash Verge", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // Catch a real Windows minimize command before WS_MINIMIZE paints a
    // taskbar frame. Hide-to-tray is an app action, not a normal minimize.
    // This also handles SC_MINIMIZE delivered via the system menu/Alt+Space.
    protected override void WndProc(ref Message m)
    {
        const int wmSysCommand = 0x0112;
        const long scMinimize = 0xF020;
        if (m.Msg == wmSysCommand &&
            (m.WParam.ToInt64() & 0xFFF0L) == scMinimize &&
            !IsDisposed && !Disposing && !_allowExit && _tray.Icon is not null)
        {
            HideToTray();
            m.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        DarkTitleBar.ApplyCaption(this);
    }

    private void OpenMonitorFromTray(string origin)
    {
        if (IsDisposed || Disposing) return;
        try
        {
            _log.Info("TRAY", "Restore requested from " + origin +
                $"; visible={Visible}; taskbar={ShowInTaskbar}; state={WindowState}");
            ShowMonitor();
        }
        catch (Exception ex)
        {
            // A bad window handle or an unexpected WinForms restore error must
            // never tear down the background Watchdog engine.
            _log.Error("TRAY-RESTORE", "Tray activation failed: " + ex);
        }
    }

    private void ShowMonitor()
    {
        if (IsDisposed || Disposing) return;
        if (_hidingToTray)
        {
            // A minimize action may still be removing the native taskbar handle.
            // Retry once the current Windows message completes.
            try { BeginInvoke((Action)ShowMonitor); }
            catch (Exception ex) { _log.Error("TRAY-RESTORE", "Restore queue failed: " + ex); }
            return;
        }

        try
        {
            _trayRestoreRefreshTimer.Stop();
            // Changing ShowInTaskbar while visible recreates the HWND and
            // can leave an unpainted taskbar preview. Recreate only while hidden.
            if (Visible && !ShowInTaskbar) Hide();
            WindowState = FormWindowState.Normal;
            if (!ShowInTaskbar) ShowInTaskbar = true;
            if (!Visible) Show();

            // Saved positions from a removed display should never strand the UI.
            if (!Screen.AllScreens.Any(screen => screen.WorkingArea.IntersectsWith(Bounds)))
            {
                var desktop = (Screen.PrimaryScreen ?? Screen.FromRectangle(Bounds)).WorkingArea;
                Bounds = UiWindowPlacement.Restore(
                    Bounds, DeviceDpi, DeviceDpi, desktop, MinimumSize);
            }

            BringToFront();
            Activate();
            SetTransientUiActive(true);
            Invalidate(true);

            // WM_PAINT should be processed before refreshing heavyweight grids
            // and charts. Do not queue those immediately with BeginInvoke.
            _trayRestoreRefreshTimer.Start();
            _log.Info("TRAY-RESTORE",
                $"UI shown; visible={Visible}; taskbar={ShowInTaskbar}; state={WindowState}; handle={IsHandleCreated}");
        }
        catch (Exception ex)
        {
            _log.Error("TRAY-RESTORE", "Unable to show main window: " + ex);
        }
    }

    private void RestartSelf()
    {
        try
        {
            var exe = Application.ExecutablePath;
            var start = new ProcessStartInfo(exe) { UseShellExecute = false };
            start.ArgumentList.Add("--tray");
            start.ArgumentList.Add("--wait-for-pid");
            start.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            Process.Start(start);
            _allowExit = true;
            Close();
        }
        catch (Exception ex)
        {
            _log.Error("RESTART-UI", ex.ToString());
            if (CanShowPassiveDialog())
                WatchdogDialog.Show(this, ex.Message, "Перезапуск", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static string Short(string s, int n) =>
        string.IsNullOrEmpty(s) ? "—" : s.Length <= n ? s : s[..Math.Max(1, n - 1)] + "…";

    private static string Bytes(long b) =>
        b < 1024 ? b + " B" :
        b < 1024 * 1024 ? (b / 1024.0).ToString("0.0") + " KB" :
        b < 1024L * 1024 * 1024 ? (b / 1024.0 / 1024).ToString("0.0") + " MB" :
        (b / 1024.0 / 1024 / 1024).ToString("0.00") + " GB";

    private void SaveWindowState()
    {
        try
        {
            var bounds = _appliedMode == UiMode.Compact ? _normalBounds :
                WindowState == FormWindowState.Minimized ? RestoreBounds : Bounds;
            Paths.AtomicWriteJson(Path.Combine(Paths.Root, "ui-state.json"),
                new { Bounds = bounds, SavedDpi = DeviceDpi, WindowState = WindowState.ToString() });
        }
        catch { }
    }

    private void LoadWindowState()
    {
        try
        {
            var p = Path.Combine(Paths.Root, "ui-state.json");
            if (!File.Exists(p)) return;
            using var d = System.Text.Json.JsonDocument.Parse(File.ReadAllText(p));
            var b = d.RootElement.GetProperty("Bounds");
            var r = new Rectangle(
                b.GetProperty("X").GetInt32(),
                b.GetProperty("Y").GetInt32(),
                b.GetProperty("Width").GetInt32(),
                b.GetProperty("Height").GetInt32());

            // Clamp saved position to the visible working area. Windows may have
            // fewer monitors or a different display scale than on the last run.
            if (r.Width < 100 || r.Height < 100) return;
            // Largest overlap (or nearest screen if disconnected), rather than
            // the first arbitrary monitor that intersects the old rectangle.
            var screen = Screen.FromRectangle(r);
            if (screen == null) return;
            var work = screen.WorkingArea;
            // ui-state.json versions before the DPI update have no SavedDpi
            // property and are intentionally restored at their original size.
            var savedDpi = d.RootElement.TryGetProperty("SavedDpi", out var dpi) &&
                dpi.ValueKind == System.Text.Json.JsonValueKind.Number && dpi.TryGetInt32(out var value)
                    ? value : 0;
            var destinationDpi = UiWindowPlacement.GetDpiForRectangle(r, DeviceDpi);
            Bounds = UiWindowPlacement.Restore(r, savedDpi, destinationDpi, work, MinimumSize);
        }
        catch { }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            // Disarm before child HWND destruction, which raises mouse-leave.
            _toolTipsShuttingDown = true;
            try { _tips.Active = false; _tips.RemoveAll(); }
            catch (Exception ex) { _log.Warn("UI-DISPOSE", "Tooltip teardown was not clean: " + ex.Message); }
            _engine.SnapshotChanged -= OnSnapshotChanged;
            _uiHang.Dispose();
            _archiveCancellation?.Cancel();
            _chartQueryCancellation?.Cancel();
            _diagnosticsCancellation?.Cancel();
            _providerUpdateCancellation?.Cancel();
            _connectionCloseCancellation?.Cancel();
            _manualSpeedCancellation?.Cancel();
            _archiveSearch?.Cancel();
            _uiTimer.Stop();
            _pagePreferenceSaveTimer.Stop();
            _settingsFilterTimer.Stop();
            _logFilterTimer.Stop();
            _chartTimer.Stop();
            _uiHeartbeatTimer.Stop();
            _updateCheckTimer.Stop();
            _uiTimer.Dispose();
            _gridTipTimer.Dispose();
            _pagePreferenceSaveTimer.Dispose();
            _settingsFilterTimer.Dispose();
            _logFilterTimer.Dispose();
            _trayRestoreRefreshTimer.Dispose();
            _chartTimer.Dispose();
            _uiHeartbeatTimer.Dispose();
            _updateCheckTimer.Dispose();
            _tray.Visible = false;
            _tray.Dispose();
            _trayMenu.Dispose();
            _tips.Dispose();
            _dynamicIcon?.Dispose();
            _boldGridFont.Dispose();
            _metricFontCompact.Dispose();
            _metricFontNormal.Dispose();
            _uiPrefs.Save();
            SaveWindowState();
        }
        base.Dispose(disposing);
    }
}

// Buffered, owner-controlled background surfaces reduce repaint flicker without
// applying WS_EX_COMPOSITED to the entire form (which can starve input on large grids).
internal class BufferedUiTableLayoutPanel : TableLayoutPanel
{
    public BufferedUiTableLayoutPanel()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
    }
}

internal sealed class BufferedUiPanel : Panel
{
    public BufferedUiPanel()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
    }
}

// Real text labels with subtle native GDI outlines; no additional child
// controls, timers or icon allocations during the 2 Hz status refresh.
internal sealed class OutlinedUiLabel : Label
{
    public OutlinedUiLabel()
    {
        AutoSize = false;
    }

    protected override void OnPaintBackground(PaintEventArgs e) =>
        UiCorners.PaintSurface(e.Graphics, this, 5, DarkUiPalette.Border);
}

internal sealed class OutlinedUiField : BufferedUiTableLayoutPanel
{
    protected override void OnPaintBackground(PaintEventArgs e) =>
        UiCorners.PaintSurface(e.Graphics, this, 7, DarkUiPalette.Border);
}

internal sealed class SurfaceCardPanel : Panel
{
    public SurfaceCardPanel()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        Padding = new Padding(4);
    }

    protected override void OnPaintBackground(PaintEventArgs e) =>
        UiCorners.PaintSurface(e.Graphics, this, 9, DarkUiPalette.Border);
}

internal sealed class SmoothDataGridView : DataGridView
{
    public SmoothDataGridView() { DoubleBuffered = true; }
}

internal static class DwmApi
{
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}

internal static class User32Api
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    public static bool IsCurrentProcessForeground()
    {
        // An owned dialog is OK; a fullscreen game from another process is not.
        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero) return false;
        GetWindowThreadProcessId(foreground, out var processId);
        return processId == (uint)Environment.ProcessId;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    public static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);
}

internal static class IconFactory
{
    public static Icon Make(StatusSignal signal, int done, int total)
    {
        // Windows scales this vector-like 32px source to a 16px tray icon.
        // Every state has its own glyph; meaning is not conveyed by color alone.
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);
        using var appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        if (appIcon is not null) g.DrawIcon(appIcon, new Rectangle(0, 0, 32, 32));
        else g.DrawString("W", SystemFonts.DefaultFont, Brushes.White, 2, 2);
        if (signal.Kind != TraySignalKind.Healthy)
        {
        using var bg = new SolidBrush(signal.Color);
        g.FillEllipse(Brushes.White, 17, 17, 15, 15);
        g.FillEllipse(bg, 18, 18, 13, 13);
        using var stroke = new Pen(Color.White, 1.7f)
        {
            StartCap = System.Drawing.Drawing2D.LineCap.Round,
            EndCap = System.Drawing.Drawing2D.LineCap.Round,
            LineJoin = System.Drawing.Drawing2D.LineJoin.Round
        };
        switch (signal.Kind)
        {
            case TraySignalKind.Error:
                g.DrawLine(stroke, 22, 22, 27, 27);
                g.DrawLine(stroke, 27, 22, 22, 27);
                break;
            case TraySignalKind.Warning:
                g.DrawLine(stroke, 24, 20, 24, 25);
                g.FillEllipse(Brushes.White, 23, 27, 2, 2);
                break;
            case TraySignalKind.Paused:
                g.FillRectangle(Brushes.White, 21, 21, 2, 7);
                g.FillRectangle(Brushes.White, 26, 21, 2, 7);
                break;
            case TraySignalKind.Offline:
                g.DrawArc(stroke, 21, 20, 7, 7, 195, 290);
                g.FillEllipse(Brushes.White, 23, 27, 2, 2);
                break;
            default:
                if (total > 0)
                    g.DrawArc(stroke, 21, 21, 7, 7, -90,
                        359f * Math.Clamp(done / (float)total, 0f, 1f));
                else
                    g.DrawArc(stroke, 21, 21, 7, 7, -70, 270);
                break;
        }
        }
        var handle = bmp.GetHicon();
        try { return (Icon)Icon.FromHandle(handle).Clone(); }
        finally { NativeMethods.DestroyIcon(handle); }
    }

    private static class NativeMethods
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern bool DestroyIcon(IntPtr hIcon);
    }
}
