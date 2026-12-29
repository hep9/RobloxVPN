using System.Drawing.Drawing2D;

namespace RobloxVpn.Launcher;

internal sealed class HeroCard : Control
{
    private readonly RoundedButton _primaryButton = new()
    {
        Style = ButtonStyle.Primary,
        Height = 54,
        Text = "تشغيل Roblox",
        SubText = "Start Roblox",
        CornerRadius = 14
    };

    private UiTone _tone = UiTone.Info;
    private string _headline = "جارٍ التحقق";
    private string _caption = "Checking protection";
    private string _vpnHeadline = "VPN";
    private string _vpnCaption = "";
    private string _detailText = "";
    private string _killSwitchText = "";
    private bool _killSwitchOn;
    private AppIcon _icon = AppIcon.Shield;

    public HeroCard()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.Background;
        TabStop = false;
        AccessibleRole = AccessibleRole.Grouping;
        Controls.Add(_primaryButton);
    }

    public RoundedButton PrimaryButton => _primaryButton;
    public UiTone Tone { get => _tone; set { _tone = value; Invalidate(); } }
    public string Headline { get => _headline; set { _headline = value ?? ""; Invalidate(); } }
    public string Caption { get => _caption; set { _caption = value ?? ""; Invalidate(); } }
    public string VpnHeadline { get => _vpnHeadline; set { _vpnHeadline = value ?? ""; Invalidate(); } }
    public string VpnCaption { get => _vpnCaption; set { _vpnCaption = value ?? ""; Invalidate(); } }
    public string DetailText { get => _detailText; set { _detailText = value ?? ""; Invalidate(); } }
    public string KillSwitchText { get => _killSwitchText; set { _killSwitchText = value ?? ""; Invalidate(); } }
    public bool KillSwitchOn { get => _killSwitchOn; set { _killSwitchOn = value; Invalidate(); } }
    public AppIcon Icon { get => _icon; set { _icon = value; Invalidate(); } }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        const int horizontal = 24;
        _primaryButton.Left = horizontal;
        _primaryButton.Width = Math.Max(120, Width - horizontal * 2);
        _primaryButton.Height = 54;
        _primaryButton.Top = Math.Max(200, Height - 126);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Width < 80 || Height < 120) return;

        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Color toneColor = UiTheme.ToneColor(_tone);
        Color top = UiTheme.Mix(UiTheme.Surface, toneColor, 0.085f);
        Color bottom = UiTheme.Mix(UiTheme.Background, toneColor, 0.03f);
        var cardRect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        using var cardPath = UiTheme.RoundedPath(cardRect, 22f);

        using (var gradient = new LinearGradientBrush(new RectangleF(0, 0, Width, Height), top, bottom, 90f))
            g.FillPath(gradient, cardPath);

        var previousClip = g.Save();
        g.SetClip(cardPath, CombineMode.Intersect);
        for (int i = 3; i >= 1; i--)
        {
            float glow = 84f + i * 26f;
            using var glowBrush = new SolidBrush(UiTheme.WithAlpha(toneColor, i == 3 ? 7 : i == 2 ? 10 : 14));
            g.FillEllipse(glowBrush, Width / 2f - glow, 88f - glow, glow * 2f, glow * 2f);
        }
        g.Restore(previousClip);

        using (var border = new Pen(UiTheme.Mix(UiTheme.Border, toneColor, 0.42f), 1.25f))
            g.DrawPath(border, cardPath);

        int buttonTop = _primaryButton.Top;
        var topLabelRect = new Rectangle(10, 15, Width - 20, 20);
        TextRenderer.DrawText(g, "حالة الأمان", UiTheme.FontSmall, topLabelRect, UiTheme.TextSecondary,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);

        var headlineRect = new Rectangle(12, 34, Width - 24, 38);
        TextRenderer.DrawText(g, _headline, UiTheme.FontHero, headlineRect, toneColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
            TextFormatFlags.EndEllipsis);

        var captionRect = new Rectangle(12, 72, Width - 24, 20);
        TextRenderer.DrawText(g, _caption, UiTheme.FontHeroSub, captionRect,
            UiTheme.Mix(UiTheme.TextSecondary, toneColor, 0.28f),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
            TextFormatFlags.EndEllipsis);

        int regionTop = 88;
        int regionBottom = Math.Max(regionTop + 120, buttonTop - 8);
        const int footerBlock = 30 + 20 + 20;
        int availableForRing = regionBottom - regionTop - footerBlock - 12;
        int ringSize = Math.Clamp(availableForRing * 62 / 100, 94, 152);
        int blockHeight = ringSize + footerBlock + 10;
        int blockTop = regionTop + Math.Max(0, (regionBottom - regionTop - blockHeight) / 2);
        int centerX = Width / 2;
        var ringRect = new RectangleF(centerX - ringSize / 2f, blockTop, ringSize, ringSize);

        using (var glowBrush = new SolidBrush(UiTheme.WithAlpha(toneColor, 12)))
            g.FillEllipse(glowBrush, RectangleF.Inflate(ringRect, 14f, 14f));
        using (var ringBrush = new SolidBrush(UiTheme.Mix(UiTheme.ToneDark(_tone), UiTheme.Background, 0.16f)))
            g.FillEllipse(ringBrush, ringRect);
        using (var ringBorder = new Pen(UiTheme.ToneBorder(_tone), 1.5f))
            g.DrawEllipse(ringBorder, ringRect);
        using (var insideBorder = new Pen(UiTheme.WithAlpha(toneColor, 66), 1f))
            g.DrawEllipse(insideBorder, RectangleF.Inflate(ringRect, -6f, -6f));
        using (var highlight = new Pen(UiTheme.WithAlpha(toneColor, 165), 2.4f))
            g.DrawArc(highlight, ringRect, 205f, 112f);

        float iconSize = ringSize * 0.48f;
        UiTheme.DrawIcon(g, _icon, new RectangleF(
            centerX - iconSize / 2f, ringRect.Y + (ringSize - iconSize) / 2f, iconSize, iconSize),
            UiTheme.Mix(toneColor, Color.White, 0.08f), 1.12f);

        int vpnTitleTop = (int)ringRect.Bottom + 8;
        var vpnTitleRect = new Rectangle(10, vpnTitleTop, Width - 20, 29);
        TextRenderer.DrawText(g, _vpnHeadline, UiTheme.FontHeroVpn, vpnTitleRect, UiTheme.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
            TextFormatFlags.EndEllipsis);

        var vpnCaptionRect = new Rectangle(10, vpnTitleTop + 28, Width - 20, 20);
        TextRenderer.DrawText(g, _vpnCaption, UiTheme.FontSmall, vpnCaptionRect, toneColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
            TextFormatFlags.EndEllipsis);

        var detailRect = new Rectangle(14, vpnTitleTop + 47, Width - 28, 20);
        TextRenderer.DrawText(g, _detailText, UiTheme.FontTiny, detailRect, UiTheme.TextSecondary,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
            TextFormatFlags.EndEllipsis);

        if (!string.IsNullOrEmpty(_killSwitchText))
        {
            Color killColor = _killSwitchOn ? UiTheme.Accent : UiTheme.Danger;
            Size textSize = UiTheme.Measure(this, _killSwitchText, UiTheme.FontSmall);
            int combinedWidth = 17 + 7 + textSize.Width;
            int startX = Math.Max(10, (Width - combinedWidth) / 2);
            int killY = Height - 42;
            var killIconRect = new RectangleF(startX, killY + 2f, 15f, 15f);
            UiTheme.DrawIcon(g, _killSwitchOn ? AppIcon.CheckCircle : AppIcon.Alert, killIconRect, killColor);
            var killTextRect = new Rectangle(startX + 22, killY, Width - startX - 30, 20);
            TextRenderer.DrawText(g, _killSwitchText, UiTheme.FontSmall, killTextRect,
                _killSwitchOn ? Color.FromArgb(180, 211, 198) : Color.FromArgb(242, 172, 165),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
                TextFormatFlags.EndEllipsis);
        }
    }
}

