using System.Diagnostics;

namespace ClashSmartWatchdog;

// Shared by the automatic and explicit latest-release checks. Neither path
// ever schedules a download or changes the user's installation preference.
internal sealed class UpdateCheckSchedule(DateTime? previousSuccessUtc = null)
{
    internal DateTime DueUtc { get; private set; } = DateTime.UtcNow.AddSeconds(45);
    internal DateTime? LastSuccessUtc { get; private set; } = previousSuccessUtc;
    internal string Failure { get; private set; } = "";
    private int _failures;
    internal bool Due(bool enabled, DateTime now) => enabled && now >= DueUtc;
    internal void Complete(DateTime now, Exception? error)
    {
        if (error == null)
        {
            LastSuccessUtc = now;
            Failure = "";
            _failures = 0;
            DueUtc = now.AddHours(12);
            return;
        }

        Failure = error switch
        {
            HttpRequestException { StatusCode: { } status } => $"GitHub · HTTP {(int)status}",
            OperationCanceledException => "Время ожидания истекло",
            HttpRequestException => "Нет связи с GitHub",
            _ => "Выпуск не подтверждён"
        };
        bool transient = error is OperationCanceledException or TimeoutException ||
            error is HttpRequestException http && (http.StatusCode == null ||
                (int)http.StatusCode.Value is 408 or 429 or >= 500);
        if (!transient) { _failures = 0; DueUtc = now.AddHours(12); return; }
        _failures = Math.Min(6, _failures + 1);
        DueUtc = now.AddMinutes(Math.Min(60, 2 << (_failures - 1)));
    }

    internal static bool RunSelfTest()
    {
        var schedule = new UpdateCheckSchedule();
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        foreach (int delay in new[] {2, 4, 8, 16, 32, 60, 60})
        {
            schedule.Complete(now, new HttpRequestException("offline"));
            if (schedule.Due(true, now.AddMinutes(delay - 1)) || !schedule.Due(true, now.AddMinutes(delay)) ||
                schedule.Due(false, now.AddDays(1))) return false;
            now = schedule.DueUtc;
        }
        schedule.Complete(now, null);
        if (schedule.DueUtc != now.AddHours(12) || schedule.Failure != "") return false;
        schedule.Complete(now.AddHours(12), new TaskCanceledException());
        if (schedule.DueUtc != now.AddHours(12).AddMinutes(2) || schedule.LastSuccessUtc != now) return false;
        schedule.Complete(now, new InvalidDataException());
        return schedule.DueUtc == now.AddHours(12);
    }
}

