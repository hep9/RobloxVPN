using System.Diagnostics.CodeAnalysis;
using System.Drawing.Drawing2D;
using System.Windows.Forms.VisualStyles;

namespace RobloxVpn.Launcher;

internal sealed class IconBadgeView : Control
{
    private AppIcon _icon = AppIcon.Shield;
    private Color _iconColor = UiTheme.Accent;
    private Color _badgeColor = UiTheme.SurfaceRaised;
    private Color _borderColor = UiTheme.Border;
    private bool _showBadge = true;
    private float _cornerRadius = 11f;

    public IconBadgeView()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.Surface;
        TabStop = false;
        AccessibleRole = AccessibleRole.Graphic;
    }

    public AppIcon Icon { get => _icon; set { _icon = value; Invalidate(); } }
    public Color IconColor { get => _iconColor; set { _iconColor = value; Invalidate(); } }
    public Color BadgeColor { get => _badgeColor; set { _badgeColor = value; Invalidate(); } }
    public Color BorderColor { get => _borderColor; set { _borderColor = value; Invalidate(); } }
    public bool ShowBadge { get => _showBadge; set { _showBadge = value; Invalidate(); } }
    public float CornerRadius { get => _cornerRadius; set { _cornerRadius = value; Invalidate(); } }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        if (_showBadge)
        {
            var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            using var path = UiTheme.RoundedPath(rect, Math.Min(_cornerRadius, Math.Min(Width, Height) / 2f));
            using var fill = new SolidBrush(_badgeColor);
            using var border = new Pen(_borderColor, 1f);
            g.FillPath(fill, path);
            g.DrawPath(border, path);
        }

        float iconSize = Math.Min(Width, Height) * (_showBadge ? 0.56f : 1f);
        var iconRect = new RectangleF((Width - iconSize) / 2f, (Height - iconSize) / 2f, iconSize, iconSize);
        UiTheme.DrawIcon(g, _icon, iconRect, _iconColor);
    }
}

/// <summary>Numbered step marker used by the setup assistant rows.</summary>
internal sealed class StepBadge : Control
{
    private int _number = 1;
    private UiTone _tone = UiTone.Info;

    public StepBadge()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.Surface;
        TabStop = false;
        AccessibleRole = AccessibleRole.StaticText;
        Size = new Size(30, 30);
    }

    public int Number { get => _number; set { _number = value; AccessibleName = value.ToString(); Invalidate(); } }
    public UiTone Tone { get => _tone; set { _tone = value; Invalidate(); } }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Width < 8 || Height < 8) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        var radius = Math.Min(Width, Height) / 2f;
        UiTheme.FillRounded(g, rect, radius, UiTheme.ToneDark(_tone));
        UiTheme.DrawRounded(g, rect, radius, UiTheme.ToneBorder(_tone), 1f);
        TextRenderer.DrawText(g, _number.ToString(), UiTheme.FontCardValue, ClientRectangle,
            UiTheme.ToneColor(_tone),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
    }
}

/// <summary>Small coloured status chip shown next to a setup step action.</summary>
internal sealed class StatusPillView : Control
{
    private string _text = "";
    private UiTone _tone = UiTone.Muted;
    private bool _showIcon = true;