internal sealed class StatusCard : Control
{
    private string _title = "";
    private string _value = "";
    private string _subtitle = "";
    private AppIcon _icon = AppIcon.Shield;
    private UiTone _tone = UiTone.Info;

    public StatusCard()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.Background;
        TabStop = false;
        AccessibleRole = AccessibleRole.StaticText;
    }

    public string Title { get => _title; set { _title = value ?? ""; Invalidate(); } }
    public string Value { get => _value; set { _value = value ?? ""; Invalidate(); } }
    public string Subtitle { get => _subtitle; set { _subtitle = value ?? ""; Invalidate(); } }
    public AppIcon Icon { get => _icon; set { _icon = value; Invalidate(); } }
    public UiTone Tone { get => _tone; set { _tone = value; Invalidate(); } }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        Color toneColor = UiTheme.ToneColor(_tone);
        using (var path = UiTheme.RoundedPath(rect, 16f))
        {
            using var fill = new SolidBrush(UiTheme.Surface);
            g.FillPath(fill, path);
            using var border = new Pen(UiTheme.Mix(UiTheme.Border, toneColor, 0.14f), 1f);
            g.DrawPath(border, path);
        }

        const int badgeSize = 40;
        int badgeX = Width - 14 - badgeSize;
        int badgeY = (Height - badgeSize) / 2;
        var badgeRect = new RectangleF(badgeX, badgeY, badgeSize, badgeSize);
        UiTheme.FillRounded(g, badgeRect, 12f, UiTheme.ToneDark(_tone));
        UiTheme.DrawRounded(g, badgeRect, 12f, UiTheme.ToneBorder(_tone), 1f);
        UiTheme.DrawIcon(g, _icon, new RectangleF(badgeX + 10, badgeY + 10, 20, 20), toneColor);

        int textRight = badgeX - 10;
        int textLeft = 12;
        int textWidth = Math.Max(20, textRight - textLeft);
        var titleRect = new Rectangle(textLeft, 10, textWidth, 17);
        var valueRect = new Rectangle(textLeft, 26, textWidth, 23);
        var subRect = new Rectangle(textLeft, 49, textWidth, 18);
        var rightFlags = TextFormatFlags.Right | TextFormatFlags.VerticalCenter |
                         TextFormatFlags.SingleLine | TextFormatFlags.NoPadding |
                         TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;

        TextRenderer.DrawText(g, _title, UiTheme.FontTinyBold, titleRect, UiTheme.TextSecondary, rightFlags);
        TextRenderer.DrawText(g, _value, UiTheme.FontCardValue, valueRect, toneColor, rightFlags);
        TextRenderer.DrawText(g, _subtitle, UiTheme.FontTiny, subRect, UiTheme.TextMuted, rightFlags);
    }
}