internal sealed class UpdateCenterForm : UserControl
{
    private readonly AppConfig _config;
    private readonly AppLog _log;
    private readonly CancellationTokenSource _cancel = new();
    private readonly OutlinedUiLabel _installed = new(), _latest = new();
    private readonly Label _status = new();
    private readonly ProgressBar _progress = new() { Width = 84, Height = 9, Anchor = AnchorStyles.Right, Visible = false };
    private readonly FlowLayoutPanel _pages = new() { Dock = DockStyle.Right, WrapContents = false, AutoSize = true, Margin = Padding.Empty };
    private readonly List<GitHubReleaseStatus> _releases = new();
    private readonly Func<string, CancellationToken, Task<List<GitHubReleaseStatus>>> _getOlder;
    private readonly Action<Control, string> _tip;
    private readonly UpdateCheckSchedule _schedule;
    internal event Action<DateTime>? CheckedSuccessfully;
    internal event Action? AutoCheckPreferenceSaved;
    private readonly Label _lastCheck = new() { ForeColor = DarkUiPalette.Muted, Dock = DockStyle.Fill,
        AutoEllipsis = true, Padding = new Padding(20, 0, 0, 0) };
    private Task<GitHubReleaseStatus>? _checkingLatest;
    private int _checkNumber;
    private readonly Label _actionHint = new() { Dock = DockStyle.Top, AutoSize = true, ForeColor = DarkUiPalette.Muted, Visible = false };
    private readonly Label _outcome = new() { Dock = DockStyle.Top, AutoSize = true, Visible = false };
    private readonly Label _notesTitle = new() { Text = "Что нового", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly RichTextBox _detail = new() { Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None,
        ScrollBars = RichTextBoxScrollBars.Vertical, DetectUrls = false,
        BackColor = DarkUiPalette.Surface, AccessibleName = "Заметки выпуска" };
    private readonly Button _check = ActionButton("Проверить обновления"), _download = ActionButton("Скачать"),
        _install = ActionButton("Запустить установку"), _logs = ActionButton("Открыть журналы");
    private readonly DarkCheckBox _autoCheck = new() { Text = "Автоматически проверять обновления", Dock = DockStyle.Fill };
    private readonly DarkCheckBox _installAfter = new() { Text = "Запустить установку после скачивания", Dock = DockStyle.Fill };
    private readonly Func<CancellationToken, Task<GitHubReleaseStatus>> _getRelease;
    private readonly Func<GitHubUpdate, CancellationToken, Task<string>> _stage;
    private readonly Func<string, CancellationToken, Task<int>> _runInstaller;
    private static string LogDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClashSmartWatchdogBackups", "InstallLogs");
    private GitHubUpdate? _update;
    private string? _installer;
    private bool _busy;
    private bool _downloading;

    internal UpdateCenterForm(AppConfig config, AppLog log, Action<Control, string> tip, Action goBack,
        Func<CancellationToken, Task<GitHubReleaseStatus>>? getRelease = null,
        Func<GitHubUpdate, CancellationToken, Task<string>>? stage = null,
        Func<string, CancellationToken, Task<int>>? runInstaller = null,
        Func<string, CancellationToken, Task<List<GitHubReleaseStatus>>>? getOlder = null,
        DateTime? previousSuccessUtc = null)
    {
        _config = config; _log = log;
        _schedule = new UpdateCheckSchedule(previousSuccessUtc);
        _getRelease = getRelease ?? (ct => GitHubUpdates.CheckStatusAsync(ct));
        _tip = tip;
        _getOlder = getOlder ?? ((version, ct) => GitHubUpdates.OlderNotesAsync(version, ct));
        _stage = stage ?? ((update, ct) => GitHubUpdates.DownloadAndStageAsync(update, ct, received: bytes =>
        {
            if (bytes < 0) { _status.Text = "Проверяю файлы архива…"; _progress.Style = ProgressBarStyle.Marquee; return; }
            _progress.Value = (int)(100 * bytes / update.Size);
            _status.Text = $"Скачивание {_progress.Value}% · {bytes / 1048576d:0.0} из {update.Size / 1048576d:0.0} МБ";
        }));
        _runInstaller = runInstaller ?? ((path, ct) => RunInstallerAsync(path, ct, ShowInstallStep));
        AutoScaleMode = AutoScaleMode.Dpi; BackColor = Color.FromArgb(10, 19, 33);
        ForeColor = Color.FromArgb(232, 237, 247); Font = new Font("Segoe UI", 9.5f);
        DarkNativeTheme.Apply(this);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 1, RowCount = 10 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var height in new[] { 44, 58, 30 }) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        foreach (var height in new[] { 26, 35, 28 }) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(layout);
        var back = ActionButton("← В помощь");
        tip(back, "Возвращает к справке. Начатая загрузка продолжится в фоне.");
        back.Click += (_, _) => goBack();
        var navigation = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
        navigation.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        navigation.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        back.Anchor = AnchorStyles.Right;
        navigation.Controls.Add(new Label { Text = "Обновление программы", Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 15, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
        navigation.Controls.Add(back, 1, 0);
        layout.Controls.Add(navigation, 0, 0);
        var versions = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        versions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); versions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _installed.Text = "Установлено\r\n" + BuildInfo.Version; _latest.Text = "Найдено\r\n—";
        foreach (var label in new[] { _installed, _latest })
        {
            label.Dock = DockStyle.Fill;
            label.Padding = new Padding(10);
            label.BackColor = Color.FromArgb(20, 36, 58);
            label.TextAlign = ContentAlignment.MiddleLeft;
        }
        _installed.Margin = new Padding(0, 0, 5, 0); _latest.Margin = new Padding(5, 0, 0, 0);
        versions.Controls.Add(_installed, 0, 0); versions.Controls.Add(_latest, 1, 0); layout.Controls.Add(versions, 0, 1);
        _status.Dock = DockStyle.Fill; _status.TextAlign = ContentAlignment.MiddleLeft; _status.Font = new Font("Segoe UI", 10, FontStyle.Bold);
        var state = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = Padding.Empty };
        state.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        state.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _status.Text = "Ожидаю проверки"; state.Controls.Add(_status, 0, 0); state.Controls.Add(_progress, 1, 0);
        layout.Controls.Add(state, 0, 2);
        var messages = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, Margin = Padding.Empty, ColumnCount = 1, RowCount = 2
        };
        messages.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        messages.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        messages.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.ClientSizeChanged += (_, _) =>
        {
            foreach (var label in new[] { _outcome, _actionHint })
                label.MaximumSize = new Size(Math.Max(1, layout.ClientSize.Width - layout.Padding.Horizontal - label.Margin.Horizontal), 0);
        };
        messages.Controls.Add(_outcome, 0, 0);
        messages.Controls.Add(_actionHint, 0, 1);
        layout.Controls.Add(messages, 0, 3);

