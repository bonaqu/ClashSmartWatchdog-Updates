namespace ClashSmartWatchdog;

internal sealed class NodeDecisionForm : Form
{
    internal NodeDecisionForm(EngineSnapshot snapshot, string configuredPreset)
    {
        Text = "Почему эта нода?";
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(660, 468);
        MinimumSize = new Size(525, 359);
        ShowInTaskbar = false;
        MinimizeBox = false;
        BackColor = DarkUiPalette.Bg;
        ForeColor = DarkUiPalette.Text;
        DarkNativeTheme.Apply(this);
        DarkTitleBar.Apply(this);

        var preset = string.IsNullOrEmpty(snapshot.SelectionPreset) ? configuredPreset : snapshot.SelectionPreset;
        var current = snapshot.Nodes.FirstOrDefault(node => node.Name == snapshot.CurrentNode);
        var now = DateTime.UtcNow;
        var evidence = snapshot.ProfileSwitch is { } recent && recent.Preset == preset &&
            snapshot.ApiOnline && !snapshot.ManualNodePinned &&
            snapshot.Status is EngineStatus.Switching or EngineStatus.Cooldown or EngineStatus.Healthy &&
            now - recent.At < TimeSpan.FromMinutes(3) ? recent : null;
        var left = evidence?.From ?? current;
        var right = evidence?.To ?? snapshot.BestAlternative;
        bool fresh = evidence?.Fresh ?? false;
        var tips = UiHelp.ForDialog(this);

        var close = new DarkFlatButton
        {
            Text = "Закрыть", Anchor = AnchorStyles.Right | AnchorStyles.Top, Size = new Size(106, 32),
            DialogResult = DialogResult.Cancel, Margin = new Padding(0, 6, 0, 0)
        };
        AcceptButton = CancelButton = close;
        UiHelp.Set(tips, close, "Закрывает сравнение. Текущий маршрут остаётся выбранным.");
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2,
            Padding = new Padding(16, 12, 16, 12)
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        layout.Controls.Add(close, 0, 1);

        var viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1, Margin = Padding.Empty
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        viewport.Controls.Add(body);
        layout.Controls.Add(viewport, 0, 0);
        Controls.Add(layout);

        var signal = StatusPresentation.Describe(snapshot);
        var decision = string.IsNullOrWhiteSpace(snapshot.DecisionText) ? signal.Detail : snapshot.DecisionText;
        var status = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(12, 9, 12, 6),
            Margin = new Padding(0, 0, 0, 12), BackColor = DarkUiPalette.Surface2
        };
        AddText(status, $"Профиль «{UiText.FriendlyPreset(preset)}»", 0, 0);
        AddText(status, signal.Title, 0, 1, signal.Color);
        AddText(status, decision, 0, 2, DarkUiPalette.Muted);
        body.Controls.Add(status);
        AddText(body, evidence != null ? $"Подтверждённая смена · {evidence.At.ToLocalTime():HH:mm}" : "Сравнение нод", 0, 1);