internal sealed class PolicyCard : Control
{
    private UiTone _tone = UiTone.Warning;
    private string _title = "قاعدة الحماية";
    private string _subtitle = "Fail-Closed Protection Rule";
    private string _body = "";

    public PolicyCard()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.Background;
        TabStop = false;
        AccessibleRole = AccessibleRole.Grouping;
    }

    public UiTone Tone { get => _tone; set { _tone = value; Invalidate(); } }
    public string Title { get => _title; set { _title = value ?? ""; Invalidate(); } }
    public string Subtitle { get => _subtitle; set { _subtitle = value ?? ""; Invalidate(); } }
    public string Body { get => _body; set { _body = value ?? ""; Invalidate(); } }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Width < 80 || Height < 100) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        Color toneColor = UiTheme.ToneColor(_tone);
        Color top = UiTheme.Mix(UiTheme.Surface, UiTheme.ToneDark(_tone), 0.58f);
        Color bottom = UiTheme.Mix(UiTheme.Background, UiTheme.ToneDark(_tone), 0.42f);
        using (var path = UiTheme.RoundedPath(rect, 18f))
        {
            using var gradient = new LinearGradientBrush(new RectangleF(0, 0, Width, Height), top, bottom, 90f);
            g.FillPath(gradient, path);
            using var border = new Pen(UiTheme.Mix(UiTheme.Border, toneColor, 0.44f), 1f);
            g.DrawPath(border, path);
        }

        const int badgeSize = 38;
        int badgeX = Width - 14 - badgeSize;
        var badgeRect = new RectangleF(badgeX, 15, badgeSize, badgeSize);
        UiTheme.FillRounded(g, badgeRect, 12f, UiTheme.ToneDark(_tone));
        UiTheme.DrawRounded(g, badgeRect, 12f, UiTheme.ToneBorder(_tone), 1f);
        UiTheme.DrawIcon(g, AppIcon.Alert, new RectangleF(badgeX + 9, 24, 20, 20), toneColor);

        int textWidth = Math.Max(30, badgeX - 22);
        var titleRect = new Rectangle(12, 14, textWidth, 23);
        var subtitleRect = new Rectangle(12, 36, textWidth, 17);
        var rightFlags = TextFormatFlags.Right | TextFormatFlags.VerticalCenter |
                         TextFormatFlags.SingleLine | TextFormatFlags.NoPadding |
                         TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
        TextRenderer.DrawText(g, _title, UiTheme.FontCardTitle, titleRect, UiTheme.Text, rightFlags);
        TextRenderer.DrawText(g, _subtitle, UiTheme.FontTiny, subtitleRect,
            UiTheme.Mix(UiTheme.TextSecondary, toneColor, 0.25f), rightFlags);

        int footerTop = Math.Max(62 + 24, Height - 36);
        using (var divider = new Pen(UiTheme.Mix(UiTheme.Border, toneColor, 0.24f), 1f))
            g.DrawLine(divider, 14, footerTop - 6, Width - 14, footerTop - 6);

        int bodyTop = 62;
        int bodyBottom = Math.Max(bodyTop + 24, footerTop - 12);
        var bodyRect = new Rectangle(14, bodyTop, Width - 28, bodyBottom - bodyTop);
        TextRenderer.DrawText(g, _body, UiTheme.FontSmall, bodyRect,
            Color.FromArgb(178, 193, 192),
            TextFormatFlags.Right | TextFormatFlags.Top | TextFormatFlags.WordBreak |
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);

        string footerText = "الحماية فقط · لا اتصال مباشر";
        const int lockSize = 14;
        int lockX = Width - 14 - lockSize;
        var lockRect = new RectangleF(lockX, footerTop + 2, lockSize, lockSize);
        UiTheme.DrawIcon(g, AppIcon.Lock, lockRect, toneColor);
        var footerRect = new Rectangle(14, footerTop, Math.Max(20, lockX - 24), 20);
        TextRenderer.DrawText(g, footerText, UiTheme.FontTinyBold, footerRect,
            UiTheme.Mix(UiTheme.TextSecondary, toneColor, 0.38f),
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding |
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }
}