    public StatusPillView()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.Surface;
        TabStop = false;
        AccessibleRole = AccessibleRole.StaticText;
        Size = new Size(100, 26);
    }

    public string PillText
    {
        get => _text;
        set
        {
            _text = value ?? "";
            AccessibleName = _text;
            Invalidate();
        }
    }

    public UiTone Tone
    {
        get => _tone;
        set { _tone = value; Invalidate(); }
    }

    public bool ShowIcon
    {
        get => _showIcon;
        set { _showIcon = value; Invalidate(); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Width < 10 || Height < 10) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        Color accent = UiTheme.ToneColor(_tone);
        Color fill = _tone == UiTone.Muted ? UiTheme.SurfaceRaised : UiTheme.ToneDark(_tone);
        Color border = _tone == UiTone.Muted ? UiTheme.Border : UiTheme.ToneBorder(_tone);
        var pill = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        using var path = UiTheme.RoundedPath(pill, pill.Height / 2f);
        using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
        using (var pen = new Pen(border, 1f)) g.DrawPath(pen, path);

        int textRight = Width - 8;
        if (_showIcon)
        {
            const int iconSize = 14;
            var iconRect = new RectangleF(Width - 8 - iconSize, (Height - iconSize) / 2f, iconSize, iconSize);
            AppIcon icon = _tone switch
            {
                UiTone.Success => AppIcon.CheckCircle,
                UiTone.Info => AppIcon.Info,
                UiTone.Warning => AppIcon.Alert,
                UiTone.Danger => AppIcon.Alert,
                _ => AppIcon.Dot
            };
            UiTheme.DrawIcon(g, icon, iconRect, accent);
            textRight -= iconSize + 5;
        }

        var textRect = new Rectangle(8, 0, Math.Max(0, textRight - 8), Height);
        TextRenderer.DrawText(g, _text, UiTheme.FontSmallSemibold, textRect, accent,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding |
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }
}

/// <summary>Header progress summary: completed step count, rounded bar and check badge.</summary>
internal sealed class SetupProgressView : Control
{
    private int _completed;
    private int _total = 4;

    public SetupProgressView()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.Background;
        TabStop = false;
        AccessibleRole = AccessibleRole.ProgressBar;
    }

    public int Total
    {
        get => _total;
        set
        {
            _total = Math.Max(1, value);
            AccessibleDescription = ComposeText();
            Invalidate();
        }
    }

    public int Completed
    {
        get => _completed;
        set
        {
            int clamped = Math.Clamp(value, 0, _total);
            if (_completed == clamped) return;
            _completed = clamped;
            AccessibleDescription = ComposeText();
            Invalidate();
        }
    }

    private string ComposeText() => $"خطوات الإعداد {_completed}/{_total} مكتملة";

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Width < 60 || Height < 20) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        bool done = _completed >= _total;
        Color accent = UiTheme.Accent;
        Color muted = UiTheme.TextSecondary;

        const int checkSize = 28;
        int checkX = Width - checkSize;
        int checkY = Math.Max(0, (Height - checkSize) / 2);
        var checkRect = new RectangleF(checkX, checkY, checkSize, checkSize);
        if (done)
        {
            using var fill = new SolidBrush(accent);
            g.FillEllipse(fill, checkRect);
            var mark = new RectangleF(checkX + 7f, checkY + 7f, 14f, 14f);
            UiTheme.DrawIcon(g, AppIcon.Check, mark, Color.FromArgb(6, 31, 22), 1.5f);
        }
        else
        {
            using var fill = new SolidBrush(UiTheme.SurfaceRaised);
            using var pen = new Pen(UiTheme.Border, 1f);
            g.FillEllipse(fill, checkRect);
            g.DrawEllipse(pen, checkRect);
            var mark = new RectangleF(checkX + 8f, checkY + 8f, 12f, 12f);
            UiTheme.DrawIcon(g, AppIcon.Check, mark, UiTheme.TextMuted, 1.2f);
        }

        int textWidth = Math.Max(0, Width - checkSize - 10);
        var labelRect = new Rectangle(0, 0, textWidth, 22);
        TextRenderer.DrawText(g, ComposeText(), UiTheme.FontSmallSemibold, labelRect, muted,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding |
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

        int barY = 28;
        int barHeight = 6;
        int barWidth = Math.Max(10, textWidth - 2);
        var track = new RectangleF(0f, barY, barWidth, barHeight);
        UiTheme.FillRounded(g, track, barHeight / 2f, UiTheme.BorderSoft);
        if (_completed > 0)
        {
            float fraction = Math.Clamp(_completed / (float)_total, 0f, 1f);
            var fillRect = new RectangleF(0f, barY, Math.Max(barHeight, barWidth * fraction), barHeight);
            UiTheme.FillRounded(g, fillRect, barHeight / 2f, accent);
        }
    }
}