        var metrics = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3,
            Margin = new Padding(0, 2, 0, 0), BackColor = DarkUiPalette.Surface
        };
        metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
        metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
        metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
        AddText(metrics, "Показатель", 0, 0, DarkUiPalette.Muted);
        AddText(metrics, evidence == null ? "Текущая" : "Прежняя", 1, 0, DarkUiPalette.Muted);
        AddText(metrics, evidence == null ? "Кандидат" : "Выбрана", 2, 0, evidence == null ? DarkUiPalette.Muted : signal.Color);
        AddText(metrics, "Нода", 0, 1);
        AddText(metrics, left?.Name ?? "—", 1, 1);
        AddText(metrics, right?.Name ?? "—", 2, 1);

        int row = 2;
        AddMetric("Пинг", "Latency", n => n.PingStale ? "Давно не проверялась" :
            Positive(fresh ? n.LastLatency : n.EwmaLatency, "мс"),
            fresh ? "Задержка последней проверки." : "Средняя задержка с учётом недавних проверок.");
        AddMetric("Джиттер", "Stability", n => n.TotalSuccess < 2 ? "—" : $"{n.JitterEwma:0.#} мс",
            "Показывает, насколько меняется задержка от проверки к проверке. Меньшее значение означает более ровное соединение.");
        if (preset == "Gaming")
            AddMetric("Показатель для игр", "Gaming", n => Positive(PresetNodeRanking.GamingCost(n, fresh), "мс"),
                "Пинг плюс удвоенный джиттер. При недостатке данных о джиттере используется оценка 20 мс. Меньше — лучше.");
        AddMetric("Скорость", "Speed", n => fresh ?
            (n.LastSpeedReliable || n.LastSpeedMbps <= 0 ? "" : "≈ ") + Positive(n.LastSpeedMbps, "Мбит/с") :
            Positive(n.SpeedEwmaMbps, "Мбит/с"),
            fresh ? "Скорость последнего замера." : "Сглаженная скорость по надёжным замерам. Оценки со знаком ≈ в неё не входят.", showMeasurementTime: true);
        AddMetric("Надёжность", "Stability", n => n.TotalSuccess + n.TotalFail == 0 ? "—" : n.Reliability.ToString("P1"),
            "Оценка по успешным проверкам с учётом недавней и накопленной истории.");
        AddMetric("Общая оценка", "Balanced", n => n.TotalSuccess + n.TotalFail == 0 ? "—" : n.Score.ToString("0.0"),
            "Оценка, которую Watchdog рассчитывает по настроенным весам профиля.");
        body.Controls.Add(metrics, 0, 2);
        if (right == null)
            AddText(body, "Кандидат появится, когда будут данные для сравнения.", 0, 3, DarkUiPalette.Muted);

        var coverage = snapshot.SpeedCoverage;
        if (coverage.Total > 0)
        {
            var reasons = new List<string>();
            void Excluded(int count, string reason) { if (count > 0) reasons.Add($"{reason} — {count}"); }
            Excluded(coverage.Total - coverage.Available, "недоступны или нет ответа");
            Excluded(coverage.Unmeasured, "без скорости");
            Excluded(coverage.Approximate, "только приблизительные");
            Excluded(coverage.Expired, "старые замеры");
            Excluded(coverage.Fresh - coverage.Comparable,
                coverage.HasReference ? "другой сервер или способ замера" : "нет свежего замера текущей ноды");
            Excluded(coverage.StalePing, "давний пинг");
            Excluded(coverage.Quarantined, "карантин");
            Excluded(coverage.Comparable - coverage.Eligible - coverage.StalePing - coverage.Quarantined,
                "ожидают подтверждений или возврата");
            var info = $"Скорость сейчас · доступны {coverage.Available} из {coverage.Total}\r\n" +
                $"Свежие надёжные замеры — {coverage.Fresh}, сопоставимые — {coverage.Comparable}. " +
                $"Других нод для планового сравнения — {Math.Max(0, coverage.Eligible - 1)}.";
            if (reasons.Count > 0) info += "\r\nПричины исключения · " + string.Join(", ", reasons) + ".";
            if (coverage.HasReference && current != null) info += $"\r\nОбщий источник · {current.TrustedSpeedEndpoint}";
            var coverageLabel = AddText(body, info, 0, right == null ? 4 : 3, DarkUiPalette.Muted);
            coverageLabel.MaximumSize = new Size(LogicalToDeviceUnits(560), 0);
        }
        ActiveControl = close;

        void AddMetric(string name, string metricPreset, Func<NodeStats, string> format, string explanation,
            bool showMeasurementTime = false)
        {
            Color? accent = preset == metricPreset ? DarkUiPalette.ServiceText : null;
            UiHelp.Set(tips, AddText(metrics, name, 0, row, accent), explanation);
            AddValue(left, 1);
            AddValue(right, 2);
            row++;

            void AddValue(NodeStats? node, int column)
            {
                var label = AddText(metrics, node == null ? "—" : format(node), column, row, accent);
                if (showMeasurementTime && node is { } n && label.Text != "—")
                {
                    var stamp = fresh ? n.LastSpeedMeasurementUtc : n.TrustedSpeedUtc;
                    var server = fresh ? n.LastSpeedEndpoint : n.TrustedSpeedEndpoint;
                    if (stamp != default) UiHelp.Set(tips, label, $"{server} · {stamp.ToLocalTime():dd.MM.yyyy HH:mm}");
                }
            }
        }
    }

    private static string Positive(double value, string unit) => value > 0 ? $"{value:0.#} {unit}" : "—";

    private static Label AddText(TableLayoutPanel parent, string text, int column, int row, Color? color = null)
    {
        var label = new Label
        {
            AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(9, 5, 8, 5),
            ForeColor = color ?? DarkUiPalette.Text, Text = text, UseMnemonic = false
        };
        parent.Controls.Add(label, column, row);
        return label;
    }
}