        _detail.Dock = DockStyle.Fill; _detail.ForeColor = DarkUiPalette.Text;
        _detail.Text = "Заметки появятся после проверки обновлений.";
        DarkNativeTheme.Apply(_detail);
        var changes = new SurfaceCardPanel { Dock = DockStyle.Fill, BackColor = DarkUiPalette.Surface,
            Padding = new Padding(10, 4, 10, 9), Margin = new Padding(0, 4, 0, 0) };
        var heading = new Panel { Dock = DockStyle.Top, Height = 32, Margin = Padding.Empty };
        _notesTitle.Font = _status.Font;
        heading.Controls.Add(_notesTitle);
        heading.Controls.Add(_pages);
        changes.Controls.Add(_detail);
        changes.Controls.Add(heading);
        layout.Controls.Add(changes, 0, 9);
        _autoCheck.Checked = config.AutoCheckUpdates;
        _autoCheck.CheckedChanged += (_, _) =>
        {
            if (_config.AutoCheckUpdates == _autoCheck.Checked) return;
            try
            {
                lock (_config.PersistenceGate)
                {
                    var previous = _config.AutoCheckUpdates;
                    _config.AutoCheckUpdates = _autoCheck.Checked;
                    try { _config.Save(); }
                    catch { _config.AutoCheckUpdates = previous; throw; }
                }
            }
            catch (Exception ex)
            {
                _autoCheck.Checked = _config.AutoCheckUpdates;
                ShowDetail("Не удалось сохранить настройку. " + ex.Message);
                return;
            }
            AutoCheckPreferenceSaved?.Invoke();
            RefreshCheckSummary();
        };
        tip(_autoCheck, AppConfig.UpdateCheckHelp);
        tip(_installAfter, "После загрузки и проверки архива Watchdog сам запустит установщик. Пока идёт скачивание, выбор можно изменить.");
        _installAfter.CheckedChanged += (_, _) => { if (_downloading) DescribeDownload(); };
        layout.Controls.Add(_autoCheck, 0, 4);
        layout.Controls.Add(_lastCheck, 0, 5);
        tip(_lastCheck, AppConfig.UpdateCheckHelp);
        RefreshCheckSummary();
        layout.Controls.Add(_installAfter, 0, 6);
        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true, AutoScroll = false, Margin = Padding.Empty
        };
        void AddAction(Button button, string help)
        {
            var host = new Panel { Size = button.Size, Margin = button.Margin };
            button.Dock = DockStyle.Fill; host.Controls.Add(button); actions.Controls.Add(host);
            tip(host, help); tip(button, help);
            if (button == _download || button == _install)
            {
                // Disabled native buttons do not receive mouse messages. An enabled
                // read-only caption supplies the same hit area and delayed tooltip.
                var caption = new OutlinedUiLabel { Dock = DockStyle.Fill, Text = button.Text, TextAlign = ContentAlignment.MiddleCenter,
                    BackColor = DarkUiPalette.Surface2, ForeColor = DarkUiPalette.Muted,
                    Visible = !button.Enabled };
                host.Controls.Add(caption); caption.BringToFront();
                tip(caption, help + (button == _download ? " Доступно, когда найдена новая версия." : " Доступно после проверки скачанного архива."));
                button.EnabledChanged += (_, _) => caption.Visible = !button.Enabled;
            }
        }
        AddAction(_check, "Сравнивает установленную версию с последним публичным выпуском на GitHub.");
        AddAction(_download, "Скачивает найденную версию, сверяет размер, SHA256 и файлы архива. С отмеченной галочкой сразу запустит установку.");
        AddAction(_install, "Запускает установщик уже проверенного архива. Watchdog перезапустится после подготовки новой версии.");
        AddAction(_logs, "Открывает папку с журналами установки. В последнем файле Setup можно посмотреть этап и причину ошибки.");
        layout.Controls.Add(actions, 0, 7);
        var logs = new Label { Text = "Журналы установки: " + LogDirectory, Dock = DockStyle.Fill, AutoEllipsis = true, ForeColor = DarkUiPalette.Muted };
        tip(logs, LogDirectory); layout.Controls.Add(logs, 0, 8);
        Busy(false);
        _check.Click += async (_, _) => await CheckAsync();
        _download.Click += async (_, _) => await DownloadAsync();
        _install.Click += async (_, _) =>
        {
            if (!_busy && _installer != null && WatchdogDialog.Show(this, "Запустить установку? Watchdog будет перезапущен.", "Обновление", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                await InstallAsync();
        };
        _logs.Click += (_, _) => OpenLogs();
    }

    internal bool BackgroundCheckDue => !_busy && _checkingLatest is not { IsCompleted: false } &&
        _schedule.Due(_config.AutoCheckUpdates, DateTime.UtcNow);

    private void RefreshCheckSummary()
    {
        string success = _schedule.LastSuccessUtc is { } time
            ? $"Успешная проверка · {time.ToLocalTime():dd.MM.yyyy HH:mm}"
            : "Успешных проверок пока нет";
        string error = _schedule.Failure == "" ? "" : " · " + _schedule.Failure;
        string next = !_config.AutoCheckUpdates || _schedule.Failure == "" ? "" :
            $" · повтор {_schedule.DueUtc.ToLocalTime():dd.MM HH:mm}";
        _lastCheck.Text = success + error + next;
        _lastCheck.AccessibleName = _lastCheck.Text;
    }

    internal Task<GitHubReleaseStatus> ReadLatestAsync()
    {
        if (_checkingLatest is { IsCompleted: false }) return _checkingLatest;
        return _checkingLatest = CheckLatestCoreAsync();
    }

    private async Task<GitHubReleaseStatus> CheckLatestCoreAsync()
    {
        try
        {
            var result = await _getRelease(_cancel.Token);
            var now = DateTime.UtcNow;
            _schedule.Complete(now, null);
            if (!IsDisposed && !Disposing) CheckedSuccessfully?.Invoke(now);
            return result;
        }
        catch (Exception ex) when (!_cancel.IsCancellationRequested)
        {
            _schedule.Complete(DateTime.UtcNow, ex);
            throw;
        }
        finally { if (!IsDisposed && !Disposing) RefreshCheckSummary(); }
    }

    internal void Open()
    {
        RefreshCheckSummary();
        _autoCheck.Checked = _config.AutoCheckUpdates;
        if (!_busy && _installer == null) _ = CheckAsync();
    }

    internal string OutcomeText => _outcome.Text;
    internal void ShowOutcome(string message, Color color)
    {
        _outcome.Visible = true;
        _outcome.Text = message;
        _outcome.ForeColor = color;
        _outcome.AccessibleName = message;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _cancel.Cancel(); _cancel.Dispose(); }
        base.Dispose(disposing);
    }

    private static Button ActionButton(string text)
    {
        using var measureFont = new Font("Segoe UI", 9.5f);
        var width = Math.Max(120, TextRenderer.MeasureText(text, measureFont).Width + 30);
        var b = new DarkFlatButton { Text = text, Size = new Size(width, 34), MinimumSize = new Size(120, 34), Margin = new Padding(0, 0, 8, 8), BackColor = Color.FromArgb(20, 37, 62), ForeColor = Color.White };
        b.FlatAppearance.BorderColor = Color.FromArgb(61, 97, 140); return b;
    }

    private void Busy(bool busy, bool allowInstallChoice = false)
    {
        _busy = busy;
        _check.Enabled = !busy;
        _download.Enabled = !busy && _update != null && _installer == null;
        _installAfter.Enabled = _installer == null && (!busy || allowInstallChoice);
        _install.Enabled = !busy && _installer != null;
    }
    private async Task CheckAsync()
    {
        if (_busy) return; var check = ++_checkNumber;
        Busy(true, allowInstallChoice: true); _status.Text = "Проверяю GitHub…";
        try
        {
            var result = await ReadLatestAsync(); if (IsDisposed) return;
            if (_update != result.Update) _installer = null;
            _update = result.Update; _latest.Text = "Найдено\r\n" + result.LatestVersion;
            _releases.Clear(); _releases.Add(result);
            RebuildPages();
            _ = LoadOlderAsync(result.LatestVersion, check);
            _status.Text = _update == null ? "Установлена актуальная версия" : _installer == null ? "Доступна новая версия" : "Архив готов к установке";
            ShowDetail(_update == null ? "" : _installer == null
                ? "Нажмите «Скачать». Галочка ниже определяет, запустится ли установка сразу после проверки архива."
                : "Нажмите «Запустить установку», когда будете готовы перезапустить Watchdog.");
        }
        catch (OperationCanceledException) when (_cancel.IsCancellationRequested) { }
        catch (Exception ex) { _log.Warn("UPDATE", ex.Message); if (!IsDisposed) { _status.Text = "Не удалось проверить"; ShowDetail(ex.Message); } }
        finally { if (!IsDisposed) Busy(false); }
    }
    private async Task DownloadAsync()
    {
        if (_busy || _installer != null || _update == null) return;
        _downloading = true;
        Busy(true, allowInstallChoice: true);
        _status.Text = "Скачиваю и проверяю…";
        _progress.Style = ProgressBarStyle.Continuous; _progress.Value = 0; _progress.Visible = true;
        DescribeDownload();
        try
        {
            _installer = await _stage(_update, _cancel.Token);
            _downloading = false;
            if (IsDisposed || _cancel.IsCancellationRequested) return;
            if (_installAfter.Checked) await InstallAsync(afterDownload: true);
            else { _status.Text = "Архив готов к установке"; ShowDetail("Размер, SHA256 и файлы проверены. Нажмите «Запустить установку», когда будете готовы."); }
        }
        catch (OperationCanceledException) when (_cancel.IsCancellationRequested) { }
        catch (Exception ex) { _log.Warn("UPDATE", ex.Message); if (!IsDisposed) { _status.Text = "Не удалось подготовить обновление"; ShowDetail(ex.Message); } }
        finally { _downloading = false; if (!IsDisposed) { _progress.Visible = false; Busy(false); } }
    }

    private void DescribeDownload() => ShowDetail(_installAfter.Checked
        ? "После проверки архива установка начнётся автоматически."
        : "После проверки архив будет готов. Для установки нажмите «Запустить установку».");
    private async Task InstallAsync(bool afterDownload = false)
    {
        if (_installer == null) return;
        Busy(true);
        try
        {
            _log.Info("UPDATE", $"Starting verified installer for {_update?.Version}; trigger={(afterDownload ? "after-download" : "manual")}.");
            _status.Text = "Устанавливаю обновление…";
            _progress.Style = ProgressBarStyle.Marquee; _progress.Visible = true;
            ShowDetail("Watchdog продолжает работу во время подготовки. Установщик перезапустит его и проверит запуск. Ход установки записывается в журнал.");
            var exitCode = await _runInstaller(_installer, _cancel.Token);
            if (IsDisposed) return;
            if (exitCode != 0) throw new InvalidOperationException($"Установщик завершился с кодом {exitCode}. Откройте последний журнал Setup.");
            _installer = null; _update = null;
            _status.Text = "Установка завершена";
        }
        catch (OperationCanceledException) when (_cancel.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _log.Warn("UPDATE", ex.Message);
            if (IsDisposed) return;
            if (!File.Exists(_installer) || !File.Exists(Path.Combine(Path.GetDirectoryName(_installer!)!, "Scripts", "Run-Setup.ps1"))) _installer = null;
            _status.Text = "Не удалось установить обновление"; ShowDetail(ex.Message);
        }
        finally { if (!IsDisposed) { _progress.Visible = false; Busy(false); } }
    }

    private void ShowInstallStep(int step)
    {
        string[] names = ["Проверка пакета", "Подготовка исходников", "Проверка системы", "Резервная копия",
            "Подготовка SDK и сборка", "Проверка программы", "Проверка интерфейса", "Проверка трея перед перезапуском", "Перезапуск Watchdog"];
        if (step < 1 || step > names.Length) return;
        _status.Text = $"Установка · {step}/{names.Length} · {names[step - 1]}";
        _progress.Style = ProgressBarStyle.Continuous;
        _progress.Value = (step - 1) * 100 / names.Length;
    }

    private static async Task<int> RunInstallerAsync(string launcher, CancellationToken ct, Action<int>? report)
    {
        ct.ThrowIfCancellationRequested();
        var root = Path.GetDirectoryName(launcher)!;
        var script = Path.Combine(root, "Scripts", "Run-Setup.ps1");
        if (!File.Exists(script)) throw new FileNotFoundException("Папка обновления была очищена. Скачайте архив ещё раз.");
        var ps = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var start = new ProcessStartInfo(ps) { WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true };
        var token = Guid.NewGuid().ToString("N");
        start.Environment["CSW_UPDATE_PROGRESS"] = token;
        var progressFile = Path.Combine(Path.GetTempPath(), $"csw-progress-{token}.txt");
        var spaceFile = progressFile + ".space";
        foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, "-InAppUpdate" })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Windows не запустила установщик.");
        var exit = process.WaitForExitAsync(ct);
        int last = 0;
        while (!exit.IsCompleted)
        {
            if (File.Exists(progressFile))
            {
                try
                {
                    if (int.TryParse(await File.ReadAllTextAsync(progressFile, ct), out var step) && step > last && step <= 9)
                    { last = step; report?.Invoke(step); }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            await Task.WhenAny(exit, Task.Delay(250, ct));
        }
        await exit;
        if (process.ExitCode != 0 && File.Exists(spaceFile))
        {
            var detail = await File.ReadAllTextAsync(spaceFile, ct);
            File.Delete(spaceFile);
            throw new IOException("Недостаточно места для установки и отката. " +
                detail.Replace("required", "нужно").Replace("available", "свободно").Replace("MiB", "МиБ"));
        }
        return process.ExitCode;
    }
    private void OpenLogs()
    {
        var path = LogDirectory;
        try { Directory.CreateDirectory(path); Process.Start(new ProcessStartInfo("explorer.exe", path) { UseShellExecute = true }); }
        catch (Exception ex) { _status.Text = "Не удалось открыть журналы"; ShowDetail(path + "\r\n" + ex.Message); }
    }

    private void ShowDetail(string message)
    {
        _actionHint.Text = message;
        _actionHint.Visible = message.Length != 0;
    }

    private async Task LoadOlderAsync(string latest, int check)
    {
        try
        {
            var older = await _getOlder(latest, _cancel.Token);
            if (IsDisposed || check != _checkNumber) return;
            _releases.AddRange(older);
            RefreshPageNavigation();
        }
        catch (OperationCanceledException) when (_cancel.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (IsDisposed || check != _checkNumber) return;
            _log.Warn("UPDATE", "Release history: " + ex.Message);
            var hint = new Label { AutoSize = true, Text = "История недоступна", ForeColor = DarkUiPalette.Muted };
            _pages.Controls.Add(hint);
            _tip(hint, "Нажмите «Проверить обновления», чтобы повторить загрузку прошлых выпусков.");
        }
    }

    private void RebuildPages()
    {
        while (_pages.Controls.Count > 0) _pages.Controls[0].Dispose();
        Button Arrow(string glyph, string help, int direction)
        {
            var arrow = new DarkFlatButton { Text = glyph, AccessibleName = help, Size = new Size(30, 24) };
            _tip(arrow, help);
            arrow.Click += (_, _) => SelectNotes(_notesIndex + direction);
            return arrow;
        }
        _pages.Controls.Add(Arrow("←", "Более новый выпуск", -1));
        _pages.Controls.Add(new Label { Width = 42, Height = 24, TextAlign = ContentAlignment.MiddleCenter });
        _pages.Controls.Add(Arrow("→", "Предыдущий выпуск", 1));
        SelectNotes(0);
    }

    private int _notesIndex;
    private void SelectNotes(int index)
    {
        var release = _releases[index];
        _notesIndex = index;
        _notesTitle.Text = $"Что нового в {release.LatestVersion}";
        RefreshPageNavigation();
        _detail.Text = FormatNotes(release);
        _detail.Select(0, 0);
        _detail.ScrollToCaret();
    }

    private void RefreshPageNavigation()
    {
        _pages.Controls[0].Enabled = _notesIndex > 0;
        _pages.Controls[1].Text = $"{_notesIndex + 1} / {_releases.Count}";
        _pages.Controls[2].Enabled = _notesIndex + 1 < _releases.Count;
    }

    private const string MissingNotes = "Автор выпуска не добавил описание.";
    private static string FormatNotes(GitHubReleaseStatus release)
    {
        string[] source = release.ReleaseNotes.ReplaceLineEndings("\n").Split('\n');
        static bool Intro(string line)
        {
            var heading = line.Trim().TrimStart('#').TrimStart();
            return heading.Equals("Что нового", StringComparison.OrdinalIgnoreCase) ||
                heading.StartsWith("Что нового в ", StringComparison.OrdinalIgnoreCase);
        }
        static bool Footer(string line) =>
            line.StartsWith("При переходе с ", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("Для обновления в приложении", StringComparison.OrdinalIgnoreCase);
        static string Render(IEnumerable<string> lines) =>
            string.Join("\r\n", lines.Select(line =>
            {
                var heading = line.TrimStart('#');
                if (heading.Length < line.Length && heading.StartsWith(' ')) return heading.TrimStart();
                return line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal)
                    ? "• " + line[2..] : line;
            })).Trim();

        var notes = source.SkipWhile(line => string.IsNullOrWhiteSpace(line) || Intro(line)).ToArray();
        var body = Render(notes.TakeWhile(line => !line.StartsWith("## ", StringComparison.Ordinal) && !Footer(line)));
        if (body.Length == 0)
        {
            // Older releases sometimes start directly with "## Исправления".
            body = Render(notes.TakeWhile(line => !Footer(line) &&
                !line.StartsWith("## Установка", StringComparison.OrdinalIgnoreCase) &&
                !line.StartsWith("## Проверки выпуска", StringComparison.OrdinalIgnoreCase)));
            if (body.Length == 0) body = Render(notes);
        }
        return body.Length == 0 ? MissingNotes : body;
    }

    private static bool CheckReleaseDescriptions()
    {
        string Render(string notes) => FormatNotes(new GitHubReleaseStatus(BuildInfo.Version, null, notes));
        foreach (string sample in new[] { "## Что нового\n- Видно", "## Что нового в 14.9.60\n- Видно",
            "## Исправления\n- Видно", "- Видно" })
        {
            var shown = Render(sample + "\n## Установка\nСкрыто");
            if (!shown.Contains("Видно") || shown.Contains("Скрыто")) return false;
        }
        if (Render("  \r\n") != MissingNotes) return false;
        // The build job points this at the exact text to be published.
        if (Environment.GetEnvironmentVariable("WATCHDOG_RELEASE_NOTES_FILE") is { Length: > 0 } path)
        {
            var raw = File.ReadAllText(path);
            var expected = raw.ReplaceLineEndings("\n").Split('\n')
                .Skip(1).TakeWhile(line => !line.StartsWith("## ", StringComparison.Ordinal))
                .Where(line => line.StartsWith("- ", StringComparison.Ordinal)).ToArray();
            string shown = Render(raw);
            if (expected.Length == 0 || !expected.All(line => shown.Contains("• " + line[2..]))) return false;
        }
        return true;
    }

    internal static bool ExerciseActionsForSelfTest(AppConfig config, AppLog log)
    {
        bool Fail(string detail) { log.Warn("UPDATE-SELFTEST", detail); return false; }
        if (!UpdateCheckSchedule.RunSelfTest()) return Fail("Update retry timing");
        if (!CheckReleaseDescriptions()) return Fail("Release notes format");
        var release = new GitHubUpdate("99.0.0", new Uri("https://example.invalid/"), 1, "fixture");
        int requests = 0;
        bool offline = true;
        var lastSuccessfulCheck = DateTime.UtcNow.AddDays(-1);
        using (var retry = new UpdateCenterForm(new AppConfig { AutoCheckUpdates = true }, log, (_, _) => { }, () => { },
            _ =>
            {
                requests++;
                return offline
                    ? Task.FromException<GitHubReleaseStatus>(new HttpRequestException("offline"))
                    : Task.FromResult(new GitHubReleaseStatus(release.Version, release, "- Видно"));
            }, getOlder: (_, _) => Task.FromResult(new List<GitHubReleaseStatus>()), previousSuccessUtc: lastSuccessfulCheck))
        {
            retry.Open();
            if (requests != 1 || retry.BackgroundCheckDue || retry._schedule.LastSuccessUtc != lastSuccessfulCheck ||
                !retry._lastCheck.Text.Contains("Нет связи") || !retry._lastCheck.Text.Contains("повтор"))
                return Fail("Offline release check lost its previous timestamp or retried immediately.");
            offline = false;
            retry.Open();
            if (requests != 2 || retry._schedule.LastSuccessUtc == lastSuccessfulCheck ||
                retry._schedule.Failure != "" || !retry._download.Enabled || retry._installer != null)
                return Fail("A successful recheck did not reset the failure state.");
        }
        int launches = 0;
        bool reject = false;
        TaskCompletionSource<string>? pending = null;
        using var view = new UpdateCenterForm(config, log, (control, help) => control.AccessibleDescription = help, () => { },
            ct => Task.FromResult(new GitHubReleaseStatus(release.Version, release, "## Что нового\n\n- Заметка выпуска")),
            (update, ct) => reject ? Task.FromException<string>(new InvalidDataException("Invalid test archive")) : pending?.Task ?? Task.FromResult("verified-fixture"),
            (path, ct) => { launches++; return Task.FromResult(path == "verified-fixture" ? 0 : 1); },
            (_, _) => Task.FromResult(Enumerable.Range(1, 4).Select(i => new GitHubReleaseStatus($"98.0.{5-i}", null, $"History {i}")).ToList()));
        view.CreateControl(); _ = view.Handle;
        var actions = (FlowLayoutPanel)view._logs.Parent!.Parent!;
        foreach (var width in new[] { 450, 1050 })
        {
            view.Size = new Size(width, 690);
            view.PerformLayout();
            if (actions.VerticalScroll.Visible || actions.HorizontalScroll.Visible ||
                actions.Controls.Cast<Control>().Any(c => !actions.ClientRectangle.Contains(c.Bounds)) ||
                (width == 450) != (view._logs.Parent.Top > view._check.Parent!.Top)) return Fail("Action buttons do not fit at " + width);
        }
        view.Open();
        if (view._pages.Controls.Count != 3) return false;
        var messages = view._actionHint.Parent!;
        var changes = view._detail.Parent!;
        var heading = view._notesTitle.Parent!;
        foreach (var width in new[] { 450, 1050 })
        {
            view.Size = new Size(width, 690);
            view.PerformLayout();
            if (messages.Bottom > view._autoCheck.Top || actions.Bottom > changes.Top || heading.Bottom > view._detail.Top)
                return Fail($"Overlapping update sections at {width}: messages={messages.Bounds}; options={view._autoCheck.Bounds}; actions={actions.Bounds}; notes={changes.Bounds}; heading={heading.Bounds}; body={view._detail.Bounds}");

            view.ShowOutcome("Обновление установлено. " + string.Join(" ", Enumerable.Repeat("Проверка запуска завершена.", 6)), Color.LightGreen);
            view.ShowDetail(string.Join(" ", Enumerable.Repeat("Проверьте подробности в журнале установки.", 6)));
            messages.PerformLayout();
            if (view._outcome.Bottom > view._actionHint.Top ||
                messages.Bottom > view._autoCheck.Top || actions.Bottom > changes.Top ||
                heading.Bottom > view._detail.Top || view._detail.Height <= 0)
                return Fail($"Overlapping update messages at {width}: outcome={view._outcome.Bounds}; hint={view._actionHint.Bounds}; notes={changes.Bounds}; heading={heading.Bounds}; body={view._detail.Bounds}");
            view._outcome.Visible = false;
        }
        view.Open();
        static Control? Hit(Button button) => button.Parent!.GetChildAtPoint(
            new Point(button.Width / 2, button.Height / 2), GetChildAtPointSkip.Invisible);
        static bool HasDisabledTip(Button button) => Hit(button) is OutlinedUiLabel caption &&
            caption.Enabled && caption.Text == button.Text && caption.AccessibleDescription?.Contains("Доступно") == true;
        if (!HasDisabledTip(view._install) || Hit(view._download) != view._download) return false;
        for (int i = 0; i < 4; i++) ((Button)view._pages.Controls[2]).PerformClick();
        if (!view._notesTitle.Text.Contains("98.0.1") || !view._detail.Text.Contains("History 4")) return false;
        for (int i = 0; i < 4; i++) ((Button)view._pages.Controls[0]).PerformClick();
        if (view._notesTitle.Text != "Что нового в 99.0.0" || view._detail.Text != "• Заметка выпуска" ||
            !view._download.Enabled || view._installAfter.Checked || view._install.Enabled || launches != 0) return false;
        view.Size = new Size(450, 500);
        view.PerformLayout();
        if (view._detail.Height <= 20 ||
            view._detail.GetPositionFromCharIndex(view._detail.TextLength - 1).Y >= view._detail.ClientSize.Height)
            return Fail("Short release notes do not fit: " + view._detail.Bounds);
        view._detail.Text = string.Join(Environment.NewLine, Enumerable.Repeat("• Подробности длинного выпуска.", 30));
        view._detail.Select(view._detail.TextLength, 0);
        view._detail.ScrollToCaret();
        if (view._detail.GetCharIndexFromPosition(Point.Empty) <= 0) return Fail("Long release notes did not scroll to the end");
        view.SelectNotes(0);
        if (view._detail.GetCharIndexFromPosition(Point.Empty) != 0 || view._detail.SelectionStart != 0)
            return Fail("Changing release did not restore the top of its notes");
        if (Environment.GetEnvironmentVariable("WATCHDOG_UI_CAPTURE_DIR") is { Length: > 0 } output)
        {
            Directory.CreateDirectory(output);
            using var page = new Bitmap(view.Width, view.Height);
            view.DrawToBitmap(page, view.ClientRectangle);
            page.Save(Path.Combine(output, "updates-compact.png"));
        }
        view._download.PerformClick();
        view.Open();
        if (!HasDisabledTip(view._download) || Hit(view._install) != view._install) return false;
        if (!view._install.Enabled || view._download.Enabled || launches != 0 || !view._detail.Text.Contains("Заметка выпуска")) return false;
        view._installAfter.Checked = true;
        if (view._installAfter.Enabled || !view._installAfter.Checked) return false;
        using (var choice = new Bitmap(view._installAfter.Width, view._installAfter.Height))
        {
            view._installAfter.DrawToBitmap(choice, view._installAfter.ClientRectangle);
            int ink = 0;
            int left = view._installAfter.LogicalToDeviceUnits(20);
            int right = Math.Min(choice.Width, view._installAfter.LogicalToDeviceUnits(250));
            for (int y = 0; y < choice.Height; y++)
                for (int x = left; x < right; x++)
                    if (choice.GetPixel(x, y).R >= 120) ink++;
            if (ink <= 20) return false;
        }
        view.InstallAsync().GetAwaiter().GetResult();
        view.Open();
        reject = true;
        view._installAfter.Checked = true; view._download.PerformClick();
        if (launches != 1 || view._install.Enabled || !view._download.Enabled || !view._installAfter.Checked) return false;
        reject = false;
        // A slow download must honor the last choice and dispatch exactly once.
        foreach (bool install in new[] { false, true })
        {
            pending = new TaskCompletionSource<string>();
            view._installAfter.Checked = !install;
            view.Open();
            if (view._installAfter.Checked != !install) return false;
            var active = view.DownloadAsync();
            if (active.IsCompleted || view._download.Enabled || !view._installAfter.Enabled) return false;
            view._installAfter.Checked = install;
            int before = launches;
            pending.SetResult("verified-fixture");
            var timer = Stopwatch.StartNew();
            while (!active.IsCompleted && timer.ElapsedMilliseconds < 2000) Application.DoEvents();
            if (!active.IsCompletedSuccessfully || launches != before + (install ? 1 : 0) ||
                view._install.Enabled == install) return false;
            if (!install) view.InstallAsync().GetAwaiter().GetResult();
        }
        return launches == 3 && !view._install.Enabled && !view._download.Enabled &&
            new Control[] { view._check, view._download, view._install, view._logs, view._autoCheck, view._installAfter }
                .All(c => c.AccessibleDescription?.Length > 20);
    }
}
