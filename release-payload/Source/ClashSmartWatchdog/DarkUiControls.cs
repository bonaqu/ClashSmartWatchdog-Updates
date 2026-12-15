using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace ClashSmartWatchdog;

internal static class DarkUiPalette
{
    public static readonly Color Bg = Color.FromArgb(10, 16, 27);
    public static readonly Color Surface = Color.FromArgb(14, 22, 36);
    public static readonly Color Surface2 = Color.FromArgb(18, 30, 49);
    public static readonly Color Hover = Color.FromArgb(22, 45, 82);
    public static readonly Color Selected = Color.FromArgb(31, 93, 190);
    public static readonly Color Border = Color.FromArgb(35, 56, 85);
    public static readonly Color Text = Color.FromArgb(235, 239, 245);
    public static readonly Color Muted = Color.FromArgb(169, 186, 210);
    internal static readonly Color ServiceSurface = Color.FromArgb(17, 46, 53);
    internal static readonly Color ServiceHover = Color.FromArgb(22, 65, 72);
    internal static readonly Color ServiceBorder = Color.FromArgb(48, 107, 113);
    internal static readonly Color ServiceText = Color.FromArgb(171, 233, 226);
}

internal static class UiCorners
{
    private static GraphicsPath Shape(RectangleF bounds, float radius)
    {
        var diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        var path = new GraphicsPath();
        if (diameter <= 1) { path.AddRectangle(bounds); return path; }
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    internal static void Draw(Graphics graphics, Rectangle bounds, int radius, Color fill, Color border = default, float stroke = 1)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        using var outer = Shape(bounds, radius);
        var smoothing = graphics.SmoothingMode;
        var pixelOffset = graphics.PixelOffsetMode;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.PixelOffsetMode = PixelOffsetMode.Half;
        if (border.IsEmpty)
        {
            if (!fill.IsEmpty)
            {
                using var brush = new SolidBrush(fill);
                graphics.FillPath(brush, outer);
            }
        }
        else
        {
            using var outline = new SolidBrush(border);
            var innerBounds = RectangleF.Inflate(bounds, -stroke, -stroke);
            if (innerBounds.Width > 0 && innerBounds.Height > 0)
            {
                using var inner = Shape(innerBounds, Math.Max(0, radius - stroke));
                if (fill.IsEmpty)
                {
                    outer.FillMode = FillMode.Alternate;
                    outer.AddPath(inner, false);
                    graphics.FillPath(outline, outer);
                }
                else
                {
                    graphics.FillPath(outline, outer);
                    using var brush = new SolidBrush(fill);
                    graphics.FillPath(brush, inner);
                }
            }
            else graphics.FillPath(outline, outer);
        }
        graphics.PixelOffsetMode = pixelOffset;
        graphics.SmoothingMode = smoothing;
    }

    internal static void PaintSurface(Graphics graphics, Control control, int radius, Color border = default)
    {
        using var outside = new SolidBrush(control.Parent?.BackColor ?? DarkUiPalette.Bg);
        graphics.FillRectangle(outside, control.ClientRectangle);
        Draw(graphics, control.ClientRectangle, control.LogicalToDeviceUnits(radius), control.BackColor, border);
    }

    // SetWindowRgn uses window coordinates, including any native border.
    internal static void Clip(Control control, int radius)
    {
        var previousSize = Size.Empty;
        var previousDpi = 0;
        void Refresh()
        {
            if (control.IsDisposed || control.Width < 2 || control.Height < 2 ||
                (control.Size == previousSize && control.DeviceDpi == previousDpi)) return;
            previousSize = control.Size;
            previousDpi = control.DeviceDpi;
            using var path = Shape(new Rectangle(Point.Empty, previousSize), radius * (previousDpi / 96f));
            control.Region = new Region(path);
        }
        control.SizeChanged += (_, _) => Refresh();
        control.HandleCreated += (_, _) => Refresh();
        control.DpiChangedAfterParent += (_, _) => Refresh();
        Refresh();
    }

    internal static bool ClipPopup(IntPtr window, int radius)
    {
        if (window == IntPtr.Zero || !GetWindowRect(window, out var bounds)) return false;
        int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
        if (width < 2 || height < 2) return false;
        int diameter = Math.Min(radius * 2, Math.Min(width, height));
        var region = CreateRoundRectRgn(0, 0, width, height, diameter, diameter);
        if (region == IntPtr.Zero) return false;
        if (SetWindowRgn(window, region, true) != 0) return true;
        DeleteObject(region);
        return false;
    }

    internal static bool HasClippedPopupCornersForSelfTest(IntPtr window)
    {
        if (window == IntPtr.Zero) return false;
        var region = CreateRoundRectRgn(0, 0, 1, 1, 1, 1);
        if (region == IntPtr.Zero) return false;
        try { return GetWindowRgn(window, region) > 1 && !PtInRegion(region, 0, 0) && PtInRegion(region, 12, 12); }
        finally { DeleteObject(region); }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeRect { internal int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect bounds);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr window, IntPtr region, bool redraw);

    [DllImport("user32.dll")]
    private static extern int GetWindowRgn(IntPtr window, IntPtr region);

    [DllImport("gdi32.dll")]
    private static extern bool PtInRegion(IntPtr region, int x, int y);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);
}

