namespace ClashSmartWatchdog;

internal sealed partial class MainForm
{
    private readonly DataGridView _rulesGrid = new SmoothDataGridView();
    private readonly InsetSearchTextBox _rulesSearch = new();
    private readonly System.Windows.Forms.Timer _rulesSearchTimer = new() { Interval = 180 };
    private readonly InsetSearchTextBox _ruleProbe = new();
    private readonly DarkOptionComboBox _rulesSection = new();
    private readonly Label _rulesCount = new();
    private readonly Label _rulesStatus = new();
    private readonly Label _rulePreview = new();
    private readonly SemaphoreSlim _previewSerial = new(1, 1);
    private CancellationTokenSource? _previewRequest;
    private List<string>? _previewOrder;
    private readonly RulesDistributionPanel _rulesDistribution = new();
    private readonly CancellationTokenSource _rulesLifetime = new();
    private RulesService? _rulesService;
    private VergeRulesProfile? _rulesProfile;
    private RulesDocument? _rulesDraft;
    private bool _rulesBusy, _rulesBinding, _rulesDirty;
    private readonly List<Button> _rulesActions = [];

    private void BuildRules()
    {
        var page = Page("rules");
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6,
            Margin = Padding.Empty, BackColor = Bg
        };
        foreach (var height in new[] { 76, 50, 44, 60 }) root.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 82));
        page.Controls.Add(root);
        root.Controls.Add(PageIntro("Правила активной подписки", "Добавьте приложение или домен, выберите маршрут и нажмите «Применить». Секция prepend проверяется до правил подписки, append — после."), 0, 0);
        _rulesDistribution.Dock = DockStyle.Fill;
        _rulesDistribution.Margin = new Padding(0, 4, 0, 6);
        root.Controls.Add(_rulesDistribution, 0, 1);

        var filters = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Padding = new Padding(8, 6, 8, 6), Margin = Padding.Empty, BackColor = Surface, Name = "rules-toolbar" };
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 200));
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LogicalToDeviceUnits(76)));
        _rulesSearch.Dock = DockStyle.Fill;
        _rulesSearch.Margin = new Padding(0, 0, 8, 0);
        _rulesSearch.PlaceholderText = "Поиск процесса, домена или маршрута…";
        _rulesSearch.AccessibleName = "Поиск пользовательских правил";
        _rulesSearch.BackColor = Surface2; _rulesSearch.ForeColor = TextColor;
        _rulesSearchTimer.Tick += (_, _) => { _rulesSearchTimer.Stop(); RefreshRulesGrid(); };
        _rulesSearch.TextChanged += (_, _) => { _rulesSearchTimer.Stop(); _rulesSearchTimer.Start(); };
        filters.Controls.Add(_rulesSearch, 0, 0);
        ConfigureOptionCombo(_rulesSection, 190);
        _rulesSection.Items.AddRange(new object[] { "Все секции", "До подписки · prepend", "После подписки · append", "Исключить · delete" });
        _rulesSection.SelectedIndex = 0;
        _rulesSection.Dock = DockStyle.Fill; _rulesSection.Margin = new Padding(0, 0, 8, 0);
        _rulesSection.SelectedIndexChanged += (_, _) => RefreshRulesGrid();
        filters.Controls.Add(_rulesSection, 1, 0);
        _rulesCount.Dock = DockStyle.Fill; _rulesCount.TextAlign = ContentAlignment.MiddleRight; _rulesCount.ForeColor = Muted;
        filters.Controls.Add(_rulesCount, 2, 0);
        root.Controls.Add(filters, 0, 2);

        var preview = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(8, 4, 8, 4), Margin = Padding.Empty, BackColor = Surface };
        preview.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        preview.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _ruleProbe.Dock = DockStyle.Fill; _ruleProbe.Margin = Padding.Empty;
        _ruleProbe.BackColor = Surface2; _ruleProbe.ForeColor = TextColor;
        _ruleProbe.PlaceholderText = "Проверить явное правило: домен или имя процесса.exe";
        _ruleProbe.AccessibleName = "Предпросмотр прямого совпадения правила";
        _ruleProbe.TextChanged += (_, _) => RefreshRulePreview();
        preview.Controls.Add(_ruleProbe, 0, 0);
        _rulePreview.Dock = DockStyle.Fill; _rulePreview.TextAlign = ContentAlignment.MiddleLeft; _rulePreview.ForeColor = Muted; _rulePreview.AutoEllipsis = true;
        _rulePreview.UseMnemonic = false;
        _rulePreview.Cursor = Cursors.Hand;
        _rulePreview.Click += (_, _) => WatchdogDialog.Show(this, _rulePreview.Text, "Порядок правил");
        preview.Controls.Add(_rulePreview, 0, 1);
        root.Controls.Add(preview, 0, 3);

        SetupGrid(_rulesGrid);
        _rulesGrid.Name = "rules-grid";
        _rulesGrid.Dock = DockStyle.Fill; _rulesGrid.ReadOnly = false; _rulesGrid.MultiSelect = false;
        _rulesGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _rulesGrid.EditMode = DataGridViewEditMode.EditOnEnter;
        _rulesGrid.AllowUserToAddRows = false; _rulesGrid.AllowUserToDeleteRows = false;
        _rulesGrid.Columns.Add(new DataGridViewTextBoxColumn { Name = "order", HeaderText = "№", Width = 44, ReadOnly = true, AutoSizeMode = DataGridViewAutoSizeColumnMode.None });
        var section = new DataGridViewComboBoxColumn { Name = "section", HeaderText = "Секция", Width = 100, FlatStyle = FlatStyle.Flat, AutoSizeMode = DataGridViewAutoSizeColumnMode.None };
        section.Items.AddRange(RulesDocument.Sections.Cast<object>().ToArray()); _rulesGrid.Columns.Add(section);
        _rulesGrid.Columns.Add(new DataGridViewComboBoxColumn { Name = "kind", HeaderText = "Тип", Width = 150, FlatStyle = FlatStyle.Flat, AutoSizeMode = DataGridViewAutoSizeColumnMode.None });
        _rulesGrid.Columns.Add(new DataGridViewTextBoxColumn { Name = "match", HeaderText = "Процесс / домен / условие", MinimumWidth = 170, FillWeight = 100 });
        _rulesGrid.Columns.Add(new DataGridViewTextBoxColumn { Name = "pick", HeaderText = "", Width = 82, ReadOnly = true, AutoSizeMode = DataGridViewAutoSizeColumnMode.None });
        _rulesGrid.Columns.Add(new DataGridViewComboBoxColumn { Name = "target", HeaderText = "Маршрут", Width = 165, FlatStyle = FlatStyle.Flat, AutoSizeMode = DataGridViewAutoSizeColumnMode.None });
        _rulesGrid.Columns.Add(new DataGridViewTextBoxColumn { Name = "options", HeaderText = "Параметры", Width = 95, AutoSizeMode = DataGridViewAutoSizeColumnMode.None });
        StyleGridEditors(_rulesGrid);
        _rulesGrid.CurrentCellDirtyStateChanged += (_, _) => { if (_rulesGrid.IsCurrentCellDirty) _rulesGrid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        _rulesGrid.CellValueChanged += (_, e) => { if (e.ColumnIndex >= 0 && _rulesGrid.Columns[e.ColumnIndex].Name != "pick") CommitRuleCell(e.RowIndex); };
        _rulesGrid.CellContentClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex >= 0 && _rulesGrid.Columns[e.ColumnIndex].Name == "pick" &&
                _rulesGrid.Rows[e.RowIndex].Cells[e.ColumnIndex] is DataGridViewButtonCell && _rulesGrid.Rows[e.RowIndex].Tag is int index)
                PickProcessRule(index);
        };
        _rulesGrid.DataError += (_, e) => { e.ThrowException = false; if (e.RowIndex >= 0) _rulesGrid.Rows[e.RowIndex].ErrorText = "Выбери допустимое значение."; };
        _rulesGrid.CellClick += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || _rulesGrid.Columns[e.ColumnIndex] is not DataGridViewComboBoxColumn) return;
            _rulesGrid.BeginEdit(true);
            if (_rulesGrid.EditingControl is ComboBox combo) combo.DroppedDown = true;
        };
        root.Controls.Add(WrapGrid(_rulesGrid), 0, 4);

        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty, BackColor = Surface };
        footer.RowStyles.Add(new RowStyle(SizeType.Absolute, 46)); footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var actions = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 9, RowCount = 1, Padding = new Padding(8), Margin = Padding.Empty, Name = "rules-actions" };
        footer.Controls.Add(actions, 0, 0);
        Button Action(string label, int width, Action click)
        {
            var button = Btn(label); ConfigureToolbarButton(button); button.Width = width;
            button.Click += (_, _) => click();
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width + 8));
            button.Dock = DockStyle.Fill;
            actions.Controls.Add(button, _rulesActions.Count, 0); _rulesActions.Add(button); return button;
        }
        Tip(Action("Приложение…", 126, () => PickProcessRule(null)), "Добавить правило PROCESS-NAME. Выберите запущенный процесс, найдите файл .exe или введите имя и укажите маршрут.");
        Tip(Action("Строка +", 88, AddRule), "Добавить строку в выбранную секцию для ручного ввода домена, подсети или другого условия.");
        Tip(Action("Удалить", 80, DeleteRule), "Убрать выбранное правило из черновика. Для сохранения нажмите «Применить».");
        Tip(Action("↑", 44, () => MoveRule(-1)), "Поднять правило в своей секции. Первое совпадение определяет маршрут.");
        Tip(Action("↓", 44, () => MoveRule(1)), "Опустить правило ниже в своей секции.");
        var file = Action("Файл ▾", 72, () => { });
        Tip(file, "Открывает команды перечитывания, импорта и экспорта правил.");
        var menu = new ContextMenuStrip(); DarkMenu.Apply(menu);
        var reread = new ToolStripMenuItem("Перечитать активный профиль", null, async (_, _) => await LoadRulesAsync(true))
            { ToolTipText = "Загружает правила профиля, выбранного в Clash Verge." };
        var import = new ToolStripMenuItem("Импорт YAML…", null, async (_, _) => await ImportRulesAsync())
            { ToolTipText = "Загружает правила из файла в черновик. Для записи в профиль нажмите «Применить»." };
        var export = new ToolStripMenuItem("Экспорт YAML…", null, (_, _) => ExportRules())
            { ToolTipText = "Сохраняет текущий черновик в отдельный YAML-файл." };
        menu.Items.AddRange([reread, import, export]);
        file.Click += (_, _) => menu.Show(file, new Point(0, file.Height));
        var rollback = Action("Откат", 78, async () => await RollbackRulesAsync());
        Tip(rollback, "Возвращает предыдущие правила из резервной копии.");
        var apply = Action("Применить", 118, async () => await ApplyRulesAsync()); apply.BackColor = Accent;
        Tip(apply, "Проверяет изменения и сохраняет правила в активном профиле Clash Verge.");
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _rulesStatus.Dock = DockStyle.Fill; _rulesStatus.Padding = new Padding(8, 0, 8, 4); _rulesStatus.ForeColor = Muted;
        _rulesStatus.AutoEllipsis = true; _rulesStatus.Text = "Открой «Файл → Перечитать активный профиль». Ничего не применяется автоматически.";
        footer.Controls.Add(_rulesStatus, 0, 1); root.Controls.Add(footer, 0, 5);
        page.VisibleChanged += async (_, _) => { if (page.Visible && Paths.IsDefaultRoot && _rulesProfile is null && !_rulesBusy) await LoadRulesAsync(false); };
        FormClosed += (_, _) => { _rulesSearchTimer.Dispose(); _rulesLifetime.Cancel(); if (!_rulesBusy) { _rulesService?.Dispose(); _rulesLifetime.Dispose(); } menu.Dispose(); };
    }

    private void EnsureRulesService()
    {
        if (_rulesService is not null && !_rulesService.Matches(_engine.Config)) { _rulesService.Dispose(); _rulesService = null; }
        _rulesService ??= new RulesService(_engine, _engine.Config);
    }
    private bool ConfirmRules(string message, string title) =>
        WatchdogDialog.Show(this, message, title, MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    private async Task RollbackRulesAsync()
    {
        if (_rulesBusy || !_rulesGrid.EndEdit()) return;
        await RunRulesActionAsync(async () =>
        {
            EnsureRulesService();
            var interrupted = _rulesService!.HasPending;
            var question = interrupted ? "Восстановить файлы после прерванного применения правил?" :
                "Вернуть правила, которые действовали до последнего применения?";
            if (_rulesDirty) question += "\r\n\r\nПосле восстановления несохранённый черновик будет заменён. Можно отменить действие и сохранить его через «Файл → Экспорт YAML».";
            if (!ConfirmRules(question, interrupted ? "Восстановление правил" : "Откат правил"))
            {
                _rulesStatus.Text = "Откат отменён. Правила и черновик остались без изменений.";
                return;
            }
            try
            {
                if (interrupted) await _rulesService.RestorePendingAsync(_rulesLifetime.Token);
                else await _rulesService.RestoreLastAsync(_rulesLifetime.Token);
            }
            catch (RulesRestoreConflictException ex)
            {
                if (IsDisposed || Disposing) return;
                _rulesStatus.Text = ex.Message + " Перечитайте профиль через меню «Файл».";
                _rulesStatus.ForeColor = Color.SandyBrown;
                if (ConfirmRules(ex.Message + "\r\n\r\n" + ex.Changes +
                    "\r\n\r\nСохранить отдельную копию текущего файла Clash Verge? Черновик останется в редакторе.",
                    "Правила изменены извне"))
                    SaveRulesCopy(ex.Current, "clash-verge-current-rules.yaml");
                return;
            }
            if (IsDisposed || Disposing) return;
            await ReadRulesDocumentAsync();
            if (!IsDisposed) _rulesStatus.Text = "Предыдущие правила восстановлены и проверены.";
        });
    }

    private async Task LoadRulesAsync(bool discardPrompt)
    {
        if (_rulesBusy) return;
        if (_rulesDirty && discardPrompt && !ConfirmRules("Отменить несохранённые изменения правил?", "Правила")) return;
        await RunRulesActionAsync(ReadRulesDocumentAsync);
    }
    private async Task ReadRulesDocumentAsync()
    {
        EnsureRulesService();
        _rulesProfile = await _rulesService!.LoadAsync(_rulesLifetime.Token);
        if (IsDisposed || Disposing) return;
        _rulesDraft = _rulesProfile.Document.Snapshot(); _rulesDirty = false;
        _previewOrder = null;
        RefreshRulesGrid();
        _rulesStatus.Text = _rulesService.HasPending ? "Есть незавершённое применение. Нажми «Откат» перед редактированием." :
            $"Профиль: {_rulesProfile.ProfileName} · порядок сохранён · {Path.GetFileName(_rulesProfile.RulesPath)}";
        Tip(_rulesStatus, _rulesStatus.Text);
    }
    private async Task RunRulesActionAsync(Func<Task> action)
    {
        if (_rulesBusy) return;
        _rulesBusy = true; foreach (var button in _rulesActions) button.Enabled = false; _rulesGrid.Enabled = false;
        _rulesStatus.Text = "Проверка профиля и правил…";
        _rulesStatus.ForeColor = Muted;
        try { await action(); }
        catch (OperationCanceledException) { if (!IsDisposed) _rulesStatus.Text = "Операция отменена; проверь состояние применения."; }
        catch (Exception ex)
        {
            _log.Warn("RULES", ex.GetType().Name + ": " + ex.Message);
            if (!IsDisposed && !Disposing) { _rulesStatus.ForeColor = Color.FromArgb(255, 180, 120); _rulesStatus.Text = ex.Message; Tip(_rulesStatus, ex.Message); }
        }
        finally
        {
            _rulesBusy = false;
            if (IsDisposed || Disposing) { _rulesService?.Dispose(); _rulesLifetime.Dispose(); }
            else { foreach (var button in _rulesActions) button.Enabled = true; _rulesGrid.Enabled = true; }
        }
    }
    private async Task ApplyRulesAsync()
    {
        if (!_rulesGrid.EndEdit()) { _rulesStatus.Text = "Заверши редактирование ячейки перед применением."; return; }
        if (_rulesProfile is null || _rulesDraft is null) { await LoadRulesAsync(false); return; }
        if (_rulesProfile.Document.Rules.Count > 0 && _rulesDraft.Rules.Count == 0 &&
            !ConfirmRules("Удалить все пользовательские правила из активного профиля? Правила подписки сохранятся.", "Очистка правил")) return;
        var profile = _rulesProfile; var draft = _rulesDraft.Snapshot();
        await RunRulesActionAsync(async () =>
        {
            EnsureRulesService();
            var plan = await Task.Run(() => RulesService.PlanForCurrentProfile(profile, draft), _rulesLifetime.Token);
            var result = await _rulesService!.ApplyAsync(plan, _rulesLifetime.Token);
            await ReadRulesDocumentAsync();
            _rulesStatus.ForeColor = Color.FromArgb(104, 209, 137);
            _rulesStatus.Text = $"Сохранено в файле правил профиля и подтверждено Mihomo: {result.EffectiveRules} правил. Закрой и заново открой редактор в Clash Verge.";
        });
    }
    private void RefreshRulesGrid()
    {
        if (_rulesBinding || _rulesDraft is null) return;
        _rulesBinding = true;
        try
        {
            using var paint = PagePaintBatch.Begin(_rulesGrid);
            if (_rulesGrid.Columns["kind"] is not DataGridViewComboBoxColumn kinds ||
                _rulesGrid.Columns["target"] is not DataGridViewComboBoxColumn targets)
                throw new InvalidOperationException("Rule editor columns are missing.");
            var selection = SelectedRuleIndex;
            var selectedColumn = _rulesGrid.CurrentCell?.ColumnIndex ?? 0;
            var first = _rulesGrid.FirstDisplayedScrollingRowIndex;
            var firstRule = first >= 0 ? _rulesGrid.Rows[first].Tag as int? : null;
            int restoreTop = -1;
            DataGridViewCell? restoreCell = null;
            _rulesGrid.Rows.Clear();
            kinds.Items.Clear(); kinds.Items.AddRange(new[] { "PROCESS-NAME", "DOMAIN", "DOMAIN-SUFFIX", "DOMAIN-KEYWORD", "RULE-SET", "IP-CIDR", "IP-CIDR6", "MATCH", "AND", "OR", "NOT" }.Concat(_rulesDraft.Rules.Select(r => r.Type)).Distinct().Order().Cast<object>().ToArray());
            targets.Items.Clear(); targets.Items.AddRange((_rulesProfile?.Targets ?? new HashSet<string> { "DIRECT", "REJECT" }).Concat(_rulesDraft.Rules.Select(r => r.Target)).Distinct().OrderBy(s => s == "DIRECT" ? 0 : s == "REJECT" ? 1 : 2).ThenBy(s => s).Cast<object>().ToArray());
            var query = _rulesSearch.Text.Trim(); var selectedSection = _rulesSection.SelectedIndex;
            var duplicates = _rulesDraft.Rules.GroupBy(r => (r.Section, r.Raw)).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
            for (var i = 0; i < _rulesDraft.Rules.Count; i++)
            {
                var rule = _rulesDraft.Rules[i];
                if (selectedSection > 0 && rule.Section != RulesDocument.Sections[selectedSection - 1]) continue;
                if (query.Length > 0 && !rule.Raw.Contains(query, StringComparison.CurrentCultureIgnoreCase)) continue;
                var row = _rulesGrid.Rows[_rulesGrid.Rows.Add(i + 1, rule.Section, rule.Type, rule.Match, "", rule.Target,
                    string.Join(',', rule.Parts.Skip(rule.Type == "MATCH" ? 2 : 3)))];
                SetProcessPickerCell(row, rule.Type);
                row.Tag = i; row.ErrorText = rule.Validate(_rulesProfile?.Targets) ?? (duplicates.Contains((rule.Section, rule.Raw)) ? "Повтор правила в этой секции" : "");
                if (i == selection && _rulesGrid.Columns[selectedColumn].Visible) restoreCell = row.Cells[selectedColumn];
                if (i == firstRule) restoreTop = row.Index;
                row.Cells["target"].Style.ForeColor = rule.Target == "DIRECT" ? Color.FromArgb(104, 209, 137) : rule.Target.StartsWith("REJECT", StringComparison.Ordinal) ? Color.FromArgb(245, 155, 105) : Color.FromArgb(126, 183, 255);
            }
            if (restoreCell != null) _rulesGrid.CurrentCell = restoreCell;
            if (restoreTop >= 0 && _rulesGrid.Visible) _rulesGrid.FirstDisplayedScrollingRowIndex = restoreTop;
            _rulesCount.Text = $"{_rulesGrid.Rows.Count}/{_rulesDraft.Rules.Count}";
            _rulesDistribution.SetRules(_rulesDraft.Rules); RefreshRulePreview();
        }
        finally { _rulesBinding = false; }
    }
    private void CommitRuleCell(int rowIndex)
    {
        if (_rulesBinding || _rulesBusy || _rulesDraft is null || rowIndex < 0 || rowIndex >= _rulesGrid.Rows.Count) return;
        var row = _rulesGrid.Rows[rowIndex]; if (row.Tag is not int index || index >= _rulesDraft.Rules.Count) return;
        string Value(string key) => Convert.ToString(row.Cells[key].Value)?.Trim() ?? "";
        var type = Value("kind"); var options = Value("options");
        var raw = type + "," + (type == "MATCH" ? "" : Value("match") + ",") + Value("target") + (options.Length > 0 ? "," + options : "");
        var edited = new EditableRule(Value("section"), raw);
        _rulesDraft.Rules[index] = edited; row.ErrorText = edited.Validate(_rulesProfile?.Targets) ?? "";
        SetProcessPickerCell(row, type);
        MarkRulesDirty();
        _rulesDistribution.SetRules(_rulesDraft.Rules);
        RefreshRulePreview();
    }
    private void MarkRulesDirty()
    {
        _rulesDirty = true;
        _previewOrder = null;
        _rulesStatus.ForeColor = Muted;
        var warnings = _rulesDraft?.Analyze(_rulesProfile?.Targets).Take(2).ToArray() ?? [];
        _rulesStatus.Text = warnings.Length > 0 ? string.Join(" · ", warnings) : "Есть изменения. «Применить» проверит YAML, профиль и ядро; старые правила сохраняются в резервной копии.";
    }
    private int SelectedRuleIndex => _rulesGrid.CurrentRow?.Tag is int index ? index : -1;
    private static void SetProcessPickerCell(DataGridViewRow row, string type)
    {
        if (type == "PROCESS-NAME" && row.Cells["pick"] is not DataGridViewButtonCell)
            row.Cells["pick"] = new DataGridViewButtonCell { Value = "Выбрать…", FlatStyle = FlatStyle.Flat,
                ToolTipText = "Выберите запущенную программу или укажите её файл .exe." };
        else if (type != "PROCESS-NAME" && row.Cells["pick"] is DataGridViewButtonCell)
            row.Cells["pick"] = new DataGridViewTextBoxCell();
    }

    private void PickProcessRule(int? index)
    {
        if (_rulesBusy || !_rulesGrid.EndEdit()) return;
        if (_rulesDraft == null) { _rulesStatus.Text = "Сначала загрузите правила через «Файл → Перечитать активный профиль»."; return; }
        var old = index.HasValue ? _rulesDraft.Rules[index.Value] : null;
        if (old != null && old.Type != "PROCESS-NAME") return;
        var routes = _rulesProfile?.Targets.AsEnumerable() ?? new[] { "DIRECT", "REJECT" };
        using var picker = new ProcessRulePicker(routes, old?.Match ?? "", old?.Target ?? "DIRECT", old != null);
        if (picker.ShowDialog(this) != DialogResult.OK) return;
        var parts = new[] { "PROCESS-NAME", picker.ExecutableName, picker.Route }.Concat(old?.Parts.Skip(3) ?? []);
        PutDraftRule(new EditableRule(old?.Section ?? NewRuleSection, string.Join(',', parts)), index, editMatch: false);
    }

    private string NewRuleSection => _rulesSection.SelectedIndex > 0 ? RulesDocument.Sections[_rulesSection.SelectedIndex - 1] : "prepend";

    private void AddRule()
    {
        if (!_rulesGrid.EndEdit()) return;
        PutDraftRule(new EditableRule(NewRuleSection, "DOMAIN-SUFFIX,,DIRECT"), null, editMatch: true);
    }

    private void PutDraftRule(EditableRule rule, int? index, bool editMatch)
    {
        if (_rulesDraft is null) { _rulesStatus.Text = "Сначала загрузите правила через меню «Файл»."; return; }
        var rules = _rulesDraft.Rules;
        int position;
        if (index.HasValue) { position = index.Value; rules[position] = rule; }
        else
        {
            var order = Array.IndexOf(RulesDocument.Sections, rule.Section);
            position = rules.FindIndex(r => Array.IndexOf(RulesDocument.Sections, r.Section) > order);
            if (position < 0) position = rules.Count;
            rules.Insert(position, rule);
        }
        if (!rule.Raw.Contains(_rulesSearch.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)) _rulesSearch.Text = "";
        _rulesSearchTimer.Stop();
        MarkRulesDirty(); RefreshRulesGrid();
        foreach (DataGridViewRow row in _rulesGrid.Rows)
            if (row.Tag is int i && i == position)
            {
                _rulesGrid.CurrentCell = row.Cells[editMatch ? "match" : "order"];
                if (editMatch) _rulesGrid.BeginEdit(true);
                break;
            }
    }
    private void DeleteRule()
    {
        if (!_rulesGrid.EndEdit()) return;
        var index = SelectedRuleIndex; if (_rulesDraft is null || index < 0) return;
        _rulesDraft.Rules.RemoveAt(index); MarkRulesDirty(); RefreshRulesGrid();
    }
    private void MoveRule(int direction)
    {
        if (!_rulesGrid.EndEdit()) return;
        var index = SelectedRuleIndex; if (_rulesDraft is null || index < 0) return;
        var rule = _rulesDraft.Rules[index]; var next = index + direction;
        while (next >= 0 && next < _rulesDraft.Rules.Count && _rulesDraft.Rules[next].Section != rule.Section) next += direction;
        if (next < 0 || next >= _rulesDraft.Rules.Count) return;
        (_rulesDraft.Rules[index], _rulesDraft.Rules[next]) = (_rulesDraft.Rules[next], _rulesDraft.Rules[index]);
        MarkRulesDirty(); RefreshRulesGrid();
        foreach (DataGridViewRow row in _rulesGrid.Rows) if (row.Tag is int i && i == next) { _rulesGrid.CurrentCell = row.Cells["match"]; break; }
    }
    private async Task ImportRulesAsync()
    {
        if (_rulesBusy || !_rulesGrid.EndEdit() || _rulesProfile is not { } profile || _rulesDraft is not { } draft) return;
        using var dialog = new OpenFileDialog { Filter = "YAML (*.yaml;*.yml)|*.yaml;*.yml|Все файлы|*.*", Title = "Импорт prepend / append / delete" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var path = dialog.FileName;
        await RunRulesActionAsync(async () =>
        {
            var next = await Task.Run(() =>
            {
                if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new InvalidDataException("Слишком большой YAML-файл.");
                return draft.Import(File.ReadAllText(path, new System.Text.UTF8Encoding(false, true)), profile.Targets);
            }, _rulesLifetime.Token);
            if (IsDisposed || Disposing) return;
            if (!TryReplaceRulesDraft(next, ConfirmRules)) _rulesStatus.Text = "Импорт отменён. Черновик остался без изменений.";
        });
    }

    private bool TryReplaceRulesDraft(RulesDocument next, Func<string, string, bool> confirm)
    {
        if (_rulesDraft == null) return false;
        var question = _rulesDraft.ChangesTo(next) + "\r\n\r\n" +
            (_rulesDirty ? "Есть несохранённые изменения. " : "") +
            "Заменить черновик? Файл профиля изменится только после нажатия «Применить».";
        if (!confirm(question, "Импорт правил")) return false;
        if (next.Rules.Count == 0 && !confirm("Файл содержит пустые списки. Очистить весь черновик?", "Очистка правил")) return false;
        _rulesDraft = next;
        _rulesSearch.Text = "";
        _rulesSearchTimer.Stop();
        _rulesSection.SelectedIndex = 0;
        MarkRulesDirty();
        RefreshRulesGrid();
        return true;
    }

    private void ExportRules()
    {
        if (_rulesDraft is null || !_rulesGrid.EndEdit()) return;
        try { SaveRulesCopy(System.Text.Encoding.UTF8.GetBytes(_rulesDraft.Serialize()), "watchdog-rules.yaml"); }
        catch (Exception ex) { _rulesStatus.Text = ex.Message; }
    }

    private void SaveRulesCopy(byte[] bytes, string name)
    {
        using var dialog = new SaveFileDialog { Filter = "YAML (*.yaml)|*.yaml", FileName = name, Title = "Экспорт пользовательских правил" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var path = Path.GetFullPath(dialog.FileName);
        if ((_rulesService != null && _rulesService.IsProfileFile(path)) ||
            path.StartsWith(Path.Combine(Paths.Root, "backups") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Для копии выберите папку вне файлов Clash Verge и резервных копий Watchdog.");
        RulesService.AtomicWriteBytes(path, bytes);
    }

    private void SetRulePreview(string text)
    {
        _rulePreview.Text = text;
        _rulePreview.AccessibleDescription = text;
        SetTipIfChanged(_rulePreview, text + "\r\nНажмите, чтобы открыть полный текст.");
    }

    private async void RefreshRulePreview()
    {
        _previewRequest?.Cancel();
        if (IsDisposed || Disposing || _rulesLifetime.IsCancellationRequested) return;
        var value = _ruleProbe.Text.Trim();
        if (_rulesDraft is not { } draft || value.Length == 0)
        {
            SetRulePreview("Введите домен или имя процесса.exe для проверки порядка правил.");
            return;
        }
        if (_rulesProfile is not { } profile)
        {
            SetRulePreview("Доступен только черновик. Перечитайте активный профиль для проверки порядка.");
            return;
        }
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_rulesLifetime.Token);
        _previewRequest = request;
        var token = request.Token;
        SetRulePreview("Проверяю порядок с учётом подписки и правил профиля…");
        try
        {
            await Task.Delay(300, token);
            // Bound script replay to one background task, even during rapid typing.
            await _previewSerial.WaitAsync(token);
            try
            {
                token.ThrowIfCancellationRequested();
                var snapshot = draft.Snapshot();
                var dirty = _rulesDirty;
                var cached = _previewOrder;
                var (effective, text) = await Task.Run(() =>
                {
                    // A change to the query alone must not run user scripts again.
                    // Never reuse the cache after a draft edit or a profile change.
                    profile.AssertUnchanged();
                    var order = cached ?? (dirty ? RulesService.Plan(profile, snapshot).EffectiveRules :
                        new YamlTextDocument(profile.RuntimeText).Sequence("rules"));
                    token.ThrowIfCancellationRequested();
                    return (order, snapshot.Preview(value, order));
                }, token);
                if (!token.IsCancellationRequested && !IsDisposed && !Disposing)
                {
                    _previewOrder = effective;
                    SetRulePreview(text);
                }
            }
            finally { _previewSerial.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!token.IsCancellationRequested && !IsDisposed && !Disposing)
                SetRulePreview("Не удалось подтвердить порядок. Проверьте черновик и актуальность профиля. Сверьте маршрут в «Соединениях».");
        }
        finally { if (ReferenceEquals(_previewRequest, request)) _previewRequest = null; }
    }

    private void PrepareRulesUiFixtureForSelfTest()
    {
        _rulesDraft = new RulesDocument("prepend:\n  - 'PROCESS-NAME,Example.exe,DIRECT'\n  - 'DOMAIN-SUFFIX,example.test,VPN'\n  - 'DOMAIN,blocked.test,REJECT'\nappend: []\ndelete: []\n");
        RefreshRulesGrid();
        _ruleProbe.Text = "app.example.test";
    }

    internal bool ExerciseProcessRuleForSelfTest()
    {
        PrepareRulesUiFixtureForSelfTest();
        using var picker = new ProcessRulePicker(["DIRECT", "VPN"], "Пример игры.exe", "VPN", false);
        picker.CreateControl(); _ = picker.Handle;
        if (picker.AcceptButton is not Button { Enabled: true }) return false;
        var rule = new EditableRule("append", $"PROCESS-NAME,{picker.ExecutableName},{picker.Route}");
        _rulesSection.SelectedIndex = 2; _rulesSearch.Text = "unrelated";
        PutDraftRule(rule, null, editMatch: false);
        if (_rulesGrid.CurrentRow?.Cells["pick"] is not DataGridViewButtonCell || _rulesGrid.Rows.Count != 1) return false;
        var index = SelectedRuleIndex;
        PutDraftRule(rule with { Raw = "PROCESS-NAME,Новое имя.exe,DIRECT" }, index, editMatch: false);
        _rulesSection.SelectedIndex = 0;
        RefreshRulesGrid();
        if (SelectedRuleIndex != index) return false;
        MoveRule(-1);  // The first rule in a section cannot cross into the preceding section.
        if (SelectedRuleIndex != index) return false;
        var originalDraft = _rulesDraft!;
        var reloaded = new RulesDocument(originalDraft.Serialize());
        if (index != 3 || reloaded.Rules.Count != 4 || reloaded.Rules[index].Match != "Новое имя.exe" ||
            reloaded.Rules[index].Section != "append" || reloaded.Rules[0].Match != "Example.exe") return false;
        // Refusing a proposed replacement or the second clear confirmation
        // must not change the active draft, row count or selection.
        var prompts = 0;
        var replacement = originalDraft.Import("append: ['DOMAIN,valid.test,DIRECT']\n", null);
        if (TryReplaceRulesDraft(replacement, (text, _) =>
        {
            if (text.Contains("Добавлено 1 · Удалено 4") && text.Contains("несохранённые")) prompts++;
            return false;
        }) || prompts != 1) return false;
        var empty = originalDraft.Import("append: []\n", null);
        if (TryReplaceRulesDraft(empty, (_, _) => ++prompts == 2) || prompts != 3) return false;
        return _rulesDirty && ReferenceEquals(_rulesDraft, originalDraft) && SelectedRuleIndex == index &&
            _rulesGrid.Rows.Count == 4 && originalDraft.Rules.SequenceEqual(reloaded.Rules);
    }
}

internal sealed class RulesDistributionPanel : Control
{
    private readonly int[] _counts = new int[4];
    internal RulesDistributionPanel() { DoubleBuffered = true; BackColor = DarkUiPalette.Surface; }
    internal void SetRules(IEnumerable<EditableRule> rules)
    {
        Array.Clear(_counts);
        foreach (var rule in rules) _counts[rule.Section == "delete" ? 3 : rule.Target == "DIRECT" ? 0 : rule.Target.StartsWith("REJECT", StringComparison.Ordinal) ? 2 : 1]++;
        Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var labels = new[] { "Напрямую", "Через прокси", "Блокировка", "Исключения" };
        var colors = new[] { Color.FromArgb(104, 209, 137), Color.FromArgb(100, 164, 255), Color.FromArgb(245, 155, 105), DarkUiPalette.Muted };
        var total = Math.Max(1, _counts.Sum());
        var x = 8;
        for (var i = 0; i < 4; i++)
        {
            var cell = new Rectangle(i * Width / 4 + 8, 0, Width / 4 - 16, Height - 10);
            TextRenderer.DrawText(e.Graphics, labels[i] + ": " + _counts[i], Font, cell, colors[i], TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            var width = i == 3 ? Width - 8 - x : (Width - 16) * _counts[i] / total;
            if (width > 0) { using var brush = new SolidBrush(colors[i]); e.Graphics.FillRectangle(brush, x, Height - 8, width, 4); x += width; }
        }
    }
}
