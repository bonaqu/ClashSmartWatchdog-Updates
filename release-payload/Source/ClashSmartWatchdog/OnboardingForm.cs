namespace ClashSmartWatchdog;

internal sealed class OnboardingForm : Form
{
    private readonly Action _completed;
    private readonly Label _step = new();
    private readonly Label _title = new();
    private readonly RichTextBox _body = new();
    private readonly DarkFlatButton _back = new();
    private readonly DarkFlatButton _next = new();
    private readonly DarkFlatButton _skip = new();
    private readonly Font _baseFont = new("Segoe UI", 10f);
    private readonly Font _titleFont = new("Segoe UI", 22f, FontStyle.Bold);
    private readonly Font _bodyFont = new("Segoe UI", 11f);
    private int _index;

    private readonly (string Title, string Body)[] _pages =
    {
        (
            "Watchdog сам следит за качеством",
            "Clash Smart Watchdog наблюдает за выбранной Smart-группой и старается удерживать хороший сервер. " +
            "Кратковременный скачок ping или один неудачный тест не заставляют его сразу переключаться. " +
            "Смена происходит после подтверждения проблемы или устойчивого преимущества кандидата."
        ),
        (
            "Smart-группа — это тип маршрута",
            "AWG3 Smart, VLESS/Xray Smart, HY2 Smart и WireGuard Smart — это отдельные семейства прокси. " +
            "Ты выбираешь нужное семейство, а конкретную физическую ноду внутри него Watchdog подбирает сам. " +
            "Обычные Relay-* и *-Stable группы в Clash остаются доступны для ручного или аварийного режима."
        ),
        (
            "Основной трафик и режим GLOBAL",
            "В режиме правил выбор «Напрямую» или «Через VPN» управляет запросами, которые дошли до последнего правила MATCH. " +
            "Более ранние правила для сайтов и программ продолжают действовать. " +
            "Режим GLOBAL меняется в Clash Verge. В нём обычные правила могут игнорироваться."
        ),
        (
            "Смотри на статус, а не на сырые логи",
            "Зелёный статус означает нормальную работу. Жёлто-оранжевые состояния — проверка или деградация, фиолетовый — переключение, серый — ручной режим, красный — ошибка. " +
            "Наведи мышь на элементы интерфейса: почти у каждого важного пункта есть подсказка. " +
            "Если что-то непонятно, открой раздел «Помощь» или «Диагностика»."
        )
    };