internal static class DarkComboPopup
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ComboBoxInfo
    {
        internal int Size;
        internal UiCorners.NativeRect Item, Button;
        internal uint ButtonState;
        internal IntPtr Combo, Edit, List;
    }

    [DllImport("user32.dll")]
    private static extern bool GetComboBoxInfo(IntPtr window, ref ComboBoxInfo info);

    internal static IntPtr ListHandle(ComboBox combo)
    {
        var info = new ComboBoxInfo { Size = Marshal.SizeOf<ComboBoxInfo>() };
        return combo.IsHandleCreated && GetComboBoxInfo(combo.Handle, ref info) ? info.List : IntPtr.Zero;
    }

    internal static void RoundAfterOpening(ComboBox combo)
    {
        if (!combo.IsHandleCreated || combo.IsDisposed || SystemInformation.HighContrast) return;
        // The native list gets its final dimensions after CBN_DROPDOWN.
        combo.BeginInvoke((Action)(() => RoundOpenList(combo)));
    }

    internal static void RoundOpenList(ComboBox combo)
    {
        if (!combo.IsDisposed && combo.IsHandleCreated && combo.DroppedDown)
            UiCorners.ClipPopup(ListHandle(combo), combo.LogicalToDeviceUnits(5));
    }
}

internal static class DarkNativeTheme
{
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SetWindowTheme(IntPtr hWnd, string? pszSubAppName, string? pszSubIdList);

    public static void Apply(Control control)
    {
        void ApplyNow()
        {
            try
            {
                if (control.IsHandleCreated)
                    SetWindowTheme(control.Handle, "DarkMode_Explorer", null);
            }
            catch { }
        }

        if (control.IsHandleCreated) ApplyNow();
        else control.HandleCreated += (_, _) => ApplyNow();
    }
}

// Use the same immersive dark window chrome for modal dialogs and onboarding
// as for the main form. On Windows versions without the DWM attribute,
// fall back to the operating system's native frame without crashing.
internal static class DarkTitleBar
{
    private static readonly Lazy<Icon?> AppIcon = new(() => Icon.ExtractAssociatedIcon(Application.ExecutablePath));

    public static void Apply(Form form)
    {
        if (AppIcon.Value is { } icon) form.Icon = icon;
        form.HandleCreated += (_, _) => ApplyCaption(form);
        if (form.IsHandleCreated) ApplyCaption(form);
    }

    internal static void ApplyCaption(Form form)
    {
        if (!form.IsHandleCreated || form.IsDisposed || SystemInformation.HighContrast) return;
        var enabled = 1;
        if (DwmApi.DwmSetWindowAttribute(form.Handle, 20, ref enabled, sizeof(int)) != 0)
            DwmApi.DwmSetWindowAttribute(form.Handle, 19, ref enabled, sizeof(int));
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        // Windows retains the resize frame, caption buttons and system menu.
        var round = 2;
        var caption = ColorTranslator.ToWin32(DarkUiPalette.Surface2);
        var text = ColorTranslator.ToWin32(DarkUiPalette.Text);
        var border = ColorTranslator.ToWin32(DarkUiPalette.Border);
        DwmApi.DwmSetWindowAttribute(form.Handle, 33, ref round, sizeof(int));
        DwmApi.DwmSetWindowAttribute(form.Handle, 35, ref caption, sizeof(int));
        DwmApi.DwmSetWindowAttribute(form.Handle, 36, ref text, sizeof(int));
        DwmApi.DwmSetWindowAttribute(form.Handle, 34, ref border, sizeof(int));
    }
}

internal sealed class DarkMenuColorTable : ProfessionalColorTable
{
    public override Color ToolStripDropDownBackground => DarkUiPalette.Surface2;
    public override Color ImageMarginGradientBegin => DarkUiPalette.Surface2;
    public override Color ImageMarginGradientMiddle => DarkUiPalette.Surface2;
    public override Color ImageMarginGradientEnd => DarkUiPalette.Surface2;
    public override Color MenuBorder => DarkUiPalette.Border;
    public override Color MenuItemBorder => DarkUiPalette.Selected;
    public override Color MenuItemSelected => DarkUiPalette.Selected;
    public override Color MenuItemSelectedGradientBegin => DarkUiPalette.Selected;
    public override Color MenuItemSelectedGradientEnd => DarkUiPalette.Selected;
    public override Color MenuItemPressedGradientBegin => DarkUiPalette.Hover;
    public override Color MenuItemPressedGradientMiddle => DarkUiPalette.Hover;
    public override Color MenuItemPressedGradientEnd => DarkUiPalette.Hover;
    public override Color SeparatorDark => DarkUiPalette.Border;
    public override Color SeparatorLight => DarkUiPalette.Border;
    public override Color CheckBackground => DarkUiPalette.Selected;
    public override Color CheckSelectedBackground => DarkUiPalette.Selected;
    public override Color CheckPressedBackground => DarkUiPalette.Selected;
}