internal sealed class AppCard : Control
{
    private string _title = "";
    private string _subtitle = "";
    private string _statusText = "";
    private string _callToAction = "";
    private AppIcon _icon = AppIcon.Cube;
    private PreviewKind _previewKind = PreviewKind.Roblox;
    private UiTone _statusTone = UiTone.Info;
    private bool _locked;
    private bool _hover;

    public AppCard()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                 ControlStyles.Selectable, true);
        BackColor = UiTheme.Background;
        Cursor = Cursors.Hand;
        TabStop = true;
        AccessibleRole = AccessibleRole.PushButton;
        Font = UiTheme.FontCardTitle;
    }

    public string Title { get => _title; set { _title = value ?? ""; AccessibleName = _title; Invalidate(); } }
    public string Subtitle { get => _subtitle; set { _subtitle = value ?? ""; Invalidate(); } }
    public string StatusText { get => _statusText; set { _statusText = value ?? ""; Invalidate(); } }
    public string CallToAction { get => _callToAction; set { _callToAction = value ?? ""; Invalidate(); } }
    public AppIcon Icon { get => _icon; set { _icon = value; Invalidate(); } }
    public PreviewKind PreviewKind { get => _previewKind; set { _previewKind = value; Invalidate(); } }
    public UiTone StatusTone { get => _statusTone; set { _statusTone = value; Invalidate(); } }
    public bool Locked { get => _locked; set { _locked = value; Invalidate(); } }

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
        if (!Enabled || _locked) return;
        if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
        {
            OnClick(EventArgs.Empty);
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
    }

    protected override void OnClick(EventArgs e)
    {
        // Locked tiles must never raise Click, including programmatic/keyboard paths.
        if (!Enabled || _locked) return;
        base.OnClick(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Width < 80 || Height < 80) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var cardRect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        using var cardPath = UiTheme.RoundedPath(cardRect, 18f);
        using (var fill = new SolidBrush(UiTheme.Surface))
            g.FillPath(fill, cardPath);
        Color borderColor = _hover && Enabled ? UiTheme.AccentBorder
            : Focused && Enabled ? UiTheme.Accent : UiTheme.Border;
        using (var border = new Pen(borderColor, Focused || _hover ? 1.4f : 1f))
            g.DrawPath(border, cardPath);

        var toneColor = UiTheme.ToneColor(_statusTone);
        const int badgeSize = 30;
        var badgeRect = new RectangleF(14, 13, badgeSize, badgeSize);
        UiTheme.FillRounded(g, badgeRect, 10f, UiTheme.ToneDark(_statusTone));
        UiTheme.DrawRounded(g, badgeRect, 10f, UiTheme.ToneBorder(_statusTone), 1f);
        UiTheme.DrawIcon(g, _icon, new RectangleF(21, 20, 16, 16), toneColor);

        int statusWidth = 0;
        int statusX = Width - 14;
        if (!string.IsNullOrWhiteSpace(_statusText))
        {
            Size statusSize = UiTheme.Measure(this, _statusText, UiTheme.FontTinyBold);
            statusWidth = Math.Max(38, statusSize.Width + 18);
            statusX = Width - 14 - statusWidth;
            UiTheme.DrawPill(g, _statusText, UiTheme.FontTinyBold,
                new RectangleF(statusX, 17, statusWidth, 22),
                UiTheme.ToneDark(_statusTone), UiTheme.ToneBorder(_statusTone), toneColor);
        }

        int titleRight = statusWidth > 0 ? statusX - 8 : Width - 14;
        var titleRect = new Rectangle(52, 9, Math.Max(0, titleRight - 52), 23);
        var subtitleRect = new Rectangle(52, 29, Math.Max(0, titleRight - 52), 17);
        TextRenderer.DrawText(g, _title, UiTheme.FontCardTitle, titleRect, UiTheme.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(g, _subtitle, UiTheme.FontTiny, subtitleRect, UiTheme.TextMuted,
            TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

        var previewRect = new RectangleF(12, 56, Width - 24, Math.Max(40, Height - 68));
        using (var previewPath = UiTheme.RoundedPath(previewRect, 12f))
        {
            var state = g.Save();
            g.SetClip(previewPath, CombineMode.Intersect);
            if (_previewKind == PreviewKind.Roblox)
                DrawRobloxPreview(g, previewRect);
            else
                DrawBrowserPreview(g, previewRect);
            if (_locked)
                DrawLockedOverlay(g, previewRect);
            DrawCallToAction(g, previewRect);
            g.Restore(state);
            using var previewBorder = new Pen(UiTheme.Mix(UiTheme.Border, UiTheme.Background, 0.1f), 1f);
            g.DrawPath(previewBorder, previewPath);
        }

        if (!Enabled)
        {
            using var overlay = new SolidBrush(Color.FromArgb(118, UiTheme.Background));
            g.FillPath(overlay, cardPath);
        }
    }

    private void DrawRobloxPreview(Graphics g, RectangleF rect)
    {
        using (var background = new LinearGradientBrush(rect,
                   Color.FromArgb(26, 58, 79), Color.FromArgb(9, 21, 29), 90f))
        {
            g.FillRectangle(background, rect);
        }

        using (var ray = new Pen(Color.FromArgb(15, 203, 232, 248), 1f))
        {
            for (float x = rect.X - rect.Height; x < rect.Right; x += 32f)
                g.DrawLine(ray, x, rect.Bottom, x + rect.Height * 0.62f, rect.Top);
        }

        float horizon = rect.Y + rect.Height * 0.58f;
        var cityColors = new[]
        {
            Color.FromArgb(13, 31, 41), Color.FromArgb(16, 39, 49), Color.FromArgb(11, 27, 36)
        };
        float blockWidth = Math.Max(12f, rect.Width / 11f);
        float[] heightFactors = { 0.34f, 0.45f, 0.27f, 0.53f, 0.38f, 0.60f, 0.31f, 0.48f, 0.25f, 0.56f, 0.42f, 0.30f };
        for (int i = 0; i < heightFactors.Length; i++)
        {
            float x = rect.X + i * blockWidth - 4f;
            float h = rect.Height * heightFactors[i] * 0.58f;
            using var block = new SolidBrush(cityColors[i % cityColors.Length]);
            g.FillRectangle(block, x, horizon - h + rect.Height * 0.12f, blockWidth - 3f, h);
        }

        using (var ground = new SolidBrush(Color.FromArgb(9, 25, 33)))
            g.FillRectangle(ground, rect.X, horizon + rect.Height * 0.12f, rect.Width, rect.Bottom);

        float logoSize = Math.Clamp(Math.Min(rect.Width * 0.2f, rect.Height * 0.34f), 38f, 72f);
        float centerX = rect.X + rect.Width * 0.5f;
        float centerY = rect.Y + rect.Height * 0.46f;
        float glow = logoSize * 1.65f;
        using (var glowBrush = new SolidBrush(UiTheme.WithAlpha(UiTheme.Accent, 18)))
            g.FillEllipse(glowBrush, centerX - glow / 2f, centerY - glow / 2f, glow, glow);

        var state = g.Save();
        g.TranslateTransform(centerX, centerY);
        g.RotateTransform(-13f);
        var logoRect = new RectangleF(-logoSize / 2f, -logoSize / 2f, logoSize, logoSize);
        using (var logoPath = UiTheme.RoundedPath(logoRect, logoSize * 0.14f))
        using (var shadowBrush = new SolidBrush(Color.FromArgb(75, 0, 0, 0)))
        using (var logoBrush = new SolidBrush(Color.FromArgb(235, 244, 255)))
        {
            using var shadowPath = UiTheme.RoundedPath(
                new RectangleF(logoRect.X + 4f, logoRect.Y + 5f, logoRect.Width, logoRect.Height),
                logoSize * 0.14f);
            g.FillPath(shadowBrush, shadowPath);
            g.FillPath(logoBrush, logoPath);
        }
        float hole = logoSize * 0.29f;
        var holeRect = new RectangleF(-hole / 2f, -hole / 2f, hole, hole);
        using (var holePath = UiTheme.RoundedPath(holeRect, hole * 0.12f))
        using (var holeBrush = new SolidBrush(Color.FromArgb(17, 39, 51)))
            g.FillPath(holeBrush, holePath);
        g.Restore(state);
    }

    private void DrawBrowserPreview(Graphics g, RectangleF rect)
    {
        using (var background = new LinearGradientBrush(rect,
                   Color.FromArgb(20, 53, 62), Color.FromArgb(9, 21, 28), 90f))
        {
            g.FillRectangle(background, rect);
        }

        float topBarHeight = 30f;
        using (var topBar = new SolidBrush(Color.FromArgb(10, 24, 31)))
            g.FillRectangle(topBar, rect.X, rect.Y, rect.Width, topBarHeight);
        using (var separator = new Pen(Color.FromArgb(27, 56, 67), 1f))
            g.DrawLine(separator, rect.X, rect.Y + topBarHeight, rect.Right, rect.Y + topBarHeight);

        Color[] dots = { Color.FromArgb(255, 108, 99), Color.FromArgb(247, 190, 92), Color.FromArgb(46, 230, 138) };
        for (int i = 0; i < dots.Length; i++)
        {
            using var dot = new SolidBrush(dots[i]);
            g.FillEllipse(dot, rect.X + 10 + i * 10f, rect.Y + 11f, 5.5f, 5.5f);
        }

        var addressRect = new RectangleF(rect.X + 48, rect.Y + 6, Math.Max(40, rect.Width - 58), 18);
        UiTheme.FillRounded(g, addressRect, 9f, Color.FromArgb(15, 37, 46));
        UiTheme.DrawRounded(g, addressRect, 9f, Color.FromArgb(31, 62, 73), 1f);
        UiTheme.DrawIcon(g, AppIcon.Lock, new RectangleF(addressRect.X + 7, addressRect.Y + 4, 10, 10),
            Color.FromArgb(128, 164, 166));
        TextRenderer.DrawText(g, "internal://sandbox", UiTheme.FontTiny, 
            Rectangle.Round(new RectangleF(addressRect.X + 21, addressRect.Y, addressRect.Width - 25, addressRect.Height)),
            Color.FromArgb(137, 164, 166),
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

        float searchWidth = Math.Min(rect.Width * 0.72f, 230f);
        float searchHeight = Math.Clamp(rect.Height * 0.17f, 24f, 34f);
        var searchRect = new RectangleF(rect.X + (rect.Width - searchWidth) / 2f,
            rect.Y + topBarHeight + 16f, searchWidth, searchHeight);
        UiTheme.FillRounded(g, searchRect, searchHeight / 2f, Color.FromArgb(14, 36, 45));
        UiTheme.DrawRounded(g, searchRect, searchHeight / 2f, Color.FromArgb(36, 73, 84), 1f);
        float searchIcon = searchHeight * 0.46f;
        UiTheme.DrawIcon(g, AppIcon.Search,
            new RectangleF(searchRect.X + 11, searchRect.Y + (searchHeight - searchIcon) / 2f, searchIcon, searchIcon),
            Color.FromArgb(137, 170, 170));
        TextRenderer.DrawText(g, "Search the web", UiTheme.FontTiny,
            Rectangle.Round(new RectangleF(searchRect.X + 15 + searchIcon, searchRect.Y, searchRect.Width - searchIcon - 24, searchRect.Height)),
            Color.FromArgb(137, 164, 166),
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

        if (rect.Height >= 150f)
        {
            Color[] tileColors =
            {
                Color.FromArgb(82, 180, 255), Color.FromArgb(255, 108, 99),
                Color.FromArgb(247, 190, 92), Color.FromArgb(46, 230, 138)
            };
            float tileSize = 28f;
            float gap = 12f;
            float totalWidth = tileColors.Length * tileSize + (tileColors.Length - 1) * gap;
            float tilesX = rect.X + (rect.Width - totalWidth) / 2f;
            float tilesY = searchRect.Bottom + 18f;
            for (int i = 0; i < tileColors.Length; i++)
            {
                var tileRect = new RectangleF(tilesX + i * (tileSize + gap), tilesY, tileSize, tileSize);
                UiTheme.FillRounded(g, tileRect, 8f, UiTheme.WithAlpha(tileColors[i], 34));
                UiTheme.DrawRounded(g, tileRect, 8f, UiTheme.WithAlpha(tileColors[i], 72), 1f);
                using var dot = new SolidBrush(UiTheme.WithAlpha(tileColors[i], 205));
                g.FillEllipse(dot, tileRect.X + tileSize * 0.34f, tileRect.Y + tileSize * 0.34f,
                    tileSize * 0.32f, tileSize * 0.32f);
            }
        }

    }

    private void DrawLockedOverlay(Graphics g, RectangleF rect)
    {
        using (var shade = new SolidBrush(Color.FromArgb(174, 7, 15, 20)))
            g.FillRectangle(shade, rect);
        using (var tint = new SolidBrush(Color.FromArgb(22, UiTheme.Danger)))
            g.FillRectangle(tint, rect);

        float badgeSize = 40f;
        float centerX = rect.X + rect.Width / 2f;
        float centerY = rect.Y + rect.Height * 0.42f;
        var badgeRect = new RectangleF(centerX - badgeSize / 2f, centerY - badgeSize / 2f, badgeSize, badgeSize);
        UiTheme.FillRounded(g, badgeRect, 13f, UiTheme.DangerDark);
        UiTheme.DrawRounded(g, badgeRect, 13f, UiTheme.DangerBorder, 1f);
        UiTheme.DrawIcon(g, AppIcon.Lock,
            new RectangleF(badgeRect.X + 10, badgeRect.Y + 10, 20, 20), UiTheme.Danger);

        var captionRect = new Rectangle((int)(rect.X + 8), (int)(badgeRect.Bottom + 6),
            (int)(rect.Width - 16), 20);
        TextRenderer.DrawText(g, "بانتظار VPN", UiTheme.FontTinyBold, captionRect,
            Color.FromArgb(255, 176, 168),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
    }

    private void DrawCallToAction(Graphics g, RectangleF rect)
    {
        if (string.IsNullOrWhiteSpace(_callToAction)) return;
        string caption = _locked ? "Waiting for VPN" : _callToAction;
        Size textSize = UiTheme.Measure(this, caption, UiTheme.FontTinyBold);
        float pillWidth = textSize.Width + 36f;
        float pillHeight = 22f;
        var pillRect = new RectangleF(rect.X + 10, rect.Bottom - pillHeight - 9, pillWidth, pillHeight);
        UiTheme.FillRounded(g, pillRect, pillHeight / 2f, Color.FromArgb(214, 8, 21, 27));
        UiTheme.DrawRounded(g, pillRect, pillHeight / 2f,
            _locked ? UiTheme.DangerBorder : Color.FromArgb(66, 179, 227, 205), 1f);
        Color iconColor = _locked ? UiTheme.Danger
            : _previewKind == PreviewKind.Roblox ? UiTheme.Accent : UiTheme.Info;
        AppIcon icon = _locked ? AppIcon.Lock
            : _previewKind == PreviewKind.Roblox ? AppIcon.Play : AppIcon.Globe;
        UiTheme.DrawIcon(g, icon, new RectangleF(pillRect.X + 8, pillRect.Y + 5, 12, 12), iconColor);
        TextRenderer.DrawText(g, caption, UiTheme.FontTinyBold,
            Rectangle.Round(new RectangleF(pillRect.X + 24, pillRect.Y, pillWidth - 28, pillHeight)),
            Color.FromArgb(212, 232, 226),
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }
}