    public OnboardingForm(Action completed)
    {
        _completed = completed;
        Text = "Добро пожаловать в Clash Smart Watchdog";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoScaleMode = AutoScaleMode.Dpi;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(720, 430);
        BackColor = Color.FromArgb(18, 21, 27);
        ForeColor = Color.FromArgb(241, 244, 248);
        Font = _baseFont;
        var tips = UiHelp.ForDialog(this);

        var accent = new Panel { Dock = DockStyle.Left, Width = 6, BackColor = Color.FromArgb(90, 141, 238) };
        Controls.Add(accent);

        _step.AutoSize = true;
        _step.ForeColor = Color.FromArgb(157, 165, 179);
        _step.Location = new Point(34, 28);
        Controls.Add(_step);

        _title.AutoSize = false;
        _title.Font = _titleFont;
        _title.Location = new Point(32, 60);
        _title.MaximumSize = new Size(650, 70);
        Controls.Add(_title);

        // A read-only rich text surface can scroll on small/high-DPI screens.
        // A fixed Label previously clipped the final lines of the tutorial.
        _body.ReadOnly = true;
        _body.BorderStyle = BorderStyle.None;
        _body.BackColor = BackColor;
        _body.ForeColor = Color.FromArgb(211, 216, 224);
        _body.Font = _bodyFont;
        _body.WordWrap = true;
        _body.DetectUrls = false;
        _body.TabStop = false;
        _body.ScrollBars = RichTextBoxScrollBars.Vertical;
        DarkNativeTheme.Apply(_body);
        Controls.Add(_body);

        _back.Text = "Назад";
        _back.Size = new Size(100, 36);
        _back.Location = new Point(330, 360);
        _back.FlatStyle = FlatStyle.Flat;
        _back.BackColor = DarkUiPalette.Surface2;
        _back.ForeColor = DarkUiPalette.Text;
        _back.FlatAppearance.BorderColor = DarkUiPalette.Border;
        _back.FlatAppearance.BorderSize = 1;
        _back.FlatAppearance.MouseOverBackColor = DarkUiPalette.Hover;
        _back.FlatAppearance.MouseDownBackColor = DarkUiPalette.Selected;
        _back.Click += (_, _) => { if (_index > 0) { _index--; RefreshPage(); } };
        Controls.Add(_back);
        UiHelp.Set(tips, _back, "Возвращает к предыдущему шагу обучения.");

        _next.Text = "Далее";
        _next.Size = new Size(110, 36);
        _next.Location = new Point(438, 360);
        _next.FlatStyle = FlatStyle.Flat;
        _next.BackColor = DarkUiPalette.Selected;
        _next.ForeColor = Color.White;
        _next.FlatAppearance.BorderColor = DarkUiPalette.Border;
        _next.FlatAppearance.BorderSize = 1;
        _next.FlatAppearance.MouseOverBackColor = Color.FromArgb(43, 114, 206);
        _next.FlatAppearance.MouseDownBackColor = Color.FromArgb(29, 84, 167);
        _next.Click += (_, _) =>
        {
            if (_index < _pages.Length - 1)
            {
                _index++;
                RefreshPage();
            }
            else
            {
                _completed();
                Close();
            }
        };
        Controls.Add(_next);
        UiHelp.Set(tips, _next, "Показывает следующий шаг. На последнем шаге завершает обучение.");

        _skip.Text = "Пропустить";
        _skip.Size = new Size(110, 36);
        _skip.Location = new Point(556, 360);
        _skip.FlatStyle = FlatStyle.Flat;
        _skip.ForeColor = DarkUiPalette.Text;
        _skip.BackColor = DarkUiPalette.Surface2;
        _skip.FlatAppearance.BorderColor = DarkUiPalette.Border;
        _skip.FlatAppearance.BorderSize = 1;
        _skip.FlatAppearance.MouseOverBackColor = DarkUiPalette.Hover;
        _skip.FlatAppearance.MouseDownBackColor = DarkUiPalette.Selected;
        _skip.Click += (_, _) =>
        {
            _completed();
            Close();
        };
        Controls.Add(_skip);
        UiHelp.Set(tips, _skip, "Закрывает обучение. Его можно снова открыть в разделе «Помощь».");

        DarkTitleBar.Apply(this);
        RefreshPage();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _titleFont.Dispose();
            _bodyFont.Dispose();
            _baseFont.Dispose();
        }
        base.Dispose(disposing);
    }

    private void RefreshPage()
    {
        var p = _pages[_index];
        _step.Text = $"Шаг {_index + 1} из {_pages.Length}";
        _title.Text = p.Title;
        _body.Text = p.Body;
        _body.SelectionStart = 0;
        _body.ScrollToCaret();
        _back.Enabled = _index > 0;
        _next.Text = _index == _pages.Length - 1 ? "Готово" : "Далее";
        LayoutOnboarding();
    }

    protected override void OnLoad(EventArgs e)
    {
        // WinForms scales the original dialog in physical pixels. A 720x430
        // dialog at 200% can exceed a 1366x768 laptop's working area.
        var work = Screen.FromControl(this).WorkingArea;
        var safeWidth = Math.Max(320, work.Width - LogicalToDeviceUnits(24));
        var safeHeight = Math.Max(260, work.Height - LogicalToDeviceUnits(24));
        ClientSize = new Size(Math.Min(ClientSize.Width, safeWidth),
            Math.Min(ClientSize.Height, safeHeight));
        base.OnLoad(e);
        LayoutOnboarding();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_body.Parent == this && !_body.IsDisposed)
            LayoutOnboarding();
    }

    private void LayoutOnboarding()
    {
        if (_body.Parent != this || _title.Parent != this) return;
        int Px(int logical) => Math.Max(1, LogicalToDeviceUnits(logical));
        var left = Px(34);
        var right = Px(28);
        var contentWidth = Math.Max(Px(120), ClientSize.Width - left - right);

        _step.Location = new Point(left, Px(20));
        _title.Location = new Point(left, Px(54));
        var measuredTitle = TextRenderer.MeasureText(_title.Text, _title.Font,
            new Size(contentWidth, Px(500)), TextFormatFlags.WordBreak);
        var titleHeight = Math.Clamp(measuredTitle.Height + Px(6), Px(38), Px(105));
        _title.MaximumSize = new Size(contentWidth, titleHeight);
        _title.Size = new Size(contentWidth, titleHeight);

        var buttonTop = Math.Max(Px(216), ClientSize.Height - Px(64));
        var bodyTop = Math.Max(Px(116), _title.Bottom + Px(9));
        _body.Bounds = new Rectangle(left, bodyTop, contentWidth,
            Math.Max(Px(40), buttonTop - bodyTop - Px(10)));

        var gap = Px(8);
        var controlsWidth = _back.Width + _next.Width + _skip.Width + 2 * gap;
        var controlsLeft = Math.Max(Px(16), ClientSize.Width - right - controlsWidth);
        _back.Location = new Point(controlsLeft, buttonTop);
        _next.Location = new Point(_back.Right + gap, buttonTop);
        _skip.Location = new Point(_next.Right + gap, buttonTop);
    }

    // UI-only geometry test: no modal popup and no fake clicks or engine state.
    internal bool ExerciseResponsiveLayoutForSelfTest()
    {
        var previous = ClientSize;
        try
        {
            foreach (var logical in new[] { new Size(500, 340), new Size(720, 430) })
            {
                ClientSize = new Size(LogicalToDeviceUnits(logical.Width),
                    LogicalToDeviceUnits(logical.Height));
                LayoutOnboarding();
                if (_body.Width < LogicalToDeviceUnits(250) ||
                    _body.Height < LogicalToDeviceUnits(48) ||
                    _body.Bottom > _back.Top ||
                    _back.Right >= _next.Left ||
                    _next.Right >= _skip.Left ||
                    _skip.Right > ClientSize.Width ||
                    _title.Right > ClientSize.Width)
                    return false;
            }
            return true;
        }
        finally
        {
            ClientSize = previous;
            LayoutOnboarding();
        }
    }
}