/// <summary>Icon + right-aligned link label used by the setup cards (replicates link behaviour).</summary>
internal sealed class IconLink : Control
{
    private AppIcon _icon = AppIcon.Info;
    private Color _linkColor = UiTheme.Info;
    private bool _hover;

    public IconLink()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                 ControlStyles.Selectable, true);
        BackColor = UiTheme.Surface;
        Font = UiTheme.FontSmall;
        Cursor = Cursors.Hand;
        TabStop = true;
        AccessibleRole = AccessibleRole.Link;
        Height = 20;
    }

    public AppIcon Icon
    {
        get => _icon;
        set { _icon = value; Invalidate(); }
    }

    public Color LinkColor
    {
        get => _linkColor;
        set { _linkColor = value; Invalidate(); }
    }

    [AllowNull]
    public override string Text
    {
        get => base.Text;
        set
        {
            base.Text = value ?? "";
            AccessibleName = base.Text;
            Invalidate();
        }
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Cursor = Enabled ? Cursors.Hand : Cursors.Default;
        _hover = false;
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!Enabled) return;
        if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
        {
            OnClick(EventArgs.Empty);
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        Color color = !Enabled ? UiTheme.TextMuted : _hover ? UiTheme.Text : _linkColor;
        const int iconSize = 14;
        if (Width >= iconSize + 12)
        {
            var iconRect = new RectangleF(Width - iconSize - 2f, (Height - iconSize) / 2f, iconSize, iconSize);
            UiTheme.DrawIcon(g, _icon, iconRect, color);
        }

        int textRight = Math.Max(0, Width - iconSize - 8);
        var textRect = new Rectangle(0, 0, textRight, Height);
        TextRenderer.DrawText(g, Text, Font, textRect, color,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding |
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

        if (Focused && ShowFocusCues)
            UiTheme.DrawRounded(g, new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), 6f, UiTheme.AccentBorder);
    }
}

internal class RoundedPanel : Panel
{
    private int _cornerRadius = 16;
    private Color _fillColor = UiTheme.Surface;
    private Color _fillColor2 = UiTheme.Surface;
    private Color _borderColor = UiTheme.Border;
    private float _borderWidth = 1f;
    private bool _useGradient;

    public RoundedPanel()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = _fillColor;
    }

    public int CornerRadius
    {
        get => _cornerRadius;
        set { _cornerRadius = Math.Max(0, value); UpdateRegion(); Invalidate(); }
    }

    public Color FillColor
    {
        get => _fillColor;
        set { _fillColor = value; if (!_useGradient) BackColor = value; Invalidate(); }
    }

    public Color FillColor2
    {
        get => _fillColor2;
        set { _fillColor2 = value; Invalidate(); }
    }

    public bool UseGradient { get => _useGradient; set { _useGradient = value; Invalidate(); } }
    public Color BorderColor { get => _borderColor; set { _borderColor = value; Invalidate(); } }
    public float BorderWidth { get => _borderWidth; set { _borderWidth = Math.Max(0f, value); Invalidate(); } }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UpdateRegion();
    }

    protected override void OnResize(EventArgs eventargs)
    {
        base.OnResize(eventargs);
        UpdateRegion();
    }

    private void UpdateRegion()
    {
        if (Width <= 0 || Height <= 0) return;
        using var path = UiTheme.RoundedPath(new RectangleF(0, 0, Width, Height), _cornerRadius);
        var previous = Region;
        Region = new Region(path);
        previous?.Dispose();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Width <= 1 || Height <= 1) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        using var path = UiTheme.RoundedPath(rect, _cornerRadius);
        if (_useGradient)
        {
            using var gradient = new LinearGradientBrush(
                new RectangleF(0, 0, Width, Height), _fillColor2, _fillColor, 90f);
            g.FillPath(gradient, path);
        }
        else
        {
            using var fill = new SolidBrush(_fillColor);
            g.FillPath(fill, path);
        }

        if (_borderWidth > 0f)
        {
            using var border = new Pen(_borderColor, _borderWidth);
            g.DrawPath(border, path);
        }
    }
}

