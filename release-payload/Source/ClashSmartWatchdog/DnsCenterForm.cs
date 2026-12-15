using System.Collections.Concurrent;
using YamlDotNet.RepresentationModel;

namespace ClashSmartWatchdog;

internal sealed class DnsCenterForm : Form
{
    private readonly WatchdogEngine _engine;
    private readonly AppLog _log;
    private readonly ToolTip _help;
    internal const string DnsChoiceTitle = "Выбор и проверка DNS";
    private const string ApplyDomainsText = "Применить к доменам", UseWindowsText = "Вернуть DNS Windows";
    private const string ApplyHint = "Покажет список доменных правил, которые изменятся в Clash Verge. Потребуется подтверждение.";
    private const string WindowsHint = "Для этих доменов Mihomo обратится к Windows. При включённом TUN ответ может дать сам Mihomo. Настройки роутера сохранятся.";
    private const string CheckAllHelp = "Проверяет все DNS из списка. Во время проверки можно остановиться и сохранить уже полученные результаты.";
    private readonly CancellationTokenSource _cancel = new();
    private readonly DarkOptionComboBox _providers = new() { Dock = DockStyle.Fill,
        BackColor = DarkUiPalette.Surface2, ForeColor = DarkUiPalette.Text };
    private readonly DataGridView _results = new();
    private readonly Dictionary<int, List<DiagnosticResult>> _history = new();
    private readonly Dictionary<int, DateTime> _checkedAt = new();
    private readonly Dictionary<int, (DnsTestStamp Stamp, RouteView Route)> _testedRoutes = new();
    private readonly record struct RouteView(string Group, string Node, string Mode, DateTime LastSwitchUtc);
    private RouteView ObservedRoute
    {
        get
        {
            var s = _engine.Snapshot;
            return new(s.ManagedGroup, s.CurrentNode, s.MihomoMode, s.LastSwitchUtc);
        }
    }
    private readonly System.Windows.Forms.Timer _freshness = new() { Interval = 5000 };
    private readonly Label _progress = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight,
        ForeColor = DarkUiPalette.ServiceText, AutoEllipsis = true };
    private const string TunHint = "При TUN это нормально. По виртуальному адресу нельзя проверить DNS роутера. Для проверки сайтов откройте «Доступ к сервисам».";
    private readonly Label _summary = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Font = new Font("Segoe UI", 10, FontStyle.Bold), ForeColor = Color.FromArgb(187, 203, 224) };
    private readonly RichTextBox _status = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None,
        ScrollBars = RichTextBoxScrollBars.Vertical, DetectUrls = false, BackColor = Color.FromArgb(10, 19, 33), ForeColor = DarkUiPalette.Text };
    private readonly Button _check = ActionButton("Проверить DNS"), _apply = ActionButton(ApplyDomainsText, UseWindowsText), _recover = ActionButton("Восстановить DNS", "Отменить DNS");
    private readonly Button _all = ActionButton("Проверить все");
    private readonly Button _viewDetails = ActionButton("Подробности замера"), _backToComparison = ActionButton("К выбору DNS");
    private const int ServicesTab = 0, ComparisonTab = 1, DetailsTab = 2;
    private const int ProfileColumn = 5;
    private readonly DarkTabHost _views = new();
    private readonly DataGridView _comparison = new();
    private readonly DataGridView _services = new();
    private readonly Button _checkServices = ActionButton("Проверить доступ"), _share = ActionButton("Поделиться диагностикой…");
    private DiagnosticResult[] _serviceDns = [], _serviceHttps = [];
    private string[] _serviceRoutes = [];
    private string[] _reportedRoutes = [];
    private DateTime _servicesChecked;
    private CancellationTokenSource? _run;
    private RulesService? _service;
    private readonly Label _current = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = DarkUiPalette.Text, AutoEllipsis = true, Text = "Основной DNS · читаю профиль…" };
    private readonly Label _domainDns = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = DarkUiPalette.ServiceText, AutoEllipsis = true, Text = "По правилам доменов · читаю профиль…" };
    private readonly Label _httpsRoute = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = DarkUiPalette.Muted, AutoEllipsis = true, Text = "Маршрут HTTPS · запустите проверку доступа" };
    private int _readGeneration;
    private (DateTime WriteUtc, long Length)? _dnsFileStamp;
    private ProfileDns? _profileDns;
    private bool _selectedByUser;
    private int _tested = -1;
    private bool _busy;

    internal DnsCenterForm(WatchdogEngine engine, AppLog log)
    {
        _engine = engine; _log = log; Text = "DNS и доступ к сервисам"; StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        ClientSize = new Size(900, 650); MinimumSize = new Size(760, 560); AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.5f); BackColor = Color.FromArgb(10, 19, 33); ForeColor = Color.FromArgb(232, 237, 247);
        DarkNativeTheme.Apply(this);
        DarkTitleBar.Apply(this);
        _checkServices.BackColor = DarkUiPalette.ServiceSurface;
        _checkServices.ForeColor = DarkUiPalette.ServiceText;
        _checkServices.FlatAppearance.BorderColor = DarkUiPalette.ServiceBorder;
        _checkServices.FlatAppearance.MouseOverBackColor = DarkUiPalette.ServiceHover;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), ColumnCount = 1, RowCount = 7 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 81));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 58)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48)); Controls.Add(layout);
        layout.Controls.Add(new Label { Text = "DNS и доступ к сервисам", Font = new Font("Segoe UI", 15, FontStyle.Bold), Dock = DockStyle.Fill }, 0, 0);
        var activePanel = new OutlinedUiField { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1, Margin = new Padding(0, 0, 0, 8),
            Padding = new Padding(10, 0, 10, 0), BackColor = DarkUiPalette.Surface2 };
        for (int i = 0; i < 3; i++) activePanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / 3));
        activePanel.Controls.Add(_current, 0, 0);
        activePanel.Controls.Add(_domainDns, 0, 1);
        activePanel.Controls.Add(_httpsRoute, 0, 2);
        layout.Controls.Add(activePanel, 0, 1);
        var selector = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3 }; selector.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); selector.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
        selector.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 148));
        foreach (var p in DnsEndpointDiagnostics.SelectableProviders) _providers.Items.Add(p.Name);
        _providers.SelectedIndex = 0;
        DarkNativeTheme.Apply(_providers);
        selector.Controls.Add(_providers, 0, 0); selector.Controls.Add(_check, 1, 0); selector.Controls.Add(_all, 2, 0); layout.Controls.Add(selector, 0, 2);
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 164));
        _summary.AutoEllipsis = true;
        header.Controls.Add(_summary, 0, 0);
        header.Controls.Add(_progress, 1, 0);
        layout.Controls.Add(header, 0, 3);
        _check.BackColor = _checkServices.BackColor;
        _check.ForeColor = _checkServices.ForeColor;
        _check.FlatAppearance.BorderColor = _checkServices.FlatAppearance.BorderColor;
        _check.FlatAppearance.MouseOverBackColor = _checkServices.FlatAppearance.MouseOverBackColor;
        _all.BackColor = Color.FromArgb(36, 87, 161);
        _results.Dock = DockStyle.Fill; _results.ReadOnly = true; _results.AllowUserToAddRows = false; _results.AllowUserToDeleteRows = false; _results.RowHeadersVisible = false; _results.BackgroundColor = Color.FromArgb(13, 22, 38); _results.BorderStyle = BorderStyle.None;
        _results.DefaultCellStyle.BackColor = Color.FromArgb(13, 22, 38); _results.DefaultCellStyle.ForeColor = Color.White; _results.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(20, 37, 62); _results.ColumnHeadersDefaultCellStyle.ForeColor = Color.White; _results.EnableHeadersVisualStyles = false;
        _results.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Проверка", Width = 171 }); _results.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Результат", Width = 115 }); _results.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Что это значит", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill });
        _results.SelectionMode = DataGridViewSelectionMode.FullRowSelect; _results.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        _results.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        DarkNativeTheme.Apply(_results);
        _comparison.Dock = DockStyle.Fill; _comparison.ReadOnly = true;
        _comparison.AllowUserToAddRows = false; _comparison.AllowUserToDeleteRows = false;
        _comparison.RowHeadersVisible = false; _comparison.MultiSelect = false;
        _comparison.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _comparison.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _comparison.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCellsExceptHeaders;
        _comparison.BackgroundColor = _results.BackgroundColor;
        _comparison.DefaultCellStyle = _results.DefaultCellStyle.Clone();
        _comparison.ColumnHeadersDefaultCellStyle = _results.ColumnHeadersDefaultCellStyle.Clone();
        _comparison.EnableHeadersVisualStyles = false;
        foreach (var title in new[] { "DNS", "Gemini", "YouTube", "Discord", "Итог", "В профиле" })
            _comparison.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = title, SortMode = DataGridViewColumnSortMode.NotSortable });
        _comparison.Columns[0].FillWeight = 177;
        _comparison.Columns[0].MinimumWidth = 136;
        _comparison.Columns[4].FillWeight = 117;
        _comparison.Columns[4].ToolTipText = "Доля запросов с публичным IPv4. Откройте строку двойным щелчком для пояснения.";
        _comparison.Columns[ProfileColumn].ToolTipText = "Двойной щелчок по отметке покажет доменные правила профиля.";
        _comparison.Columns[ProfileColumn].FillWeight = 155;
        _comparison.Columns[ProfileColumn].MinimumWidth = 146;
        _comparison.Columns[ProfileColumn].DisplayIndex = 1;
        foreach (var provider in DnsEndpointDiagnostics.SelectableProviders)
            _comparison.Rows.Add(provider.Url == "system" ? "DNS Windows" : provider.Name, "—", "—", "—", "Не проверен", "—");
        _comparison.CurrentCellChanged += (_, _) => {
            if (_comparison.CurrentRow is { } row && _views.SelectedIndex == ComparisonTab &&
                _providers.SelectedIndex != row.Index)
                _providers.SelectedIndex = row.Index;
        };
        _providers.SelectedIndexChanged += (_, _) => {
            var selected = _providers.SelectedIndex;
            // CurrentCellChanged can update the combo while the grid is still
            // processing a click. Preserve that cell instead of reentering WinForms.
            if (selected >= 0 && _comparison.CurrentRow?.Index != selected)
                _comparison.CurrentCell = _comparison.Rows[selected].Cells[0];
        };
        DarkNativeTheme.Apply(_comparison);
        _comparison.CellDoubleClick += (_, e) =>
        {
            if (e.ColumnIndex == ProfileColumn && OpenDomainRules(e.RowIndex)) return;
            if (e.RowIndex >= 0) _views.SelectTab(DetailsTab);
        };
        _comparison.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter || _comparison.CurrentCell is not { } cell) return;
            e.SuppressKeyPress = true;
            if (cell.ColumnIndex != ProfileColumn || !OpenDomainRules(cell.RowIndex)) _views.SelectTab(DetailsTab);
        };
        _services.Dock = DockStyle.Fill; _services.ReadOnly = true;
        _services.AllowUserToAddRows = false; _services.AllowUserToDeleteRows = false;
        _services.RowHeadersVisible = false; _services.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _services.BackgroundColor = _results.BackgroundColor;
        _services.DefaultCellStyle = _results.DefaultCellStyle.Clone();
        _services.ColumnHeadersDefaultCellStyle = _results.ColumnHeadersDefaultCellStyle.Clone();
        _services.EnableHeadersVisualStyles = false;
        _services.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        _services.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        foreach (var title in new[] { "Сервис", "Маршрут Mihomo", "DNS · IPv4", "HTTPS" })
            _services.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = title, SortMode = DataGridViewColumnSortMode.NotSortable });
        _services.Columns[1].FillWeight = 160;
        foreach (var service in DnsEndpointDiagnostics.Services)
            _services.Rows.Add(service.Name, "—", "—", "—");
        _services.Rows[0].Cells[0].ToolTipText = "Откройте строку двойным щелчком или клавишей Enter для проверки правил и маршрута Gemini.";
        _services.CellDoubleClick += async (_, e) => { if (e.RowIndex == 0) await ShowGeminiDetailsAsync(); };
        _services.KeyDown += async (_, e) =>
        {
            if (e.KeyCode != Keys.Enter || _services.CurrentRow?.Index != 0) return;
            e.Handled = true;
            e.SuppressKeyPress = true;
            await ShowGeminiDetailsAsync();
        };
        DarkNativeTheme.Apply(_services);
        foreach (var grid in new[] { _services, _comparison, _results })
        {
            foreach (DataGridViewColumn column in grid.Columns) column.SortMode = DataGridViewColumnSortMode.NotSortable;
            grid.BorderStyle = BorderStyle.None;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.MultiSelect = false;
            grid.GridColor = DarkUiPalette.Border;
            grid.RowTemplate.Height = 34;
            grid.ColumnHeadersHeight = 34;
            grid.DefaultCellStyle.Padding = new Padding(8, 4, 8, 4);
            grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(31, 55, 83);
            grid.DefaultCellStyle.SelectionForeColor = DarkUiPalette.Text;
            grid.AlternatingRowsDefaultCellStyle.BackColor = DarkUiPalette.Surface2;
            foreach (DataGridViewRow row in grid.Rows) row.MinimumHeight = 30;
        }
        for (int col = 1; col <= 4; col++)
        {
            _comparison.Columns[col].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            _comparison.Columns[col].HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
            _comparison.Columns[col].DefaultCellStyle.Padding = new Padding(3, 5, 3, 5);
        }
        foreach (DataGridViewRow row in _comparison.Rows) row.Height = 34;
        static Control GridPage(DataGridView grid)
        {
            var frame = new SurfaceCardPanel { Dock = DockStyle.Fill, BackColor = grid.BackgroundColor };
            frame.Controls.Add(grid);
            return frame;
        }
        _views.AddTab("Доступ к сервисам", GridPage(_services));
        _views.AddTab(DnsChoiceTitle, GridPage(_comparison));
        _views.AddTab("Подробности", GridPage(_results));
        _help = UiHelp.ForDialog(this);
        _providers.SelectedIndexChanged += (_, _) => ShowSelected();
        UiHelp.BindTabButtons(_help, _views);
        UiHelp.Set(_help, _httpsRoute, "Маршрут определяется для фактической HTTPS-проверки через Mihomo.");
        DarkNativeTheme.Apply(_status);
        UiHelp.Set(_help, _providers, "Выберите DNS для проверки. Сам выбор настройки Clash Verge не меняет.");
        _providers.DropDown += (_, _) => _help.Hide(_providers);
        UiHelp.Set(_help, _check, "Проверяет, отвечает ли выбранный DNS на запросы для Gemini, YouTube и Discord.");
        UiHelp.Set(_help, _all, CheckAllHelp);
        UiHelp.Set(_help, _checkServices, "Проверяет DNS и подключение к пяти сервисам через действующие настройки.");
        UiHelp.Set(_help, _share, "Открывает краткий отчёт о доступности сервисов для копирования.");
        UiHelp.Set(_help, _viewDetails, "Показывает адрес DNS, проверяемые домены и причину каждого результата.");
        UiHelp.Set(_help, _backToComparison, "Возвращает к общей таблице DNS-серверов.");
        UiHelp.Set(_help, _apply, ApplyHint);
        UiHelp.Set(_help, _recover, "Восстанавливает прерванную операцию или отменяет последнее применение DNS, если профиль не менялся извне.");
        foreach (var grid in new[] { _services, _comparison, _results }) UiHelp.BindGrid(this, _help, grid);
        layout.Controls.Add(_views, 0, 4);
        _status.Text = "DNS-ответ не гарантирует доступ к Gemini. HTTPS проверяется через текущий маршрут и действующий DNS."; layout.Controls.Add(_status, 0, 5);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        buttons.Controls.AddRange([_checkServices, _share, _viewDetails, _backToComparison, _apply, _recover]);
        layout.Controls.Add(buttons, 0, 6);
        void SwitchView()
        {
            var serviceView = _views.SelectedIndex == ServicesTab;
            selector.Visible = !serviceView;
            _progress.Visible = !serviceView;
            layout.RowStyles[2].Height = serviceView ? 0 : LogicalToDeviceUnits(46);
            _apply.Visible = !serviceView;
            _recover.Text = RulesService.HasPendingDns ? "Восстановить DNS" : "Отменить DNS";
            _recover.Visible = !serviceView && (RulesService.HasPendingDns || RulesService.HasLastDns);
            _checkServices.Visible = _share.Visible = serviceView;
            _viewDetails.Visible = _views.SelectedIndex == ComparisonTab;
            _backToComparison.Visible = _views.SelectedIndex == DetailsTab;
            if (_busy && _run == null) return;
            if (serviceView)
            {
                _summary.Text = _servicesChecked == default ? "Проверка действующего соединения" : $"Последняя проверка в {_servicesChecked:HH:mm:ss}";
                _summary.ForeColor = DarkUiPalette.Muted;
                _status.Text = "HTTPS проверяет ответ сайта. Двойной щелчок по Gemini открывает проверку правил и маршрута.";
            }
            else ShowSelected();
        }
        _views.CanSelectTab = index => !_busy || (_run != null && index != ServicesTab);
        _views.SelectionChanged += (_, _) =>
        {
            SwitchView();
            // The provider may have changed while the comparison grid was hidden.
            // Wait for the new page to finish layout before reading its viewport.
            if (_views.SelectedIndex == ComparisonTab && IsHandleCreated)
                BeginInvoke((Action)RevealSelectedProvider);
        };
        SwitchView();
        _checkServices.Click += async (_, _) => await CheckServicesAsync();
        _share.Click += (_, _) => ShareServices();
        _viewDetails.Click += (_, _) => _views.SelectTab(DetailsTab);
        _backToComparison.Click += (_, _) => _views.SelectTab(ComparisonTab);
        _apply.Enabled = false;
        _check.Click += async (_, _) => await CheckAsync(false);
        _all.Click += async (_, _) => { if (_run != null) _run.Cancel(); else await CheckAsync(true); }; _apply.Click += async (_, _) => await ApplyAsync(); _recover.Click += async (_, _) => await RecoverAsync();
        _providers.SelectionChangeCommitted += (_, _) => _selectedByUser = true;
        _comparison.CellMouseDown += (_, _) => _selectedByUser = true;
        _comparison.KeyDown += (_, _) => _selectedByUser = true;
        Activated += async (_, _) => await ReadCurrentAsync();
        _freshness.Tick += (_, _) => { if (!_busy) ExpireResults(); };
        Shown += (_, _) => _freshness.Start();
        Disposed += (_, _) => _freshness.Dispose();
        FormClosed += (_, _) => { _freshness.Stop(); _cancel.Cancel(); if (!_busy) _service?.Dispose(); };
    }
    private void RevealSelectedProvider()
    {
        if (IsDisposed || Disposing || !_comparison.Visible || _views.SelectedIndex != ComparisonTab ||
            _comparison.CurrentRow is not { } row || row.Index < 0 || !row.Visible || row.Frozen) return;
        var bounds = _comparison.GetRowDisplayRectangle(row.Index, false);
        if (bounds.IsEmpty || bounds.Top < _comparison.ColumnHeadersHeight || bounds.Bottom > _comparison.ClientSize.Height)
            _comparison.FirstDisplayedScrollingRowIndex = row.Index;
    }

    internal sealed record ProfileDns(string Primary, string Domains, int[] PrimaryIndices, int PreferredIndex,
        Dictionary<int, string[]> DomainRules);

    internal static ProfileDns DescribePolicy(string runtime)
    {
        var root = new YamlTextDocument(runtime).Root;
        if (YamlTextDocument.Get(root, "dns") is not YamlMappingNode dns)
            return new("Раздел DNS отсутствует", "Нет данных", [], -1, []);
        if (!bool.TryParse(YamlTextDocument.Scalar(dns, "enable"), out var enabled) || !enabled)
            return new("DNS-модуль Mihomo выключен", "Нет данных", [], -1, []);

        static string[] Servers(YamlNode? value) => value switch
        {
            YamlSequenceNode list => list.Children.OfType<YamlScalarNode>()
                .Select(node => node.Value?.Trim()).OfType<string>().Where(text => text.Length != 0).ToArray(),
            YamlScalarNode { Value: { Length: > 0 } text } => [text.Trim()],
            _ => []
        };
        static string Address(string url) => url.Split('#', 2)[0];
        static int Known(string url)
        {
            url = Address(url);
            return Array.FindIndex(DnsEndpointDiagnostics.SelectableProviders, provider =>
                provider.Url.Equals(url == "system://" ? "system" : url, StringComparison.Ordinal));
        }
        static string Name(string address)
        {
            var i = Known(address);
            if (i >= 0) return DnsEndpointDiagnostics.SelectableProviders[i].Url == "system"
                ? "DNS Windows" : DnsEndpointDiagnostics.SelectableProviders[i].Name;
            var url = Address(address);
            return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host.Length > 0
                ? (uri.IsDefaultPort ? uri.IdnHost : $"{uri.IdnHost}:{uri.Port}")
                : System.Net.IPAddress.TryParse(url, out _) ? url : "Свой DNS";
        }
        static int[] Indices(string[] values) => values.Select(Known).Where(i => i >= 0).Distinct().ToArray();
        static string Summary(string[] values, string empty) => values.Length == 0 ? empty :
            string.Join(", ", values.Select(Name).Distinct(StringComparer.Ordinal));

        var primary = Servers(YamlTextDocument.Get(dns, "nameserver"));
        var servers = new List<string>();
        var rules = new Dictionary<int, List<string>>();
        if (YamlTextDocument.Get(dns, "nameserver-policy") is YamlMappingNode policies)
        {
            foreach (var entry in policies.Children)
            {
                if (entry.Key is not YamlScalarNode { Value: { } domain }) continue;
                var addresses = Servers(entry.Value);
                servers.AddRange(addresses);
                foreach (int index in Indices(addresses))
                {
                    if (!rules.TryGetValue(index, out var keys)) rules[index] = keys = [];
                    keys.Add(domain);
                }
            }
        }
        var preferred = rules.Where(pair => pair.Value.Count > servers.Count / 2).Select(pair => pair.Key).FirstOrDefault(-1);
        return new(Summary(primary, "Серверы не указаны"), Summary(servers.ToArray(), "Отдельных правил нет"),
            Indices(primary), preferred, rules.ToDictionary(entry => entry.Key, entry => entry.Value.ToArray()));
    }

    private async Task ReadCurrentAsync()
    {
        var generation = ++_readGeneration;
        ProfileDns current;
        (DateTime WriteUtc, long Length)? stamp = null;
        try
        {
            var path = Path.Combine(ClashSetup.DefaultDirectory, "clash-verge.yaml");
            var file = new FileInfo(path);
            stamp = (file.LastWriteTimeUtc, file.Length);
            if (stamp == _dnsFileStamp) return;
            current = await Task.Run(() => DescribePolicy(File.ReadAllText(path)));
        }
        catch (Exception)
        {
            stamp = null;
            current = new("Не удалось прочитать профиль Clash Verge", "Нет данных", [], -1, []);
        }
        if (IsDisposed || Disposing || generation != _readGeneration) return;
        if (_dnsFileStamp != stamp) ExpireResults(all: true);
        _dnsFileStamp = stamp;
        ShowProfileDns(current);
    }

    private void ShowProfileDns(ProfileDns current)
    {
        _profileDns = current;
        _current.Text = "Основной DNS · " + current.Primary;
        _domainDns.Text = "По правилам доменов · " + current.Domains;
        UiHelp.Set(_help, _current, _current.Text + ". Источник: сгенерированный профиль Clash Verge.");
        UiHelp.Set(_help, _domainDns, _domainDns.Text + ". Дважды нажмите ячейку «В профиле», чтобы увидеть домены выбранного DNS.");
        using var paint = PagePaintBatch.Begin(_comparison);
        for (int i = 0; i < _comparison.Rows.Count; i++)
        {
            var cell = _comparison.Rows[i].Cells[ProfileColumn];
            bool primary = current.PrimaryIndices.Contains(i), hasRules = current.DomainRules.TryGetValue(i, out var domains);
            cell.Value = primary && hasRules ? "Основной + правила" : primary ? "Основной" : hasRules ? "По правилам доменов" : "—";
            string tooltip = primary ? "DNS входит в основной список.\r\n" : "";
            if (domains is not null)
            {
                int visible = Math.Min(domains.Length, 60);
                tooltip += $"Правил доменов: {domains.Length}\r\n" + string.Join(", ", domains.Take(visible));
                if (visible < domains.Length) tooltip += $"\r\nИ ещё {domains.Length - visible}. Двойной щелчок откроет весь список.";
            }
            cell.ToolTipText = tooltip.Trim();
            cell.Style.ForeColor = cell.Style.SelectionForeColor = primary || hasRules ? DarkUiPalette.ServiceText : DarkUiPalette.Muted;
            cell.Style.BackColor = primary || hasRules ? DarkUiPalette.ServiceSurface : Color.Empty;
            cell.Style.SelectionBackColor = primary || hasRules ? DarkUiPalette.ServiceHover : Color.Empty;
        }
        var preferred = current.PreferredIndex >= 0 ? current.PreferredIndex :
            current.PrimaryIndices.Length == 1 ? current.PrimaryIndices[0] : -1;
        if (!_selectedByUser && !_busy && preferred >= 0) _providers.SelectedIndex = preferred;
    }

    private bool OpenDomainRules(int row)
    {
        if (_profileDns is not { } profile || !profile.DomainRules.TryGetValue(row, out var rules)) return false;
        string provider = DnsEndpointDiagnostics.SelectableProviders[row].Name;
        WatchdogDialog.Show(this, string.Join(Environment.NewLine, rules), "Правила доменов · " + provider);
        return true;
    }

    private static Button ActionButton(string text, string? alternate = null)
    {
        using var font = new Font("Segoe UI", 9.5f);
        var width = Math.Max(TextRenderer.MeasureText(text, font).Width, alternate == null ? 0 : TextRenderer.MeasureText(alternate, font).Width);
        var b = new DarkFlatButton { Text = text, Size = new Size(Math.Max(120, width + 30), 34), Margin = new Padding(0, 0, 8, 4), BackColor = Color.FromArgb(20, 37, 62), ForeColor = Color.White };
        b.FlatAppearance.BorderColor = Color.FromArgb(61, 97, 140); return b;
    }
    private void Busy(bool busy)
    {
        _busy = busy;
        _check.Enabled = _recover.Enabled = !busy;
        _recover.Text = RulesService.HasPendingDns ? "Восстановить DNS" : "Отменить DNS";
        _recover.Visible = _views.SelectedIndex != ServicesTab && (RulesService.HasPendingDns || RulesService.HasLastDns);
        _providers.Enabled = _comparison.Enabled = _backToComparison.Enabled = !busy || _run != null;
        _checkServices.Enabled = _share.Enabled = !busy;
        _viewDetails.Enabled = (!busy || _run != null) && _providers.SelectedIndex >= 0;
        _all.Enabled = !busy || _run != null;
        _apply.Enabled = CanApply;
    }
    private DnsTestStamp? FreshStamp(int index)
    {
        if (!_testedRoutes.TryGetValue(index, out var item) || item.Route != ObservedRoute) return null;
        return item.Stamp.IsFreshFor(DnsEndpointDiagnostics.SelectableProviders[index].Url, DateTime.UtcNow)
            ? item.Stamp : null;
    }
    private void ExpireResults(bool all = false)
    {
        var redisplay = false;
        foreach (var index in _testedRoutes.Keys.ToArray())
        {
            if (!all && FreshStamp(index) != null) continue;
            _testedRoutes.Remove(index);
            var outcome = _comparison.Rows[index].Cells[4];
            outcome.Value = "Устарело";
            outcome.Style.ForeColor = outcome.Style.SelectionForeColor = Color.SandyBrown;
            redisplay |= _providers.SelectedIndex == index;
        }
        if (redisplay && _views.SelectedIndex != ServicesTab) ShowSelected();
    }

    private bool UseWindows => _providers.SelectedIndex >= 0 && DnsEndpointDiagnostics.SelectableProviders[_providers.SelectedIndex].Url == "system";
    private bool CanApply => !_busy && _providers.SelectedIndex >= 0 &&
        (UseWindows || (_tested == _providers.SelectedIndex && FreshStamp(_tested) != null)) && !RulesService.HasPendingDns;
    private void ShowSelected()
    {
        int index = _providers.SelectedIndex;
        _tested = -1;
        _apply.Enabled = false;
        _results.Rows.Clear();
        if (index < 0 || _views.SelectedIndex == ServicesTab) return;

        _apply.Text = UseWindows ? UseWindowsText : ApplyDomainsText;
        UiHelp.Set(_help, _apply, UseWindows ? WindowsHint : ApplyHint);
        var provider = DnsEndpointDiagnostics.SelectableProviders[index];
        var name = UseWindows ? "DNS Windows" : provider.Name;
        var endpoint = UseWindows ? "DNS Windows · запрос может обработать Mihomo" : $"DoH через Mihomo · {provider.Url}";
        _history.TryGetValue(index, out var results);
        var state = _comparison.Rows[index].Cells[4].Value?.ToString() ?? "Не проверен";
        var passed = results?.Count(r => r.Status == "OK") ?? 0;
        var tun = results?.Any(r => r.DnsLabel == "Через TUN") == true;
        var skipped = results?.All(r => r.Status == "SKIP") == true;
        var stamp = _checkedAt.TryGetValue(index, out var time) ? $"   ·   {time:HH:mm:ss}" : "";
        var description = results == null ? state : tun && passed == 0 ? "виртуальный адрес TUN" :
            !skipped && passed == 0 ? ProbeOutcome(results) :
            skipped ? "нет соединения с прокси" : passed == 3 ? "ответил на все три запроса" : $"публичный IPv4 для {passed} из 3";
        _summary.Text = $"{name}   ·   {description}{stamp}";
        _summary.ForeColor = results == null ? DarkUiPalette.Muted : passed == 3 ? Color.LightGreen :
            tun || skipped ? DarkUiPalette.ServiceText : Color.SandyBrown;
        var advice = results == null ? "Нажмите «Проверить DNS». Выбор строки сам по себе не меняет настройки." :
            skipped ? "Для проверки DoH запустите Mihomo с локальным HTTP-прокси. DNS Windows можно проверить отдельно." :
            "Время включает соединение с DNS. Доступность сайта проверяется отдельно на вкладке «Доступ к сервисам».";
        if (results?.Any(r => r.Name == "Gemini" && r.Status == "OK") == true)
        {
            if (FreshStamp(index) != null)
            {
                _tested = index;
                advice = "Результат действует 5 минут для этого профиля и маршрута. Доступность сайта проверяется отдельно.";
            }
            else
            {
                _summary.Text = $"{name}   ·   требуется повторная проверка{stamp}";
                _summary.ForeColor = Color.SandyBrown;
                advice = "Прошло 5 минут или изменились условия проверки. Убедитесь, что активный профиль и маршрут доступны, и нажмите «Проверить DNS».";
            }
        }
        else if (!UseWindows && results != null && !skipped)
            advice = "Для смены DNS нужен публичный IPv4 для gemini.google.com. Повторите замер или выберите другой сервер.";
        else if (results == null && state is "Проверяю…" or "В очереди")
            advice = "Можно просматривать другие строки. Готовые результаты сохранятся до закрытия окна.";
        if (UseWindows) advice = tun ? TunHint : WindowsHint;
        _status.Text = _views.SelectedIndex == DetailsTab ? endpoint + "\r\n" + advice : advice;

        foreach (var (service, host) in DnsEndpointDiagnostics.Queries)
        {
            var r = results?.FirstOrDefault(candidate => candidate.Name == service);
            var row = _results.Rows[_results.Rows.Add(service + "\n" + host,
                r == null ? state : DnsCellText(r), r?.Details ?? "Ожидается проверка IPv4 для этого домена.")];
            if (r != null) SetResult(row.Cells[1], r, DnsCellText(r));
        }
        _viewDetails.Enabled = !_busy || _run != null;
        _apply.Enabled = CanApply;
    }
    internal static string DnsCellText(DiagnosticResult result) => result.Status switch
    {
        "OK" => result.ElapsedMilliseconds is { } delay ? $"{delay} мс" : "Ответ",
        "SKIP" => "Пропуск",
        _ => result.DnsLabel ?? "Нет ответа"
    };

    private static string ProbeOutcome(List<DiagnosticResult> results)
    {
        if (results.All(r => r.Status == "SKIP")) return "Пропуск";
        if (results.All(r => r.DnsLabel == "Через TUN")) return "Через TUN";
        var passed = results.Count(r => r.Status == "OK");
        if (passed > 0) return $"{passed} из {results.Count}";
        return results.Select(DnsCellText).Distinct().Count() == 1 ? DnsCellText(results[0]) : "Нет ответа";
    }
    internal bool ExerciseComparisonForSelfTest()
    {
        var tipsPresent = _views.TabButtons.Concat([_check, _all, _checkServices, _share, _viewDetails, _backToComparison, _apply, _recover])
            .All(button => _help.GetToolTip(button) is { Length: > 12 } text && text != button.Text);
        _views.SelectTab(ComparisonTab);
        var profile = DescribePolicy("""
            dns:
              enable: true
              nameserver: [https://cloudflare-dns.com/dns-query, https://doh.pub/dns-query]
              nameserver-policy:
                '+.gemini.google.com': ['https://dns.zapret.moe/dns-query#DIRECT']
                '+.notebooklm.google.com': ['https://dns.zapret.moe/dns-query']
                '+.example.test': ['https://cloudflare-dns.com/dns-query']
            """);
        ShowProfileDns(profile);
        var zapret = Array.FindIndex(DnsEndpointDiagnostics.SelectableProviders, entry => entry.Name == "Zapret DNS");
        var cloudflare = Array.FindIndex(DnsEndpointDiagnostics.SelectableProviders, entry => entry.Name == "Cloudflare");
        var profileShown = profile.Primary.Contains("doh.pub") && _domainDns.Text.Contains("Zapret DNS") && _domainDns.Text.Contains("Cloudflare") &&
            Equals(_comparison.Rows[zapret].Cells[ProfileColumn].Value, "По правилам доменов") &&
            _comparison.Rows[zapret].Cells[ProfileColumn].ToolTipText.Contains("+.notebooklm.google.com") &&
            Equals(_comparison.Rows[cloudflare].Cells[ProfileColumn].Value, "Основной + правила") &&
            _providers.SelectedIndex == zapret;
        _selectedByUser = true;
        _providers.SelectedIndex = 0;
        ShowProfileDns(profile);
        profileShown &= _providers.SelectedIndex == 0;
        ShowProfileDns(DescribePolicy("dns: { enable: false }"));
        profileShown &= Equals(_comparison.Rows[zapret].Cells[ProfileColumn].Value, "—");
        var now = DateTime.UtcNow;
        var stamp = new DnsTestStamp(DnsEndpointDiagnostics.SelectableProviders[0].Url, "profile-A-route-1", now);
        if (!stamp.IsCurrent(stamp.Provider, stamp.Context, now) ||
            stamp.IsCurrent(stamp.Provider, "profile-A-route-2", now) ||
            stamp.IsCurrent(stamp.Provider, "profile-B-route-1", now) ||
            stamp.IsCurrent(stamp.Provider, stamp.Context, now.AddMinutes(5)) ||
            stamp.IsCurrent("other", stamp.Context, now)) return false;
        _testedRoutes[0] = (stamp, ObservedRoute);
        _history[0] = [new() { Name = "Gemini", Status = "OK" }, new() { Name = "YouTube", Status = "OK" }, new() { Name = "Discord", Status = "OK" }];
        _history[1] = [new() { Name = "Gemini", Status = "WARN" }, new() { Name = "YouTube", Status = "OK" }, new() { Name = "Discord", Status = "OK" }];
        _providers.SelectedIndex = 0; ShowSelected();
        _providers.Items[0] = DnsEndpointDiagnostics.SelectableProviders[0].Name + "  ·  проверен";
        var good = _providers.SelectedIndex == 0 && _tested == 0 && _summary.Text.Contains("все три", StringComparison.Ordinal);
        using var run = new CancellationTokenSource();
        _run = run;
        Busy(true);
        var clickedCell = _comparison.Rows[1].Cells[2];
        _comparison.CurrentCell = clickedCell;
        var blocked = _providers.SelectedIndex == 1 && _comparison.CurrentCell == clickedCell &&
            _tested == -1 && _summary.Text.Contains("2 из 3", StringComparison.Ordinal);
        _providers.SelectedIndex = 0;
        var restored = _comparison.Enabled && _providers.Enabled && !_apply.Enabled &&
            _comparison.CurrentRow?.Index == 0 && _tested == 0 && _results.Rows.Count == 3;
        _run = null;
        Busy(false);
        _providers.SelectedIndex = 1;
        var noUnsafeApply = !_apply.Enabled;
        var system = Array.FindIndex(DnsEndpointDiagnostics.SelectableProviders, entry => entry.Url == "system");
        var fallback = DescribePolicy("dns: {enable: true, nameserver: [1.1.1.1], nameserver-policy: {'+.example.test': [system]}}");
        profileShown &= fallback.PreferredIndex == system && fallback.Domains == "DNS Windows" && fallback.PrimaryIndices.Length == 0;
        ShowProfileDns(fallback);
        _providers.SelectedIndex = system;
        var canReturn = _apply.Enabled && _apply.Text == UseWindowsText && _help.GetToolTip(_apply) == WindowsHint;
        _history[system] = [new() { Name = "Gemini", Status = "WARN" }];
        ShowSelected();
        canReturn &= _apply.Enabled && _tested == -1 && _comparison.CurrentRow?.Index == system;
        _history[system] = new[] { "Gemini", "YouTube", "Discord" }.Select(service => new DiagnosticResult
            { Name = service, Status = "INFO", DnsLabel = "Через TUN", Details = "Виртуальный адрес" }).ToList();
        _views.SelectTab(DetailsTab);
        canReturn &= _apply.Enabled && _tested == -1 && _status.Text.Contains("роутер") &&
            Equals(_results.Rows[0].Cells[1].Value, "Через TUN") && ProbeOutcome(_history[system]) == "Через TUN";
        _views.SelectTab(ComparisonTab);
        _providers.SelectedIndex = 0;
        canReturn &= _apply.Enabled && _apply.Text == ApplyDomainsText && _help.GetToolTip(_apply) == ApplyHint;
        _testedRoutes[0] = (stamp, ObservedRoute with { Node = "test-different-route" + ObservedRoute.Node });
        ExpireResults();
        if (_apply.Enabled || !_history.ContainsKey(0) || _tested != -1 ||
            !_summary.Text.Contains("повторная проверка")) return false;
        _history.Clear(); _providers.Items[0] = DnsEndpointDiagnostics.SelectableProviders[0].Name; ShowSelected();
        return tipsPresent && profileShown && good && blocked && restored && noUnsafeApply && canReturn && !_apply.Enabled && _tested == -1 &&
            DnsCellText(new DiagnosticResult { Status = "OK", ElapsedMilliseconds = 123 }) == "123 мс" &&
            DnsCellText(new DiagnosticResult { Status = "WARN", DnsLabel = "TLS" }) == "TLS" &&
            DnsCellText(new DiagnosticResult { Status = "WARN" }) == "Нет ответа";
    }
    private async Task CheckServicesAsync()
    {
        if (_busy) return;
        Busy(true);
        _summary.Text = "Проверяю DNS и HTTPS через Mihomo…";
        _httpsRoute.Text = "Маршрут HTTPS · проверяю…";
        var ct = _cancel.Token;
        try
        {
            var started = DateTime.UtcNow;
            var dns = DnsEndpointDiagnostics.CheckActiveDnsAsync(_engine.Api, ct);
            var localProbePorts = new ConcurrentDictionary<int, byte>();
            var https = CheckServiceHttpsAsync(localProbePorts, ct);
            var routes = ReadServiceRoutesAsync(started, localProbePorts, https, ct);
            await Task.WhenAll(dns, https, routes);
            if (IsDisposed) return;
            _serviceDns = await dns;
            _serviceHttps = await https;
            (_serviceRoutes, _reportedRoutes) = await routes;
            var observed = _serviceRoutes.Where((_, i) => _reportedRoutes[i] is "напрямую" or "через прокси")
                .Distinct(StringComparer.Ordinal).ToArray();
            _httpsRoute.Text = "Маршрут HTTPS · " + (observed.Length switch
            {
                0 => "цепочка в Mihomo не наблюдалась",
                1 => observed[0],
                _ => $"{observed.Length} цепочки · см. «Доступ к сервисам»"
            });
            for (var i = 0; i < _services.Rows.Count; i++)
            {
                var row = _services.Rows[i];
                row.Cells[1].Value = _serviceRoutes[i];
                SetResult(row.Cells[2], _serviceDns[i], DnsCellText(_serviceDns[i]));
                var details = _serviceHttps[i].Details;
                var status = details.StartsWith("HTTP ", StringComparison.Ordinal) ? details.Split(' ').Take(2) : [];
                SetResult(row.Cells[3], _serviceHttps[i], status.Any() ? string.Join(" ", status)
                    : _serviceHttps[i].Status == "SKIP" ? "Пропуск" : "Ошибка HTTPS");
            }
            _servicesChecked = DateTime.Now;
            _summary.Text = $"Последняя проверка в {_servicesChecked:HH:mm:ss}";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _log.Warn("SERVICE-DIAG", ex.Message);
            if (!IsDisposed)
            {
                _summary.Text = "Проверка недоступна. Проверьте соединение Watchdog с Mihomo.";
                _httpsRoute.Text = "Маршрут HTTPS · проверка не завершилась";
            }
        }
        finally { if (!IsDisposed) Busy(false); }
    }

    private async Task ShowGeminiDetailsAsync()
    {
        if (_busy) return;
        Busy(true);
        _summary.Text = "Проверяю правила и маршрут Gemini…";
        try
        {
            var rows = await GeminiRuntimeProbe.RunAsync(_engine.Api, _cancel.Token);
            if (!IsDisposed)
                WatchdogDialog.Show(this, string.Join("\r\n\r\n", rows.Select(row => row.Name + "\r\n" + row.Details)),
                    "Подробности Gemini", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (OperationCanceledException) when (_cancel.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _log.Warn("GEMINI-DIAG", ex.Message);
            if (!IsDisposed) WatchdogDialog.Show(this, "Не удалось прочитать данные Mihomo.", "Подробности Gemini");
        }
        finally
        {
            if (!IsDisposed)
            {
                Busy(false);
                _summary.Text = _servicesChecked == default ? "Проверка действующего соединения" : $"Последняя проверка в {_servicesChecked:HH:mm:ss}";
            }
        }
    }

    private async Task<DiagnosticResult[]> CheckServiceHttpsAsync(ConcurrentDictionary<int, byte> localProbePorts, CancellationToken ct)
    {
        try
        {
            using var client = await DnsEndpointDiagnostics.OpenProbeClientAsync(_engine.Api, ct, localProbePorts);
            return await DnsEndpointDiagnostics.CheckRouteAsync(client, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            return DnsEndpointDiagnostics.Services.Select(service => new DiagnosticResult
            {
                Name = service.Name, Status = "SKIP", Details = "HTTP-прокси Mihomo недоступен для проверки."
            }).ToArray();
        }
    }

    private static void SetResult(DataGridViewCell cell, DiagnosticResult result, string label)
    {
        cell.Value = label;
        cell.ToolTipText = result.Details;
        cell.Style.ForeColor = cell.Style.SelectionForeColor = result.Status switch
        {
            "OK" => Color.FromArgb(110, 222, 169),
            "INFO" => DarkUiPalette.ServiceText,
            "SKIP" => DarkUiPalette.Muted,
            _ => Color.FromArgb(248, 192, 123)
        };
    }

    private async Task<(string[] Display, string[] Report)> ReadServiceRoutesAsync(
        DateTime started, ConcurrentDictionary<int, byte> localProbePorts, Task https, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(9));
        var destinations = DnsEndpointDiagnostics.Services.Select(s => new Uri(s.Url).Host + ":443")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var connections = new Dictionary<(string Destination, string Chain), ConnectionInfo>();
        string? gemini = null;
        try
        {
            do
            {
                var snapshot = await _engine.Api.GetConnectionsAsync(timeout.Token);
                foreach (var connection in snapshot.Connections)
                    if (localProbePorts.ContainsKey(connection.LocalSourcePort) &&
                        connection.ChainNodes.Count > 0 && connection.Start.ToUniversalTime() >= started &&
                        destinations.Contains(connection.Destination))
                        connections.TryAdd((connection.Destination.ToLowerInvariant(), connection.Chain), connection);
                if (https.IsCompleted) break;
                await Task.WhenAny(https, Task.Delay(150, timeout.Token));
            }
            while (!timeout.IsCancellationRequested);
        }
        catch (Exception) when (!ct.IsCancellationRequested) { }
        try { gemini = (await _engine.Api.GetProxyAsync("Gemini", timeout.Token)).Now; }
        catch (Exception) when (!ct.IsCancellationRequested) { }
        var display = new List<string>();
        var report = new List<string>();
        foreach (var service in DnsEndpointDiagnostics.Services)
        {
            var destination = new Uri(service.Url).Host + ":443";
            var matches = connections.Values.Where(c => c.Destination.Equals(destination, StringComparison.OrdinalIgnoreCase))
                .Take(2).ToArray();
            if (matches.Length == 1)
            {
                var match = matches[0];
                display.Add(match.Chain);
                report.Add(match.ChainNodes.Contains("DIRECT", StringComparer.OrdinalIgnoreCase) ? "напрямую" : "через прокси");
            }
            else if (matches.Length > 1)
            {
                display.Add("Несколько цепочек одновременно");
                report.Add("маршрут замера не определён");
            }
            else if (service.Name == "Gemini" && !string.IsNullOrEmpty(gemini))
            {
                display.Add("Выбор группы Gemini · " + gemini);
                report.Add(gemini == "🔓 Без VPN" ? "группа выбрана напрямую" : gemini == "Relay-сервера" ? "группа выбрана через Relay" : "выбран маршрут в группе Gemini");
            }
            else
            {
                display.Add("Нет активного соединения");
                report.Add("маршрут не наблюдался");
            }
        }
        return (display.ToArray(), report.ToArray());
    }

    private void ShareServices()
    {
        var lines = new List<string>
        {
            $"Clash Smart Watchdog {BuildInfo.Version}",
            "Mihomo: " + (_engine.Snapshot.ApiOnline ? "API отвечает" : "API недоступен"),
            _servicesChecked == default ? "Сервисы ещё не проверялись." : $"Проверка сервисов · {_servicesChecked:yyyy-MM-dd HH:mm:ss}"
        };
        for (var i = 0; i < _serviceDns.Length; i++)
        {
            var https = _serviceHttps[i];
            var httpStatus = https.Details.StartsWith("HTTP ", StringComparison.Ordinal)
                ? https.Details.Split(' ')[1] : https.Status == "SKIP" ? "пропуск" : "ошибка";
            lines.Add($"{_serviceDns[i].Name} · {_reportedRoutes[i]} · DNS {DnsCellText(_serviceDns[i])} · HTTPS {httpStatus}");
        }
        DiagnosticReport.ShowPreview(this, lines);
    }

    private async Task<HttpClient?> TryOpenProbeClientAsync(bool all, CancellationToken token)
    {
        // The Windows resolver does not need Mihomo's HTTP proxy. Never
        // fall back to a direct HTTP client for the encrypted providers.
        if (!all && UseWindows) return null;
        try { return await DnsEndpointDiagnostics.OpenProbeClientAsync(_engine.Api, token); }
        catch (Exception ex) when (all && !token.IsCancellationRequested)
        {
            _log.Warn("DNS-DIAG", "Локальный прокси недоступен. " + ex.GetType().Name);
            return null;
        }
    }

    private async Task<string?> CaptureDnsContextAsync(CancellationToken ct)
    {
        try
        {
            var service = Service();
            return await service.DnsContextAsync(await service.LoadAsync(ct), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            // Diagnostics must remain usable without a loadable Verge profile.
            _log.Warn("DNS-DIAG", "Контекст маршрута не подтверждён · " + ex.GetType().Name);
            return null;
        }
    }

    private async Task CheckAsync(bool all)
    {
        if (_busy || _providers.SelectedIndex < 0) return;
        _selectedByUser = true;
        using var run = CancellationTokenSource.CreateLinkedTokenSource(_cancel.Token);
        _run = run;
        _views.SelectTab(all ? ComparisonTab : DetailsTab);
        Busy(true);
        _all.Text = "Остановить";
        UiHelp.Set(_help, _all, "Останавливает оставшиеся проверки. Готовые результаты останутся в таблице.");
        var selected = _providers.SelectedIndex;
        int[] indices = all ? Enumerable.Range(0, _providers.Items.Count)
            .OrderBy(i => i == selected ? 0 : DnsEndpointDiagnostics.SelectableProviders[i].Url == "system" ? 1 : 2)
            .ToArray() : [selected];
        var pending = indices.ToHashSet();
        _progress.Text = $"Проверено 0 из {indices.Length}";
        foreach (var index in indices)
        {
            _history.Remove(index);
            _testedRoutes.Remove(index);
            _checkedAt.Remove(index);
            var outcome = _comparison.Rows[index].Cells[4];
            outcome.Style.ForeColor = outcome.Style.SelectionForeColor = DarkUiPalette.Muted;
            outcome.ToolTipText = "";
            outcome.Value = "В очереди";
            for (int col = 1; col <= 3; col++)
            {
                var cell = _comparison.Rows[index].Cells[col];
                cell.Value = "—"; cell.ToolTipText = ""; cell.Style.ForeColor = cell.Style.SelectionForeColor = Color.Empty;
            }
        }
        ShowSelected();
        var done = 0;
        try
        {
            var initialRoute = ObservedRoute;
            using var client = await TryOpenProbeClientAsync(all, run.Token);
            var context = client != null ? await CaptureDnsContextAsync(run.Token) : null;
            // Each provider sends three independent questions. Bound the total to 12 requests.
            using var slots = new SemaphoreSlim(4);
            async Task Probe(int index)
            {
                await slots.WaitAsync(run.Token);
                try
                {
                    if (IsDisposed || run.IsCancellationRequested) return;
                    _comparison.Rows[index].Cells[4].Value = "Проверяю…";
                    if (_providers.SelectedIndex == index) ShowSelected();
                    var results = await DnsEndpointDiagnostics.CheckSelectedAsync(client, index, run.Token);
                    if (IsDisposed || run.IsCancellationRequested) return;
                    _history[index] = results;
                    _checkedAt[index] = DateTime.Now;
                    var providerUrl = DnsEndpointDiagnostics.SelectableProviders[index].Url;
                    // A standalone Windows test doesn't need a proxy. Its local
                    // stamp can never authorize a change to an encrypted DNS.
                    if (context != null || providerUrl == "system")
                        _testedRoutes[index] = (new DnsTestStamp(providerUrl, context ?? "windows", DateTime.UtcNow), initialRoute);
                    var cells = _comparison.Rows[index].Cells;
                    for (int i = 0; i < results.Count; i++)
                        SetResult(cells[i + 1], results[i], DnsCellText(results[i]));
                    var outcome = cells[4];
                    var unbound = context == null && providerUrl != "system" && results.Any(r => r.Name == "Gemini" && r.Status == "OK");
                    outcome.Value = unbound
                        ? "Без привязки" : ProbeOutcome(results);
                    var routeLabel = providerUrl == "system" ? "Системный DNS Windows. При TUN возможен перехват." :
                        context == null ? "Маршрут не подтверждён." :
                        string.Join(" · ", new[] { initialRoute.Mode, initialRoute.Group, initialRoute.Node }.Where(s => s.Length > 0));
                    outcome.ToolTipText = $"Проверено {_checkedAt[index]:dd.MM.yyyy HH:mm:ss} · {routeLabel}";
                    outcome.Style.ForeColor = outcome.Style.SelectionForeColor =
                        !unbound && results.All(r => r.Status == "OK") ? Color.LightGreen :
                        results.All(r => r.Status is "INFO" or "SKIP") ? DarkUiPalette.ServiceText : Color.SandyBrown;
                    pending.Remove(index);
                    if (_providers.SelectedIndex == index) ShowSelected();
                    _progress.Text = $"Проверено {++done} из {indices.Length}";
                }
                finally { slots.Release(); }
            }
            await Task.WhenAll(indices.Select(Probe));
            if (context != null && context != await CaptureDnsContextAsync(run.Token) && !IsDisposed)
                ExpireResults(all: true);
            if (!IsDisposed) _progress.Text = $"Готово   ·   {done} из {indices.Length}";
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested)
        { if (!IsDisposed) _progress.Text = $"Стоп   ·   {done} из {indices.Length}"; }
        catch (Exception ex)
        {
            _log.Warn("DNS-DIAG", ex.GetType().Name);
            if (!IsDisposed) _progress.Text = "Проверка прервана";
        }
        finally
        {
            _run = null;
            if (!IsDisposed)
            {
                foreach (var index in pending)
                    _comparison.Rows[index].Cells[4].Value = run.IsCancellationRequested ? "Остановлено" : "Прервано";
                if (pending.Contains(_providers.SelectedIndex))
                {
                    ShowSelected();
                    if (!run.IsCancellationRequested)
                        _status.Text = "Не удалось завершить запрос. Проверьте подключение к Mihomo и повторите проверку выбранного DNS.";
                }
                _all.Text = "Проверить все";
                UiHelp.Set(_help, _all, CheckAllHelp);
                ExpireResults();
                Busy(false);
            }
            else _service?.Dispose();
        }
    }
    private RulesService Service()
    {
        if (_service != null && !_service.Matches(_engine.Config))
        {
            _service.Dispose();
            _service = null;
        }
        return _service ??= new RulesService(_engine, _engine.Config, dnsMode: true);
    }

    private async Task RefreshAfterChangeAsync()
    {
        if (IsDisposed) return;
        ExpireResults(all: true);
        _servicesChecked = default;
        _progress.Text = "";
        _serviceDns = _serviceHttps = [];
        _serviceRoutes = _reportedRoutes = [];
        _httpsRoute.Text = "Маршрут HTTPS · запустите проверку доступа";
        foreach (DataGridViewRow row in _services.Rows)
            for (int col = 1; col < row.Cells.Count; col++)
            {
                var cell = row.Cells[col];
                cell.Value = "—";
                cell.ToolTipText = "";
                cell.Style.ForeColor = cell.Style.SelectionForeColor = Color.Empty;
            }
        _dnsFileStamp = null;
        await ReadCurrentAsync();
    }

    private async Task ApplyAsync()
    {
        ExpireResults();
        if (!CanApply) return;
        var index = _providers.SelectedIndex;
        var selected = DnsEndpointDiagnostics.SelectableProviders[index];
        // Returning to Windows remains an explicit, confirmed fallback even if
        // a public answer could not be collected because of TUN.
        var tested = UseWindows ? null : FreshStamp(index);
        if (!UseWindows && tested == null) { ShowSelected(); return; }
        var unverifiedWindows = UseWindows && (_tested < 0 || FreshStamp(index) == null);
        bool appliedSuccessfully = false;
        Busy(true); _status.Text = "Проверяю, какие доменные правила изменятся…";
        try
        {
            var service = Service(); if (service.HasPending) throw new InvalidOperationException("Сначала выберите «Восстановить DNS».");
            var profile = await service.LoadAsync(_cancel.Token);
            var template = Path.Combine(Paths.Root, "Clash_Profile", "DNS_Options", "10_DNS_AI_TESTED.yaml");
            var plan = await Task.Run(() => RulesService.PlanDns(profile, selected.Url, template), _cancel.Token);
            if (IsDisposed) return;
            if (plan.DnsChanges is not { Length: > 0 } changes)
            {
                _status.Text = plan.CreatesDnsPolicies
                    ? "Отдельных DNS-правил нет: используется действующий основной DNS Mihomo. Настройки не изменились."
                    : "Этот DNS уже назначен всем подходящим доменам. Настройки не изменились.";
                await ReadCurrentAsync();
                return;
            }
            if (tested != null && !tested.IsCurrent(selected.Url, await service.DnsContextAsync(profile, _cancel.Token), DateTime.UtcNow))
            {
                ExpireResults(all: true);
                return;
            }
            if (IsDisposed || _cancel.IsCancellationRequested) return;
            var affected = DnsEndpointDiagnostics.AffectedServices(changes);
            var comparisonHint = affected.Length == 0 ? "" :
                $"Проверим DNS и HTTPS до и после изменения через Mihomo — {string.Join(", ", affected.Select(s => s.Name))}.\r\n";
            var source = plan.UsesProfileMerge ? "Изменится Merge активного профиля." :
                "Изменится общее переопределение DNS в Clash Verge. Оно может использоваться и другими профилями.";
            var warning = unverifiedWindows ? (_history.TryGetValue(_providers.SelectedIndex, out var previous) && previous.Any(r => r.DnsLabel == "Через TUN")
                ? TunHint : "Публичный IPv4 от Windows не подтверждён. При включённом TUN запросы могут перехватываться.") + "\r\n\r\n" : "";
            var creation = plan.CreatesDnsPolicies ? "Отдельные правила отсутствуют. Будут созданы только перечисленные ниже узкие правила Gemini; обычный поиск Google не включён.\r\n\r\n" : "";
            var message = $"Использовать «{selected.Name}» для указанных ниже доменов?\r\n\r\n" +
                warning + creation + source + " Основной DNS, остальные правила, настройки Windows и роутера сохранятся.\r\n" +
                comparisonHint + "Перед применением Watchdog создаст резервную копию. Связь может ненадолго прерваться.\r\n\r\n" +
                $"Доменные правила ({changes.Length})\r\n" + string.Join("\r\n", changes);
            if (WatchdogDialog.Show(this, message, "Смена DNS для доменов", MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                _status.Text = "Настройки DNS остались прежними.";
                return;
            }
            // The extra network observations never extend the critical section
            // that protects profile replacement, selection restoration and undo.
            if (tested != null && FreshStamp(index) != tested) { ExpireResults(); return; }
            _status.Text = "Проверяю доступ до смены DNS…";
            var before = await DnsEndpointDiagnostics.CheckAffectedAsync(_engine.Api, affected, _cancel.Token);
            if (IsDisposed || _cancel.IsCancellationRequested) return;
            _status.Text = "Проверяю конфигурацию и создаю резервную копию…";
            var applied = await service.ApplyAsync(plan, _cancel.Token, tested);
            appliedSuccessfully = true;
            await RefreshAfterChangeAsync();
            if (IsDisposed || _cancel.IsCancellationRequested) return;
            _status.Text = "DNS изменён. Проверяю доступ после смены DNS…";
            var after = await DnsEndpointDiagnostics.CheckAffectedAsync(_engine.Api, affected, _cancel.Token);
            if (IsDisposed || _cancel.IsCancellationRequested) return;
            var result = DnsEndpointDiagnostics.CompareAccess(before, after);
            var messageAfter = $"DNS изменён на «{selected.Name}». Изменено правил — {changes.Length}. {applied.DnsVerification}";
            _status.Text = messageAfter + "\r\n" + result.Text;
            if (result.Worsened && ContainsFocus)
                WatchdogDialog.Show(this, _status.Text, "Проверка после смены DNS", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (OperationCanceledException) when (_cancel.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _log.Warn("DNS-APPLY", ex.Message);
            if (!IsDisposed)
            {
                ExpireResults(all: true);
                _status.Text = appliedSuccessfully
                    ? "DNS изменён. Проверка доступа не завершена. Повторите её на вкладке «Доступ к сервисам»."
                    : "Не удалось применить. " + ex.Message + " Повторите проверку DNS.";
            }
        }
        finally { if (!IsDisposed) Busy(false); else _service?.Dispose(); }
    }
    private async Task RecoverAsync()
    {
        if (_busy) return;
        var pending = RulesService.HasPendingDns;
        if (!pending && WatchdogDialog.Show(this, "Отменить последнее применение DNS? Если профиль или другие настройки менялись извне, операция будет остановлена. Связь может кратковременно прерваться.",
            "Отмена DNS", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        Busy(true);
        try
        {
            if (pending) await Service().RestorePendingAsync(_cancel.Token);
            else await Service().RestoreLastDnsAsync(_cancel.Token);
            await RefreshAfterChangeAsync();
            if (!IsDisposed) _status.Text = pending ? "Настройки DNS восстановлены после прерванного изменения." : "Последнее применение DNS отменено.";
        }
        catch (OperationCanceledException) when (_cancel.IsCancellationRequested) { }
        catch (Exception ex) { if (!IsDisposed) _status.Text = "Восстановление: " + ex.Message; }
        finally { if (!IsDisposed) Busy(false); else _service?.Dispose(); }
    }
}