internal sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
{
    public static readonly DarkMenuRenderer Instance = new();

    private DarkMenuRenderer() : base(new DarkMenuColorTable())
    {
        RoundedEdges = false;
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = (e.Item?.Enabled ?? true) ? DarkUiPalette.Text : DarkUiPalette.Muted;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        var enabled = e.Item?.Enabled ?? true;
        e.ArrowColor = enabled ? DarkUiPalette.Text : DarkUiPalette.Muted;
        base.OnRenderArrow(e);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        UiCorners.Draw(e.Graphics, e.ToolStrip.ClientRectangle, (int)(7 * e.ToolStrip.DeviceDpi / 96f), Color.Empty, DarkUiPalette.Border);
    }
}

internal static class DarkMenu
{
    public static void Apply(ContextMenuStrip menu)
    {
        menu.RenderMode = ToolStripRenderMode.Professional;
        menu.Renderer = DarkMenuRenderer.Instance;
        menu.BackColor = DarkUiPalette.Surface2;
        menu.ForeColor = DarkUiPalette.Text;
        menu.ShowImageMargin = false;
        menu.ShowCheckMargin = true;
        menu.Padding = new Padding(2);
        menu.Font = SystemFonts.MessageBoxFont;
        UiCorners.Clip(menu, 7);
        // ToolStrip's native tooltip can reappear immediately when moving
        // between items. Use one delayed tooltip for this menu and its children.
        var hoverTips = new DelayedMenuTips(menu);

        void Style(ToolStripItemCollection items)
        {
            foreach (ToolStripItem item in items)
            {
                item.BackColor = DarkUiPalette.Surface2;
                item.ForeColor = item.Enabled ? DarkUiPalette.Text : DarkUiPalette.Muted;
                if (item is ToolStripMenuItem mi)
                {
                    mi.Padding = new Padding(6, 3, 6, 3);
                    Style(mi.DropDownItems);
                }
            }
        }

        menu.Opening += (_, _) => { Style(menu.Items); hoverTips.Bind(menu); };
        Style(menu.Items);
    }
}