internal enum ButtonStyle
{
    Primary,
    Secondary,
    Ghost,
    DangerGhost,
    Donate,
    /// <summary>Quiet amber-outline action used in the dashboard header (no bright fill).</summary>
    DonateSubtle,
    AccentSolid,
    AccentOutline
}

internal sealed class RoundedButton : Button
{
    private ButtonStyle _style = ButtonStyle.Secondary;
    private string _subText = "";
    private AppIcon? _icon;
    private bool _hover;
    private bool _pressed;
    private bool _showBadge;
    private bool _iconOnRight;
    private int _cornerRadius = 13;

    public RoundedButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                 ControlStyles.SupportsTransparentBackColor, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        BackColor = Color.Transparent;
        Font = UiTheme.FontButton;
        SubFont = UiTheme.FontButtonSub;
        Cursor = Cursors.Hand;
        UseMnemonic = false;
        TabStop = true;
        AccessibleRole = AccessibleRole.PushButton;
    }

    public ButtonStyle Style { get => _style; set { _style = value; Invalidate(); } }
    public string SubText { get => _subText; set { _subText = value ?? ""; AccessibleName = ComposeAccessibleName(); Invalidate(); } }
    public Font SubFont { get; set; } = UiTheme.FontButtonSub;
    public AppIcon? Icon { get => _icon; set { _icon = value; Invalidate(); } }
    /// <summary>Places the optional icon at the right edge (RTL-style actions).</summary>
    public bool IconOnRight { get => _iconOnRight; set { _iconOnRight = value; Invalidate(); } }
    /// <summary>Small notification dot in the corner; used by the update button.</summary>
    public bool ShowBadge { get => _showBadge; set { _showBadge = value; Invalidate(); } }

    public int CornerRadius
    {
        get => _cornerRadius;
        set { _cornerRadius = Math.Max(0, value); UpdateRegion(); Invalidate(); }
    }

    private string ComposeAccessibleName() => string.IsNullOrEmpty(_subText) ? Text : $"{Text} — {_subText}";

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        AccessibleName = ComposeAccessibleName();
        Invalidate();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UpdateRegion();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdateRegion();
    }

    private void UpdateRegion()
    {
        if (Width <= 0 || Height <= 0) return;
        using var path = UiTheme.RoundedPath(new RectangleF(0, 0, Width, Height), _cornerRadius);
        var previous = Region;
        Region = new Region(path);
        previous?.Dispose();
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        _hover = false;
        _pressed = false;
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; _pressed = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs mevent)
    {
        base.OnMouseDown(mevent);
        if (mevent.Button == MouseButtons.Left) { _pressed = true; Invalidate(); }
    }
    protected override void OnMouseUp(MouseEventArgs mevent)
    {
        base.OnMouseUp(mevent);
        _pressed = false; Invalidate();
    }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs pevent)
    {
        var g = pevent.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        using var path = UiTheme.RoundedPath(rect, _cornerRadius);

        Color fill, border, text;
        bool primary = _style == ButtonStyle.Primary;
        switch (_style)
        {
            case ButtonStyle.Primary:
                fill = _pressed ? UiTheme.Mix(UiTheme.Accent, UiTheme.Background, 0.14f)
                     : _hover ? UiTheme.Mix(UiTheme.Accent, Color.White, 0.08f)
                     : UiTheme.Accent;
                border = Color.FromArgb(0, UiTheme.Accent);
                text = Color.FromArgb(4, 27, 18);
                break;
            case ButtonStyle.Secondary:
                fill = _pressed ? UiTheme.Surface : _hover ? UiTheme.SurfaceHover : UiTheme.SurfaceRaised;
                border = Focused ? UiTheme.AccentBorder : UiTheme.Border;
                text = UiTheme.Text;
                break;
            case ButtonStyle.Ghost:
                fill = _pressed ? UiTheme.Surface : _hover ? UiTheme.SurfaceHover : UiTheme.Mix(UiTheme.Background, UiTheme.Surface, 0.55f);
                border = Focused ? UiTheme.AccentBorder : UiTheme.Border;
                text = UiTheme.Text;
                break;
            case ButtonStyle.DangerGhost:
                fill = _pressed ? UiTheme.Surface : _hover ? UiTheme.SurfaceHover : UiTheme.SurfaceRaised;
                border = Focused ? UiTheme.Danger : UiTheme.Border;
                text = Color.FromArgb(255, 160, 150);
                break;
            case ButtonStyle.Donate:
                fill = _pressed ? UiTheme.Mix(UiTheme.Warning, UiTheme.Background, 0.12f)
                     : _hover ? UiTheme.Mix(UiTheme.Warning, Color.White, 0.07f)
                     : UiTheme.Warning;
                border = Color.FromArgb(0, UiTheme.Warning);
                text = Color.FromArgb(36, 24, 6);
                break;
            case ButtonStyle.DonateSubtle:
                fill = _pressed ? UiTheme.Surface : _hover ? UiTheme.SurfaceHover : UiTheme.SurfaceRaised;
                border = Focused ? UiTheme.Warning : UiTheme.Border;
                text = UiTheme.Warning;
                break;
            case ButtonStyle.AccentSolid:
                fill = _pressed ? UiTheme.Mix(UiTheme.Accent, UiTheme.Background, 0.14f)
                     : _hover ? UiTheme.Mix(UiTheme.Accent, Color.White, 0.08f)
                     : UiTheme.Accent;
                border = Color.FromArgb(0, UiTheme.Accent);
                text = Color.FromArgb(4, 27, 18);
                break;
            case ButtonStyle.AccentOutline:
                fill = _pressed ? UiTheme.Surface : _hover ? UiTheme.SurfaceHover : UiTheme.SurfaceRaised;
                border = Focused ? UiTheme.Accent : UiTheme.Border;
                text = UiTheme.Text;
                break;
            default:
                fill = UiTheme.SurfaceRaised;
                border = UiTheme.Border;
                text = UiTheme.Text;
                break;
        }

        if (!Enabled)
        {
            if (primary || _style == ButtonStyle.AccentSolid)
            {
                fill = Color.FromArgb(22, 50, 40);
                text = Color.FromArgb(96, 134, 118);
            }
            else if (_style == ButtonStyle.DangerGhost)
            {
                fill = UiTheme.Surface;
                border = UiTheme.BorderSoft;
                text = UiTheme.TextMuted;
            }
            else if (_style == ButtonStyle.Donate)
            {
                fill = UiTheme.Mix(UiTheme.Background, UiTheme.Warning, 0.20f);
                border = UiTheme.Mix(UiTheme.Border, UiTheme.Warning, 0.30f);
                text = Color.FromArgb(135, 108, 64);
            }
            else
            {
                fill = UiTheme.Surface;
                border = UiTheme.BorderSoft;
                text = UiTheme.TextMuted;
            }
        }
        else if (Focused)
        {
            border = _style == ButtonStyle.Primary || _style == ButtonStyle.AccentSolid || _style == ButtonStyle.AccentOutline
                ? UiTheme.AccentBright
                : border;
        }

        // Flat fills only: no gradients, halos or glow around any button.
        using (var brush = new SolidBrush(fill))
            g.FillPath(brush, path);

        using (var pen = new Pen(border, Focused && Enabled ? 1.5f : 1f))
            g.DrawPath(pen, path);

        Color subColor = _style switch
        {
            ButtonStyle.Primary => Enabled ? Color.FromArgb(12, 62, 44) : Color.FromArgb(66, 106, 87),
            ButtonStyle.AccentSolid => Enabled ? Color.FromArgb(12, 62, 44) : Color.FromArgb(66, 106, 87),
            ButtonStyle.AccentOutline => Enabled ? UiTheme.TextSecondary : UiTheme.TextMuted,
            ButtonStyle.DangerGhost => Enabled ? Color.FromArgb(195, 119, 114) : Color.FromArgb(108, 78, 79),
            ButtonStyle.Donate => Enabled ? Color.FromArgb(92, 64, 20) : Color.FromArgb(120, 100, 68),
            ButtonStyle.DonateSubtle => Enabled ? UiTheme.TextSecondary : UiTheme.TextMuted,
            _ => Enabled ? UiTheme.TextSecondary : UiTheme.TextMuted
        };

        int leftInset = 0;
        int rightInset = 0;
        if (_icon is AppIcon icon)
        {
            const int iconSize = 17;
            if (_iconOnRight)
            {
                rightInset = iconSize + 20;
                var iconRect = new RectangleF(Width - 12f - iconSize, (Height - iconSize) / 2f, iconSize, iconSize);
                UiTheme.DrawIcon(g, icon, iconRect, text);
            }
            else
            {
                leftInset = iconSize + 20;
                var iconRect = new RectangleF(12f, (Height - iconSize) / 2f, iconSize, iconSize);
                UiTheme.DrawIcon(g, icon, iconRect, text);
            }
        }

        var mainFlags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.SingleLine | TextFormatFlags.NoPadding |
                        TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
        int contentWidth = Math.Max(0, Width - 8 - leftInset - rightInset);
        if (string.IsNullOrEmpty(_subText))
        {
            TextRenderer.DrawText(g, Text, Font,
                new Rectangle(4 + leftInset, 0, Width - 8 - leftInset - rightInset, Height), text, mainFlags);
        }
        else
        {
            int mainHeight = Math.Max(Font.Height, TextRenderer.MeasureText(g, "Ag", Font).Height);
            int subHeight = Math.Max(SubFont.Height, TextRenderer.MeasureText(g, "Ag", SubFont).Height);
            int gap = 1;
            int total = mainHeight + gap + subHeight;
            int top = Math.Max(2, (Height - total) / 2);
            var mainRect = new Rectangle(4 + leftInset, top, contentWidth, mainHeight);
            var subRect = new Rectangle(4 + leftInset, top + mainHeight + gap, contentWidth, subHeight);
            TextRenderer.DrawText(g, Text, Font, mainRect, text, mainFlags);
            TextRenderer.DrawText(g, _subText, SubFont, subRect, subColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding |
                TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        if (_showBadge)
        {
            const float badgeSize = 8f;
            var badgeRect = new RectangleF(Width - badgeSize - 4f, 4f, badgeSize, badgeSize);
            using var badgeBrush = new SolidBrush(Color.FromArgb(255, 186, 66));
            using var badgePen = new Pen(UiTheme.Background, 1.5f);
            g.FillEllipse(badgeBrush, badgeRect);
            g.DrawEllipse(badgePen, badgeRect);
        }
    }
}

internal sealed class NavItem : Control
{
    private string _title = "";
    private string _subtitle = "";
    private string _badgeText = "";
    private AppIcon _icon = AppIcon.Shield;
    private UiTone _badgeTone = UiTone.Success;
    private UiTone _highlightTone = UiTone.Success;
    private bool _selected;
    private bool _hover;

    public NavItem()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                 ControlStyles.Selectable, true);
        BackColor = UiTheme.Sidebar;
        Cursor = Cursors.Hand;
        TabStop = true;
        AccessibleRole = AccessibleRole.PushButton;
        Font = UiTheme.FontCardTitle;
    }

    public string Title { get => _title; set { _title = value ?? ""; AccessibleName = _title; Invalidate(); } }
    public string Subtitle { get => _subtitle; set { _subtitle = value ?? ""; Invalidate(); } }
    public string BadgeText { get => _badgeText; set { _badgeText = value ?? ""; Invalidate(); } }
    public AppIcon Icon { get => _icon; set { _icon = value; Invalidate(); } }
    public UiTone BadgeTone { get => _badgeTone; set { _badgeTone = value; Invalidate(); } }
    public UiTone HighlightTone { get => _highlightTone; set { _highlightTone = value; Invalidate(); } }
    public bool Selected { get => _selected; set { _selected = value; Invalidate(); } }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        _hover = false;
        Cursor = Enabled ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!Enabled) return;
        if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
        {
            OnClick(EventArgs.Empty);
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var itemRect = new RectangleF(1f, 2f, Width - 2f, Height - 4f);
        Color accentColor = UiTheme.ToneColor(_highlightTone);
        if (_selected || _hover)
        {
            UiTheme.FillRounded(g, itemRect, 12f,
                _selected ? UiTheme.Mix(UiTheme.Sidebar, UiTheme.ToneDark(_highlightTone), 0.82f)
                          : UiTheme.SurfaceRaised);
            if (_selected)
                UiTheme.DrawRounded(g, itemRect, 12f, UiTheme.ToneBorder(_highlightTone));
        }

        if (_selected)
            UiTheme.FillRounded(g, new RectangleF(3.5f, 12f, 3f, Math.Max(8f, Height - 24f)), 1.5f,
                Enabled ? accentColor : UiTheme.TextMuted);

        Color iconColor = !Enabled ? UiTheme.TextMuted : _selected ? accentColor : UiTheme.TextSecondary;
        var iconRect = new RectangleF(14f, (Height - 20f) / 2f, 20f, 20f);
        UiTheme.DrawIcon(g, _icon, iconRect, iconColor);

        Size titleSize = UiTheme.Measure(this, _title, Font);
        int badgeWidth = 0;
        int badgeHeight = 20;
        int badgeX = Width - 10;
        if (!string.IsNullOrWhiteSpace(_badgeText))
        {
            Size textSize = UiTheme.Measure(this, _badgeText, UiTheme.FontTinyBold);
            badgeWidth = Math.Max(34, textSize.Width + 18);
            badgeX = Width - 10 - badgeWidth;
        }

        int textLeft = 44;
        int textRight = badgeWidth > 0 ? badgeX - 6 : Width - 10;
        int textWidth = Math.Max(0, textRight - textLeft);
        var titleRect = new Rectangle(textLeft, 7, textWidth, 23);
        var subtitleRect = new Rectangle(textLeft, 28, textWidth, 17);
        Color titleColor = !Enabled ? UiTheme.TextMuted : _selected ? UiTheme.Text : Color.FromArgb(208, 224, 220);
        Color subtitleColor = !Enabled ? UiTheme.Mix(UiTheme.TextMuted, UiTheme.Sidebar, 0.25f) : UiTheme.TextMuted;
        TextRenderer.DrawText(g, _title, Font, titleRect, titleColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        if (!string.IsNullOrEmpty(_subtitle))
        {
            TextRenderer.DrawText(g, _subtitle, UiTheme.FontTiny, subtitleRect, subtitleColor,
                TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.SingleLine |
                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        if (badgeWidth > 0)
        {
            var badgeRect = new RectangleF(badgeX, (Height - badgeHeight) / 2f, badgeWidth, badgeHeight);
            UiTheme.DrawPill(g, _badgeText, UiTheme.FontTinyBold, badgeRect,
                _badgeTone == UiTone.Muted ? UiTheme.SurfaceRaised : UiTheme.ToneDark(_badgeTone),
                _badgeTone == UiTone.Muted ? UiTheme.Border : UiTheme.ToneBorder(_badgeTone),
                _badgeTone == UiTone.Muted ? UiTheme.TextSecondary : UiTheme.ToneColor(_badgeTone));
        }

        if (Focused && ShowFocusCues)
            UiTheme.DrawRounded(g, new RectangleF(2.5f, 3.5f, Width - 5f, Height - 7f), 11f, UiTheme.AccentBorder);
    }
}

/// <summary>
/// Amber information note used by the support dialog (icon + single line of text in a
/// softly outlined container). Mirrors the "Ko-fi only" note in the refreshed design.
/// </summary>
internal sealed class NotePillView : Control
{
    private string _noteText = "";
    private Color _toneColor = UiTheme.Warning;

    public NotePillView()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.Surface;
        TabStop = false;
        AccessibleRole = AccessibleRole.StaticText;
        Height = 44;
    }

    public string NoteText
    {
        get => _noteText;
        set
        {
            _noteText = value ?? "";
            AccessibleName = _noteText;
            Invalidate();
        }
    }

    public Color ToneColor
    {
        get => _toneColor;
        set { _toneColor = value; Invalidate(); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Width < 60 || Height < 20) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        using (var path = UiTheme.RoundedPath(rect, 11f))
        using (var fill = new SolidBrush(UiTheme.SurfaceRaised))
        using (var border = new Pen(UiTheme.Border, 1f))
        {
            g.FillPath(fill, path);
            g.DrawPath(border, path);
        }

        const int iconSize = 18;
        var iconRect = new RectangleF(14f, (Height - iconSize) / 2f, iconSize, iconSize);
        UiTheme.DrawIcon(g, AppIcon.Info, iconRect, _toneColor);

        var textRect = new Rectangle(14 + iconSize + 10, 0, Math.Max(0, Width - (14 + iconSize + 10) - 12), Height);
        TextRenderer.DrawText(g, _noteText, UiTheme.FontNote, textRect, _toneColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }
}

/// <summary>
/// Dashboard section heading: bold title, a small status dot at the end of the title and a
/// secondary English line underneath. Keeps the dot attached to the text instead of floating
/// at the far end of the header.
/// </summary>
internal sealed class SectionHeadingView : Control
{
    private string _title = "";
    private string _subtitle = "";
    private bool _showDot = true;
    private bool _showSubtitle = true;
    private Color _dotColor = UiTheme.Info;
    private Color _titleColor = UiTheme.Text;

    public SectionHeadingView()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.Background;
        TabStop = false;
        AccessibleRole = AccessibleRole.StaticText;
    }

    public string Title
    {
        get => _title;
        set { _title = value ?? ""; AccessibleName = _title; Invalidate(); }
    }

    public string Subtitle
    {
        get => _subtitle;
        set { _subtitle = value ?? ""; Invalidate(); }
    }

    public bool ShowDot { get => _showDot; set { _showDot = value; Invalidate(); } }
    public bool ShowSubtitle { get => _showSubtitle; set { _showSubtitle = value; Invalidate(); } }
    public Color DotColor { get => _dotColor; set { _dotColor = value; Invalidate(); } }
    public Color TitleColor { get => _titleColor; set { _titleColor = value; Invalidate(); } }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Width <= 0 || Height <= 0) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        int titleHeight = Math.Min(32, Height);
        var titleRect = new Rectangle(0, 0, Width, titleHeight);
        TextRenderer.DrawText(g, _title, UiTheme.FontHeading, titleRect, _titleColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

        if (_showDot && !string.IsNullOrEmpty(_title))
        {
            Size titleSize = TextRenderer.MeasureText(_title, UiTheme.FontHeading,
                new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            const float dotSize = 8f;
            float dotX = 8f + titleSize.Width + 9f;
            if (dotX + dotSize <= Width - 2f)
            {
                float dotY = (titleHeight - dotSize) / 2f + 1f;
                using var dotBrush = new SolidBrush(_dotColor);
                g.FillEllipse(dotBrush, dotX, dotY, dotSize, dotSize);
            }
        }

        if (_showSubtitle && !string.IsNullOrEmpty(_subtitle))
        {
            int subTop = titleHeight - 1;
            var subRect = new Rectangle(0, subTop, Width, Math.Max(12, Height - subTop));
            TextRenderer.DrawText(g, _subtitle, UiTheme.FontHeadingSub, subRect, UiTheme.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }
}