internal sealed class DelayedMenuTips : IDisposable
{
    private readonly ToolTip _tip = new() { OwnerDraw = true, ShowAlways = false };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 750 };
    private readonly HashSet<ToolStrip> _bound = new();
    private ToolStrip? _owner;
    private ToolStripItem? _item;
    private string _text = "";
    private bool _shown, _disposed;

    internal DelayedMenuTips(ContextMenuStrip root)
    {
        _tip.Popup += (_, e) =>
        {
            var size = TextRenderer.MeasureText(_text, SystemFonts.MessageBoxFont, new Size(480, 1000), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            e.ToolTipSize = new Size(Math.Clamp(size.Width + 16, 120, 500), Math.Max(30, size.Height + 10));
        };
        _tip.Draw += (_, e) =>
        {
            e.Graphics.Clear(DarkUiPalette.Bg);
            UiCorners.Draw(e.Graphics, e.Bounds, 6, Color.FromArgb(31, 36, 45), Color.FromArgb(70, 81, 99));
            TextRenderer.DrawText(e.Graphics, e.ToolTipText, SystemFonts.MessageBoxFont, Rectangle.Inflate(e.Bounds, -7, -4),
                Color.FromArgb(238, 241, 246), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            if (_owner is not { IsDisposed: false, Visible: true, IsHandleCreated: true } owner || _item is null) return;
            var pt = owner.PointToClient(Cursor.Position);
            if (!ReferenceEquals(owner.GetItemAt(pt), _item)) { Cancel(); return; }
            try { _tip.Show(_text, owner, pt.X + 12, pt.Y + 18, 12000); _shown = true; } catch (InvalidOperationException) { Cancel(); }
        };
        root.Closed += (_, _) => Cancel();
        root.Disposed += (_, _) => Dispose();
    }

    internal void Bind(ToolStrip strip)
    {
        strip.ShowItemToolTips = false;
        if (_bound.Add(strip))
        {
            strip.MouseMove += (_, e) => Hover(strip, strip.GetItemAt(e.Location));
            strip.MouseLeave += (_, _) => { if (ReferenceEquals(_owner, strip)) Cancel(); };
            strip.VisibleChanged += (_, _) => { if (!strip.Visible && ReferenceEquals(_owner, strip)) Cancel(); };
        }
        foreach (ToolStripItem item in strip.Items)
            if (item is ToolStripMenuItem { HasDropDownItems: true } submenu) Bind(submenu.DropDown);
    }

    private void Hover(ToolStrip owner, ToolStripItem? item)
    {
        if (ReferenceEquals(_owner, owner) && ReferenceEquals(_item, item)) return;
        Cancel();
        if (item is null || string.IsNullOrWhiteSpace(item.ToolTipText) ||
            string.Equals(item.ToolTipText.Trim(), item.Text?.Trim(), StringComparison.Ordinal)) return;
        _owner = owner; _item = item; _text = item.ToolTipText; _timer.Start();
    }

    private void Cancel()
    {
        if (_disposed) return;
        _timer.Stop();
        if (_shown && _owner is { IsDisposed: false, IsHandleCreated: true } owner)
            try { _tip.Hide(owner); } catch (InvalidOperationException) { }
        _shown = false; _owner = null; _item = null; _text = "";
    }

    internal static bool RunSelfTest()
    {
        using var root = new ContextMenuStrip();
        var first = new ToolStripMenuItem("Первый") { ToolTipText = "Описание первого действия." };
        var second = new ToolStripMenuItem("Второй") { ToolTipText = "Описание второго действия." };
        root.Items.Add(first); root.Items.Add(second);
        using var tips = new DelayedMenuTips(root);
        tips.Bind(root); tips.Hover(root, first);
        var armed = tips._timer.Enabled && tips._timer.Interval == 750 && !root.ShowItemToolTips;
        tips.Hover(root, second);
        var changed = tips._timer.Enabled && ReferenceEquals(tips._item, second) && !tips._shown;
        tips.Cancel();
        return armed && changed && !tips._timer.Enabled && tips._owner == null;
    }

    public void Dispose() { if (_disposed) return; Cancel(); _disposed = true; _timer.Dispose(); _tip.Dispose(); _bound.Clear(); }
}

// Owner-painted WinForms Button keeps the normal Button accessibility, keyboard
// shortcuts and PerformClick handlers, while preventing the .NET 10 native dark
// renderer from replacing Watchdog's subtle blue border with a silver outline.
// Do not replace these controls with Panel: UIA and keyboard navigation depend on
// them remaining actual Button instances.
internal class DarkFlatButton : Button
{
    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool IsCurrentPage { get; set; }
    protected bool _hovered;
    protected bool _pressed;
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal string NavigationGlyph { get; set; } = "";

    public DarkFlatButton()
    {
        FlatStyle = FlatStyle.Flat;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var appearance = FlatAppearance;
        var fill = !Enabled ? DarkUiPalette.Surface2 :
            _pressed && appearance.MouseDownBackColor != Color.Empty ? appearance.MouseDownBackColor :
            _hovered && appearance.MouseOverBackColor != Color.Empty ? appearance.MouseOverBackColor :
            BackColor;
        e.Graphics.Clear(Parent?.BackColor ?? DarkUiPalette.Bg);
        var border = appearance.BorderSize == 0 ? Color.Empty :
            appearance.BorderColor.IsEmpty ? DarkUiPalette.Border : appearance.BorderColor;
        UiCorners.Draw(e.Graphics, ClientRectangle, LogicalToDeviceUnits(6), fill, border, appearance.BorderSize);

        var available = new Rectangle(
            Padding.Left + 5, Padding.Top + 2,
            Math.Max(1, Width - Padding.Horizontal - 10),
            Math.Max(1, Height - Padding.Vertical - 4));
        if (NavigationGlyph.Length > 0)
        {
            if (IsCurrentPage)
            {
                using var marker = new SolidBrush(Color.FromArgb(166, 216, 255));
                int inset = LogicalToDeviceUnits(5);
                e.Graphics.FillRectangle(marker, LogicalToDeviceUnits(2), inset, LogicalToDeviceUnits(3), Math.Max(1, Height - 2 * inset));
            }
            var glyph = new Rectangle(LogicalToDeviceUnits(10), 0, LogicalToDeviceUnits(22), ClientSize.Height);
            TextRenderer.DrawText(e.Graphics, NavigationGlyph, Font, glyph, Enabled ? ForeColor : DarkUiPalette.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            available.X = LogicalToDeviceUnits(42);
            available.Width = Math.Max(1, ClientSize.Width - available.X - LogicalToDeviceUnits(8));
        }
        var align = TextAlign switch
        {
            ContentAlignment.TopLeft or ContentAlignment.MiddleLeft or ContentAlignment.BottomLeft => TextFormatFlags.Left,
            ContentAlignment.TopRight or ContentAlignment.MiddleRight or ContentAlignment.BottomRight => TextFormatFlags.Right,
            _ => TextFormatFlags.HorizontalCenter
        };
        var vertical = TextAlign switch
        {
            ContentAlignment.TopLeft or ContentAlignment.TopCenter or ContentAlignment.TopRight => TextFormatFlags.Top,
            ContentAlignment.BottomLeft or ContentAlignment.BottomCenter or ContentAlignment.BottomRight => TextFormatFlags.Bottom,
            _ => TextFormatFlags.VerticalCenter
        };
        TextRenderer.DrawText(e.Graphics, Text, Font, available,
            Enabled ? ForeColor : DarkUiPalette.Muted,
            align | vertical | TextFormatFlags.SingleLine |
            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        if (Enabled && Focused && ShowFocusCues && Width > 10 && Height > 10)
            ControlPaint.DrawFocusRectangle(e.Graphics,
                Rectangle.Inflate(ClientRectangle, -4, -4), Color.White, fill);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hovered = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hovered = false;
        _pressed = false;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        _pressed = e.Button == MouseButtons.Left;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _pressed = false;
        Invalidate();
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Invalidate();
    }
}

internal sealed class DarkCheckBox : CheckBox
{
    internal DarkCheckBox()
    {
        FlatStyle = FlatStyle.Flat;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var background = Parent?.BackColor ?? DarkUiPalette.Bg;
        if (Appearance == Appearance.Button)
        {
            UiCorners.PaintSurface(e.Graphics, this, 6, Checked ? Color.FromArgb(61, 102, 157) : DarkUiPalette.Border);
            TextRenderer.DrawText(e.Graphics, Text, Font, Rectangle.Inflate(ClientRectangle, -4, 0),
                Enabled ? ForeColor : DarkUiPalette.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if (Enabled && Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -4, -4), ForeColor, BackColor);
            return;
        }
        e.Graphics.Clear(background);
        int side = LogicalToDeviceUnits(13);
        var box = new Rectangle(LogicalToDeviceUnits(1), (Height - side) / 2, side, side);
        var color = Enabled ? ForeColor : DarkUiPalette.Muted;
        bool selected = CheckState != CheckState.Unchecked;
        var fill = selected && Enabled ? DarkUiPalette.Selected : DarkUiPalette.Surface2;
        UiCorners.Draw(e.Graphics, box, LogicalToDeviceUnits(3), fill,
            Enabled ? Color.FromArgb(112, 145, 184) : Color.FromArgb(93, 117, 148));

        if (selected)
        {
            using var mark = new Pen(color, Math.Max(1f, LogicalToDeviceUnits(2) * .8f));
            var smoothing = e.Graphics.SmoothingMode;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int left = box.Left + LogicalToDeviceUnits(3);
            int right = box.Right - LogicalToDeviceUnits(3);
            int middle = box.Top + side / 2;
            if (CheckState == CheckState.Indeterminate)
                e.Graphics.DrawLine(mark, left, middle, right, middle);
            else
                e.Graphics.DrawLines(mark, [new Point(left, middle), new Point(left + LogicalToDeviceUnits(2), middle + LogicalToDeviceUnits(2)),
                    new Point(right, middle - LogicalToDeviceUnits(2))]);
            e.Graphics.SmoothingMode = smoothing;
        }

        int textLeft = box.Right + LogicalToDeviceUnits(6);
        if (Width <= textLeft) return;
        var label = new Rectangle(textLeft, 0, Width - textLeft, Height);
        var flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
        if (AutoEllipsis) flags |= TextFormatFlags.EndEllipsis;
        if (!UseMnemonic) flags |= TextFormatFlags.NoPrefix;
        else if (!ShowKeyboardCues) flags |= TextFormatFlags.HidePrefix;
        TextRenderer.DrawText(e.Graphics, Text, Font, label, color, flags);
        if (Enabled && Focused && ShowFocusCues)
        {
            int width = TextRenderer.MeasureText(e.Graphics, Text, Font, label.Size, flags).Width;
            var focus = Rectangle.Inflate(label, 0, -LogicalToDeviceUnits(3));
            focus.Width = Math.Min(label.Width, width + LogicalToDeviceUnits(2));
            ControlPaint.DrawFocusRectangle(e.Graphics, focus, color, background);
        }
    }
}

internal sealed class DarkOptionComboBox : ComboBox
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal string EmptyText { get; set; } = "";
    internal DarkOptionComboBox()
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        DrawMode = DrawMode.OwnerDrawFixed;
        FlatStyle = FlatStyle.Flat;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var border = Focused && ShowFocusCues ? Color.FromArgb(73, 118, 168) : DarkUiPalette.Border;
        UiCorners.PaintSurface(e.Graphics, this, 6, border);
        var left = LogicalToDeviceUnits(9);
        var arrowWidth = LogicalToDeviceUnits(30);
        var textBounds = new Rectangle(left, 0, Math.Max(0, ClientSize.Width - arrowWidth - left), ClientSize.Height);
        if (textBounds.Width > 0)
            TextRenderer.DrawText(e.Graphics, SelectedIndex < 0 ? EmptyText : GetItemText(SelectedItem), Font, textBounds,
                Enabled ? ForeColor : DarkUiPalette.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        var cx = ClientSize.Width - arrowWidth / 2;
        var cy = ClientSize.Height / 2;
        var w = LogicalToDeviceUnits(4);
        var h = LogicalToDeviceUnits(2);
        if (cx > w && cy > h)
        {
            using var stroke = new Pen(Enabled ? DarkUiPalette.Text : DarkUiPalette.Muted)
            { LineJoin = LineJoin.Round };
            e.Graphics.DrawLines(stroke, [new Point(cx - w, cy - h), new Point(cx, cy + h), new Point(cx + w, cy - h)]);
        }
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index >= 0 && e.Index < Items.Count)
        {
            var selected = (e.State & DrawItemState.Selected) != 0;
            using var fill = new SolidBrush(selected ? DarkUiPalette.Selected : BackColor);
            e.Graphics.FillRectangle(fill, e.Bounds);
            TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font, Rectangle.Inflate(e.Bounds, -6, 0),
                Enabled ? ForeColor : DarkUiPalette.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if ((e.State & DrawItemState.Focus) != 0) e.DrawFocusRectangle();
        }
        base.OnDrawItem(e);
    }

    protected override void OnSelectedIndexChanged(EventArgs e) { base.OnSelectedIndexChanged(e); Invalidate(); }
    protected override void OnDropDown(EventArgs e) { base.OnDropDown(e); DarkComboPopup.RoundAfterOpening(this); }
    protected override void OnDropDownClosed(EventArgs e) { base.OnDropDownClosed(e); Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
}

internal sealed class DarkTabHost : UserControl
{
    private readonly FlowLayoutPanel _strip;
    private readonly Panel _content;
    private readonly Panel _toolbarHost;
    private readonly List<(Button Button, Control Page)> _tabs = new();
    private int _selectedIndex = -1;

    public DarkTabHost()
    {
        Dock = DockStyle.Fill;
        BackColor = DarkUiPalette.Bg;
        Padding = new Padding(0);

        var stripFrame = new SurfaceCardPanel
        {
            Dock = DockStyle.Top, Height = 44, BackColor = DarkUiPalette.Surface,
            Padding = new Padding(3), Margin = Padding.Empty
        };
        _strip = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoScroll = false,
            BackColor = DarkUiPalette.Surface,
            Padding = new Padding(5, 3, 5, 3),
            Margin = new Padding(0)
        };

        _content = new BufferedUiPanel
        {
            Dock = DockStyle.Fill,
            BackColor = DarkUiPalette.Bg,
            Padding = new Padding(0),
            Margin = new Padding(0)
        };

        // Optional shared toolbar lives BELOW tabs and ABOVE active page.
        // Only Settings uses it; other tab hosts remain unchanged.
        _toolbarHost = new Panel
        {
            Dock = DockStyle.Top, Height = 0, Visible = false,
            BackColor = DarkUiPalette.Surface, Margin = new Padding(0)
        };
        Controls.Add(_content);
        Controls.Add(_toolbarHost);
        stripFrame.Controls.Add(_strip);
        Controls.Add(stripFrame);
    }

    public void SetToolbar(Control toolbar, int logicalHeight)
    {
        if (toolbar is null) throw new ArgumentNullException(nameof(toolbar));
        if (_toolbarHost.HasChildren)
            throw new InvalidOperationException("The tab host toolbar is already configured.");
        toolbar.Dock = DockStyle.Fill;
        toolbar.Margin = new Padding(0);
        _toolbarHost.Height = Math.Max(1, logicalHeight);
        _toolbarHost.Controls.Add(toolbar);
        _toolbarHost.Visible = true;
        PerformLayout();
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int TabCount => _tabs.Count;
    internal IEnumerable<Button> TabButtons => _tabs.Select(tab => tab.Button);

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int SelectedIndex => _selectedIndex;

    public event EventHandler? SelectionChanged;
    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Func<int, bool>? CanSelectTab { get; set; }

    public void AddTab(string title, Control page)
    {
        page.Dock = DockStyle.Fill;
        page.Visible = false;
        page.Margin = new Padding(0);
        _content.Controls.Add(page);

        var index = _tabs.Count;
        var button = new DarkFlatButton
        {
            Text = title,
            AccessibleDescription = title switch
            {
                "Прокси Smart-группы" => "Показывает ноды выбранного Smart-маршрута и их состояние; здесь можно выбрать ноду для проверки задержки.",
                "Проверка системы" => "Показывает результаты проверки компонентов Watchdog и Mihomo с рекомендациями при ошибках.",
                "Быстрые настройки" => "Открывает основные параметры; значения списка можно изменить одним кликом.",
                "Все настройки" => "Открывает полный список параметров Watchdog с поиском и фильтром.",
                "Задержка" => "Показывает график задержки выбранной ноды за выбранный период.",
                "Скорость" => "Показывает историю измеренной скорости выбранной ноды.",
                "Оценка" => "Показывает историю сводной оценки качества выбранной ноды.",
                "Доступ к сервисам" => "Показывает, открываются ли Gemini, Copilot, YouTube и Discord через текущее подключение.",
                DnsCenterForm.DnsChoiceTitle => "Сравните ответы DNS и выберите сервер для доменных правил Clash Verge.",
                "Подробности" => "Показывает ответы выбранного DNS и причины ошибок.",
                _ => ""
            },
            AutoSize = false,
            Size = new Size(Math.Max(88, TextRenderer.MeasureText(title, Font).Width + 28), 30),
            MinimumSize = new Size(88, 30),
            FlatStyle = FlatStyle.Flat,
            BackColor = DarkUiPalette.Surface2,
            ForeColor = Color.FromArgb(215, 220, 229),
            Margin = new Padding(0, 0, 8, 0),
            Padding = new Padding(10, 0, 10, 0),
            TabStop = true
        };
        button.FlatAppearance.BorderColor = DarkUiPalette.Border;
        button.FlatAppearance.BorderSize = 1;
        button.FlatAppearance.MouseOverBackColor = DarkUiPalette.Hover;
        button.FlatAppearance.MouseDownBackColor = DarkUiPalette.Selected;
        button.Click += (_, _) => SelectTab(index);
        button.FontChanged += (_, _) => FitTabCaption(button);
        FitTabCaption(button);
        _strip.Controls.Add(button);
        _tabs.Add((button, page));

        if (_selectedIndex < 0)
            SelectTab(0);
    }

    private static void FitTabCaption(Button button)
    {
        // The host receives the form's inherited font after AddTab. Measuring
        // only at construction truncates longer Russian captions on screen.
        button.Width = Math.Max(button.LogicalToDeviceUnits(88),
            TextRenderer.MeasureText(button.Text, button.Font).Width + button.Padding.Horizontal + button.LogicalToDeviceUnits(16));
    }

    public void SelectTab(int index)
    {
        if (index < 0 || index >= _tabs.Count || index == _selectedIndex || CanSelectTab?.Invoke(index) == false) return;
        var previous = _selectedIndex;
        _selectedIndex = index;
        using var paint = PagePaintBatch.Begin(_content);
        _content.SuspendLayout();
        try
        {
            var (button, page) = _tabs[index];
            page.Visible = true;
            page.BringToFront();
            button.BackColor = DarkUiPalette.Selected;
            button.ForeColor = Color.White;
            if (previous >= 0)
            {
                var old = _tabs[previous];
                old.Page.Visible = false;
                old.Button.BackColor = DarkUiPalette.Surface2;
                old.Button.ForeColor = Color.FromArgb(215, 220, 229);
            }
        }
        finally { _content.ResumeLayout(true); }
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }
}

// Batch native child paints only during the synchronous page swap. Hidden
// containers must never receive WM_SETREDRAW(TRUE), which can make them visible.
internal readonly struct PagePaintBatch : IDisposable
{
    private readonly Control? _host;
    private readonly IntPtr _handle;
    private PagePaintBatch(Control host)
    {
        _host = host;
        _handle = host.Handle;
        SendMessageW(_handle, 0x000B, IntPtr.Zero, IntPtr.Zero);
    }
    internal static PagePaintBatch Begin(Control host) =>
        host.IsHandleCreated && host.Visible && IsWindowVisible(host.Handle) ? new(host) : default;
    public void Dispose()
    {
        if (_host is not { IsHandleCreated: true } || _host.Handle != _handle) return;
        SendMessageW(_handle, 0x000B, new IntPtr(1), IntPtr.Zero);
        _host.Invalidate(true);
    }
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern IntPtr SendMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
}

internal sealed class DarkVScrollBar : Control
{
    private int _maximum;
    private int _largeChange = 1;
    private int _value;
    private bool _dragging;
    private int _dragOffset;

    public event EventHandler? ValueChanged;

    public DarkVScrollBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        Width = 12;
        MinimumSize = new Size(12, 24);
        BackColor = DarkUiPalette.Surface;
        Cursor = Cursors.Hand;
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Value
    {
        get => _value;
        set
        {
            var clamped = Math.Clamp(value, 0, Math.Max(0, _maximum));
            if (_value == clamped) return;
            _value = clamped;
            Invalidate();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void SetMetrics(int maximum, int largeChange, int value)
    {
        _maximum = Math.Max(0, maximum);
        _largeChange = Math.Max(1, largeChange);
        _value = Math.Clamp(value, 0, _maximum);
        Visible = _maximum > 0;
        Invalidate();
    }

    private Rectangle ThumbRectangle()
    {
        var track = ClientRectangle;
        if (track.Height <= 0) return Rectangle.Empty;
        var total = _maximum + _largeChange;
        var thumbHeight = total <= 0 ? track.Height : Math.Max(LogicalToDeviceUnits(28),
            (int)Math.Round(track.Height * (_largeChange / (double)total)));
        thumbHeight = Math.Min(track.Height, thumbHeight);
        var travel = Math.Max(0, track.Height - thumbHeight);
        var y = _maximum <= 0 ? 0 : (int)Math.Round(travel * (_value / (double)_maximum));
        var inset = LogicalToDeviceUnits(2);
        return new Rectangle(inset, y + inset,
            Math.Max(1, Width - inset * 2),
            Math.Max(1, thumbHeight - inset * 2));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(DarkUiPalette.Surface);
        var thumb = ThumbRectangle();
        if (!thumb.IsEmpty)
        {
            using var b = new SolidBrush(_dragging ? Color.FromArgb(105, 125, 158) : Color.FromArgb(78, 91, 112));
            e.Graphics.FillRectangle(b, thumb);
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        var thumb = ThumbRectangle();
        if (thumb.Contains(e.Location))
        {
            _dragging = true;
            _dragOffset = e.Y - thumb.Top;
            Capture = true;
        }
        else
        {
            Value += e.Y < thumb.Top ? -_largeChange : _largeChange;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging || _maximum <= 0) return;
        var thumb = ThumbRectangle();
        var thumbHeight = Math.Max(8, thumb.Height);
        var travel = Math.Max(1, Height - thumbHeight);
        var top = Math.Clamp(e.Y - _dragOffset, 0, travel);
        Value = (int)Math.Round(_maximum * (top / (double)travel));
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _dragging = false;
        Capture = false;
        Invalidate();
    }
}

// Owner-draw only the manual node action buttons. FlatStyle.Flat renders disabled
// button captions almost black on Windows dark backgrounds, even with ForeColor set.
internal sealed class DarkNodeActionButton : Button
{
    private bool _hot;
    private bool _pressed;

    public DarkNodeActionButton()
    {
        FlatStyle = FlatStyle.Flat;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer, true);
        FlatAppearance.BorderSize = 0;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var fill = !Enabled ? Color.FromArgb(25, 38, 56) :
            _pressed ? Color.FromArgb(32, 88, 170) :
            _hot ? Color.FromArgb(39, 96, 176) : BackColor;
        using var brush = new SolidBrush(fill);
        e.Graphics.FillRectangle(brush, ClientRectangle);
        using var pen = new Pen(Enabled ? Color.FromArgb(77, 126, 187) :
            Color.FromArgb(49, 68, 92));
        if (Width > 1 && Height > 1)
            e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);

        var color = Enabled ? Color.White : Color.FromArgb(163, 179, 202);
        TextRenderer.DrawText(e.Graphics, Text, Font,
            Rectangle.Inflate(ClientRectangle, -7, -3), color,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        if (Focused && Enabled && ShowFocusCues && Width > 10 && Height > 10)
            ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -5, -5),
                Color.White, fill);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Invalidate();
    }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hot = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hot = false; _pressed = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _pressed = e.Button == MouseButtons.Left; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _pressed = false; Invalidate(); }
}

internal sealed class DarkGridHost : UserControl
{
    private readonly DataGridView _grid;
    private readonly DarkVScrollBar _bar = new();
    private bool _syncing;
    private bool _metricsQueued;
    private bool _updatingMetrics;

    // Custom dark scrollbars cannot keep their original 12-physical-pixel
    // hit target after a monitor DPI switch; keep it 12 logical pixels.
    private int BarWidth => LogicalToDeviceUnits(12);

    public DarkGridHost(DataGridView grid)
    {
        _grid = grid;
        Dock = DockStyle.Fill;
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = grid.BackgroundColor;
        Padding = new Padding(0);
        Margin = new Padding(0);

        _grid.ScrollBars = ScrollBars.None;
        _grid.Dock = DockStyle.None;
        Controls.Add(_grid);
        Controls.Add(_bar);

        _bar.ValueChanged += (_, _) => ScrollGridTo(_bar.Value);
        _grid.Scroll += (_, _) => QueueMetrics();
        _grid.RowsAdded += (_, _) => QueueMetrics();
        _grid.RowsRemoved += (_, _) => QueueMetrics();
        _grid.Resize += (_, _) => QueueMetrics();
        _grid.MouseWheel += (_, e) =>
        {
            if (_grid.Rows.Count == 0) return;
            if (e is HandledMouseEventArgs handled) handled.Handled = true;
            var lines = SystemInformation.MouseWheelScrollLines;
            if (lines < 0)
            {
                try { lines = Math.Max(1, _grid.DisplayedRowCount(false)); }
                catch { lines = 1; }
            }
            else lines = Math.Max(1, lines);
            var delta = e.Delta > 0 ? -lines : lines;
            ScrollGridTo(CurrentFirstRow() + delta);
        };
        _grid.KeyUp += (_, _) => QueueMetrics();
        VisibleChanged += (_, _) => QueueMetrics();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_updatingMetrics) return;
        LayoutGrid();
        QueueMetrics();
    }

    protected override void OnPaintBackground(PaintEventArgs e) =>
        UiCorners.PaintSurface(e.Graphics, this, 8, DarkUiPalette.Border);

    private void LayoutGrid()
    {
        var edge = LogicalToDeviceUnits(4);
        var width = Math.Max(0, ClientSize.Width - edge * 2);
        var height = Math.Max(0, ClientSize.Height - edge * 2);
        var barWidth = Math.Min(width, BarWidth);
        var gridBounds = new Rectangle(edge, edge, width - (_bar.Visible ? barWidth : 0), height);
        var barBounds = new Rectangle(edge + width - barWidth, edge, barWidth, height);
        if (_grid.Bounds != gridBounds) _grid.Bounds = gridBounds;
        if (_bar.Bounds != barBounds) _bar.Bounds = barBounds;
    }

    private int CurrentFirstRow()
    {
        try { return _grid.FirstDisplayedScrollingRowIndex < 0 ? 0 : _grid.FirstDisplayedScrollingRowIndex; }
        catch { return 0; }
    }

    private void ScrollGridTo(int row)
    {
        if (_syncing || _grid.Rows.Count == 0) return;
        var displayed = 1;
        try { displayed = Math.Max(1, _grid.DisplayedRowCount(false)); } catch { }
        var max = Math.Max(0, _grid.Rows.Count - displayed);
        var target = Math.Clamp(row, 0, max);
        try
        {
            _syncing = true;
            _grid.FirstDisplayedScrollingRowIndex = target;
        }
        catch { }
        finally { _syncing = false; }
        UpdateMetrics();
    }

    private void QueueMetrics()
    {
        if (IsDisposed || Disposing || _updatingMetrics) return;
        // Metrics for hidden pages are calculated when their host becomes visible.
        if (!Visible || !IsHandleCreated) return;
        if (_metricsQueued) return;
        _metricsQueued = true;
        try
        {
            BeginInvoke((Action)(() =>
            {
                _metricsQueued = false;
                UpdateMetrics();
            }));
        }
        catch
        {
            _metricsQueued = false;
        }
    }

    private void UpdateMetrics()
    {
        if (IsDisposed || _grid.IsDisposed || !Visible || _updatingMetrics) return;
        _updatingMetrics = true;
        try
        {
            var displayed = 1;
            try { displayed = Math.Max(1, _grid.DisplayedRowCount(false)); } catch { }
            var maxFirst = Math.Max(0, _grid.RowCount - displayed);
            _bar.SetMetrics(maxFirst, displayed, Math.Min(CurrentFirstRow(), maxFirst));
            LayoutGrid();
        }
        finally { _updatingMetrics = false; }
    }
}
