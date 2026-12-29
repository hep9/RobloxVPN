using System.Drawing.Drawing2D;

namespace RobloxVpn.Launcher;

internal enum AppIcon
{
    Shield,
    ShieldCheck,
    Check,
    CheckCircle,
    Lock,
    Wifi,
    Globe,
    Cube,
    Grid,
    Gear,
    Play,
    Stop,
    Alert,
    Search,
    Window,
    Monitor,
    Terminal,
    ArrowRight,
    User,
    Menu,
    Power,
    Dot,
    Heart,
    Download,
    Info,
    Folder,
    Upload
}

internal enum UiTone
{
    Info,
    Success,
    Warning,
    Danger,
    Muted
}

internal enum PreviewKind
{
    Roblox,
    Browser
}

/// <summary>Colours, fonts and vector artwork shared by the dark dashboard theme.</summary>
internal static class UiTheme
{
    public static readonly Color Background = Color.FromArgb(9, 17, 22);
    public static readonly Color Sidebar = Color.FromArgb(9, 16, 21);
    public static readonly Color Surface = Color.FromArgb(15, 27, 34);
    public static readonly Color SurfaceRaised = Color.FromArgb(18, 33, 42);
    public static readonly Color SurfaceHover = Color.FromArgb(21, 40, 49);
    public static readonly Color Border = Color.FromArgb(29, 47, 58);
    public static readonly Color BorderSoft = Color.FromArgb(23, 38, 47);

    public static readonly Color Text = Color.FromArgb(232, 243, 239);
    public static readonly Color TextSecondary = Color.FromArgb(158, 178, 182);
    public static readonly Color TextMuted = Color.FromArgb(103, 124, 130);

    public static readonly Color Accent = Color.FromArgb(46, 230, 138);
    public static readonly Color AccentBright = Color.FromArgb(80, 247, 166);
    public static readonly Color AccentDark = Color.FromArgb(15, 44, 34);
    public static readonly Color AccentBorder = Color.FromArgb(29, 90, 65);

    public static readonly Color Danger = Color.FromArgb(255, 108, 99);
    public static readonly Color DangerDark = Color.FromArgb(52, 22, 24);
    public static readonly Color DangerBorder = Color.FromArgb(104, 43, 46);

    public static readonly Color Warning = Color.FromArgb(247, 190, 92);
    public static readonly Color WarningDark = Color.FromArgb(50, 38, 20);
    public static readonly Color WarningBorder = Color.FromArgb(101, 75, 31);

    public static readonly Color Info = Color.FromArgb(82, 180, 255);
    public static readonly Color InfoDark = Color.FromArgb(18, 43, 61);
    public static readonly Color InfoBorder = Color.FromArgb(40, 88, 122);

    public static readonly Font FontBrand = new("Segoe UI", 12f, FontStyle.Bold);
    public static readonly Font FontHeading = new("Segoe UI Semibold", 16f);
    public static readonly Font FontHeadingSub = new("Segoe UI", 8.75f);
    public static readonly Font FontBannerTitle = new("Segoe UI Semibold", 12.25f);
    public static readonly Font FontBannerSub = new("Segoe UI", 9.25f);
    public static readonly Font FontHero = new("Segoe UI", 20f, FontStyle.Bold);
    public static readonly Font FontHeroSub = new("Segoe UI", 9.5f);
    public static readonly Font FontHeroVpn = new("Segoe UI Semibold", 13.5f);
    public static readonly Font FontCardTitle = new("Segoe UI Semibold", 10.5f);
    public static readonly Font FontCardValue = new("Segoe UI Semibold", 10.25f);
    public static readonly Font FontBody = new("Segoe UI", 9.25f);
    public static readonly Font FontSmall = new("Segoe UI", 8.25f);
    public static readonly Font FontSmallSemibold = new("Segoe UI Semibold", 8.75f);
    public static readonly Font FontTiny = new("Segoe UI", 7.5f);
    public static readonly Font FontTinyBold = new("Segoe UI Semibold", 7.4f);
    public static readonly Font FontButton = new("Segoe UI Semibold", 10.25f);
    public static readonly Font FontButtonSmall = new("Segoe UI Semibold", 8.75f);
    public static readonly Font FontButtonSub = new("Segoe UI", 7.6f);
    public static readonly Font FontMono = new("Consolas", 8.25f);

    public const TextFormatFlags SingleLineFlags =
        TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;

    public const TextFormatFlags TextDefaults = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;

    public static Color WithAlpha(Color color, int alpha) =>
        Color.FromArgb(Math.Clamp(alpha, 0, 255), color.R, color.G, color.B);

    public static Color Mix(Color first, Color second, float amount)
    {
        amount = Math.Clamp(amount, 0f, 1f);
        return Color.FromArgb(
            (int)Math.Round(first.R + (second.R - first.R) * amount),
            (int)Math.Round(first.G + (second.G - first.G) * amount),
            (int)Math.Round(first.B + (second.B - first.B) * amount));
    }

    public static Color ToneColor(UiTone tone) => tone switch
    {
        UiTone.Success => Accent,
        UiTone.Warning => Warning,
        UiTone.Danger => Danger,
        UiTone.Info => Info,
        _ => TextMuted
    };

    public static Color ToneDark(UiTone tone) => tone switch
    {
        UiTone.Success => AccentDark,
        UiTone.Warning => WarningDark,
        UiTone.Danger => DangerDark,
        UiTone.Info => InfoDark,
        _ => SurfaceRaised
    };

    public static Color ToneBorder(UiTone tone) => tone switch
    {
        UiTone.Success => AccentBorder,
        UiTone.Warning => WarningBorder,
        UiTone.Danger => DangerBorder,
        UiTone.Info => InfoBorder,
        _ => Border
    };

    public static UiTone ToneFromBool(bool ok, UiTone otherwise = UiTone.Danger) =>
        ok ? UiTone.Success : otherwise;

    public static GraphicsPath RoundedPath(RectangleF rect, float radius)
    {
        float r = Math.Max(0f, Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2f));
        float d = r * 2f;
        var path = new GraphicsPath();
        if (r <= 0.01f)
        {
            path.AddRectangle(rect);
            return path;
        }
        path.AddArc(rect.X, rect.Y, d, d, 180f, 90f);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270f, 90f);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90f, 90f);
        path.CloseFigure();
        return path;
    }

    public static void FillRounded(Graphics g, RectangleF rect, float radius, Color color)
    {
        using var path = RoundedPath(rect, radius);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    public static void FillRounded(Graphics g, RectangleF rect, float radius, Brush brush)
    {
        using var path = RoundedPath(rect, radius);
        g.FillPath(brush, path);
    }

    public static void DrawRounded(Graphics g, RectangleF rect, float radius, Color color, float width = 1f)
    {
        using var path = RoundedPath(rect, radius);
        using var pen = new Pen(color, width);
        g.DrawPath(pen, path);
    }

    public static void DrawPill(
        Graphics g,
        string text,
        Font font,
        RectangleF rect,
        Color fill,
        Color border,
        Color textColor)
    {
        using var path = RoundedPath(rect, rect.Height / 2f);
        using var brush = new SolidBrush(fill);
        using var pen = new Pen(border, 1f);
        g.FillPath(brush, path);
        g.DrawPath(pen, path);
        TextRenderer.DrawText(
            g, text, font, Rectangle.Round(rect), textColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
            TextFormatFlags.EndEllipsis);
    }

    public static void DrawCenteredText(
        Graphics g,
        string text,
        Font font,
        Rectangle bounds,
        Color color,
        TextFormatFlags extra = TextFormatFlags.NoPrefix)
    {
        TextRenderer.DrawText(g, text, font, bounds, color,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPadding | extra);
    }

    public static Size Measure(Control control, string text, Font font)
    {
        return TextRenderer.MeasureText(text, font, new Size(int.MaxValue, int.MaxValue),
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
    }

    public static void DrawIcon(Graphics g, AppIcon icon, RectangleF bounds, Color color, float weight = 1f)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;

        var previousMode = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        float s = Math.Min(bounds.Width, bounds.Height);
        float stroke = Math.Max(1.2f, s * 0.078f * weight);
        using var pen = new Pen(color, stroke)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        using var brush = new SolidBrush(color);
        using var softBrush = new SolidBrush(WithAlpha(color, 36));

        PointF P(float x, float y) => new(bounds.X + x * bounds.Width, bounds.Y + y * bounds.Height);
        PointF[] Points(params (float X, float Y)[] pts) => pts.Select(p => P(p.X, p.Y)).ToArray();
        RectangleF R(float x, float y, float w, float h) =>
            new(bounds.X + x * bounds.Width, bounds.Y + y * bounds.Height, w * bounds.Width, h * bounds.Height);

        switch (icon)
        {
            case AppIcon.Shield:
            case AppIcon.ShieldCheck:
            {
                using var shield = ShieldPath(bounds);
                g.FillPath(softBrush, shield);
                g.DrawPath(pen, shield);
                if (icon == AppIcon.ShieldCheck)
                {
                    g.DrawLines(pen, Points((0.32f, 0.50f), (0.45f, 0.63f), (0.70f, 0.35f)));
                }
                break;
            }
            case AppIcon.Check:
            {
                g.DrawLines(pen, Points((0.15f, 0.53f), (0.40f, 0.76f), (0.85f, 0.25f)));
                break;
            }
            case AppIcon.CheckCircle:
            {
                g.DrawEllipse(pen, R(0.08f, 0.08f, 0.84f, 0.84f));
                g.DrawLines(pen, Points((0.30f, 0.52f), (0.44f, 0.66f), (0.71f, 0.35f)));
                break;
            }
            case AppIcon.Lock:
            {
                using var shackle = new GraphicsPath();
                shackle.AddArc(R(0.29f, 0.07f, 0.42f, 0.52f), 180f, 180f);
                g.DrawPath(pen, shackle);
                g.DrawLine(pen, P(0.29f, 0.33f), P(0.29f, 0.45f));
                g.DrawLine(pen, P(0.71f, 0.33f), P(0.71f, 0.45f));
                var body = R(0.18f, 0.42f, 0.64f, 0.48f);
                using var bodyPath = RoundedPath(body, body.Height * 0.22f);
                g.FillPath(softBrush, bodyPath);
                g.DrawPath(pen, bodyPath);
                g.FillEllipse(brush, R(0.455f, 0.58f, 0.09f, 0.09f));
                g.DrawLine(pen, P(0.50f, 0.65f), P(0.50f, 0.76f));
                break;
            }
            case AppIcon.Wifi:
            {
                float cx = 0.5f, cy = 0.86f;
                float[] radii = { 0.18f, 0.35f, 0.52f };
                foreach (float rad in radii)
                {
                    g.DrawArc(pen,
                        R(cx - rad, cy - rad, rad * 2f, rad * 2f),
                        220f, 100f);
                }
                g.FillEllipse(brush, R(cx - 0.065f, cy - 0.065f, 0.13f, 0.13f));
                break;
            }
            case AppIcon.Globe:
            {
                g.DrawEllipse(pen, R(0.08f, 0.08f, 0.84f, 0.84f));
                g.DrawEllipse(pen, R(0.32f, 0.08f, 0.36f, 0.84f));
                g.DrawLine(pen, P(0.08f, 0.50f), P(0.92f, 0.50f));
                g.DrawArc(pen, R(0.17f, 0.26f, 0.66f, 0.42f), 0f, 180f);
                g.DrawArc(pen, R(0.17f, 0.32f, 0.66f, 0.42f), 180f, 180f);
                break;
            }
            case AppIcon.Cube:
            {
                using var top = new GraphicsPath();
                using var left = new GraphicsPath();
                using var right = new GraphicsPath();
                top.AddPolygon(Points((0.50f, 0.07f), (0.90f, 0.28f), (0.50f, 0.49f), (0.10f, 0.28f)));
                left.AddPolygon(Points((0.10f, 0.28f), (0.50f, 0.49f), (0.50f, 0.94f), (0.10f, 0.73f)));
                right.AddPolygon(Points((0.90f, 0.28f), (0.50f, 0.49f), (0.50f, 0.94f), (0.90f, 0.73f)));
                g.FillPath(softBrush, top);
                g.DrawPath(pen, top);
                g.DrawPath(pen, left);
                g.DrawPath(pen, right);
                break;
            }
            case AppIcon.Grid:
            {
                float[] offsets = { 0.10f, 0.54f };
                foreach (float x in offsets)
                {
                    foreach (float y in offsets)
                    {
                        var cell = R(x, y, 0.36f, 0.36f);
                        using var cellPath = RoundedPath(cell, cell.Width * 0.28f);
                        g.FillPath(softBrush, cellPath);
                        g.DrawPath(pen, cellPath);
                    }
                }
                break;
            }
            case AppIcon.Gear:
            {
                g.DrawEllipse(pen, R(0.15f, 0.15f, 0.70f, 0.70f));
                g.DrawEllipse(pen, R(0.37f, 0.37f, 0.26f, 0.26f));
                for (int i = 0; i < 8; i++)
                {
                    float angle = i * MathF.PI / 4f;
                    float c = MathF.Cos(angle);
                    float sn = MathF.Sin(angle);
                    g.DrawLine(pen, P(0.5f + c * 0.31f, 0.5f + sn * 0.31f),
                        P(0.5f + c * 0.45f, 0.5f + sn * 0.45f));
                }
                break;
            }
            case AppIcon.Play:
            {
                g.FillPolygon(brush, Points((0.29f, 0.15f), (0.87f, 0.50f), (0.29f, 0.85f)));
                break;
            }
            case AppIcon.Stop:
            {
                var block = R(0.21f, 0.21f, 0.58f, 0.58f);
                using var blockPath = RoundedPath(block, block.Width * 0.22f);
                g.FillPath(brush, blockPath);
                break;
            }
            case AppIcon.Alert:
            {
                using var triangle = new GraphicsPath();
                triangle.AddPolygon(Points((0.50f, 0.08f), (0.94f, 0.88f), (0.06f, 0.88f)));
                triangle.CloseFigure();
                g.FillPath(softBrush, triangle);
                g.DrawPath(pen, triangle);
                g.DrawLine(pen, P(0.50f, 0.36f), P(0.50f, 0.61f));
                g.FillEllipse(brush, R(0.455f, 0.69f, 0.09f, 0.09f));
                break;
            }
            case AppIcon.Search:
            {
                g.DrawEllipse(pen, R(0.11f, 0.11f, 0.58f, 0.58f));
                g.DrawLine(pen, P(0.61f, 0.61f), P(0.89f, 0.89f));
                break;
            }
            case AppIcon.Window:
            {
                var window = R(0.09f, 0.14f, 0.82f, 0.72f);
                using var windowPath = RoundedPath(window, window.Width * 0.1f);
                g.DrawPath(pen, windowPath);
                g.DrawLine(pen, P(0.09f, 0.34f), P(0.91f, 0.34f));
                g.FillEllipse(brush, R(0.17f, 0.215f, 0.06f, 0.06f));
                g.FillEllipse(brush, R(0.28f, 0.215f, 0.06f, 0.06f));
                break;
            }
            case AppIcon.Monitor:
            {
                DrawRounded(g, R(0.07f, 0.12f, 0.86f, 0.59f), s * 0.06f, color, stroke);
                g.DrawLine(pen, P(0.50f, 0.71f), P(0.50f, 0.86f));
                g.DrawLine(pen, P(0.30f, 0.86f), P(0.70f, 0.86f));
                break;
            }
            case AppIcon.Terminal:
            {
                var terminal = R(0.08f, 0.14f, 0.84f, 0.72f);
                using var terminalPath = RoundedPath(terminal, terminal.Width * 0.12f);
                g.DrawPath(pen, terminalPath);
                g.DrawLines(pen, Points((0.23f, 0.34f), (0.38f, 0.48f), (0.23f, 0.62f)));
                g.DrawLine(pen, P(0.47f, 0.64f), P(0.70f, 0.64f));
                break;
            }
            case AppIcon.ArrowRight:
            {
                g.DrawLine(pen, P(0.14f, 0.50f), P(0.84f, 0.50f));
                g.DrawLines(pen, Points((0.60f, 0.25f), (0.85f, 0.50f), (0.60f, 0.75f)));
                break;
            }
            case AppIcon.User:
            {
                g.DrawEllipse(pen, R(0.31f, 0.10f, 0.38f, 0.38f));
                g.DrawArc(pen, R(0.14f, 0.54f, 0.72f, 0.54f), 180f, 180f);
                break;
            }
            case AppIcon.Menu:
            {
                g.DrawLine(pen, P(0.14f, 0.28f), P(0.86f, 0.28f));
                g.DrawLine(pen, P(0.14f, 0.50f), P(0.86f, 0.50f));
                g.DrawLine(pen, P(0.14f, 0.72f), P(0.86f, 0.72f));
                break;
            }
            case AppIcon.Power:
            {
                g.DrawArc(pen, R(0.14f, 0.18f, 0.72f, 0.72f), -55f, 290f);
                g.DrawLine(pen, P(0.50f, 0.08f), P(0.50f, 0.50f));
                break;
            }
            case AppIcon.Dot:
            {
                g.FillEllipse(brush, R(0.34f, 0.34f, 0.32f, 0.32f));
                break;
            }
            case AppIcon.Heart:
            {
                using var heart = new GraphicsPath();
                heart.AddBezier(P(0.50f, 0.88f), P(0.18f, 0.64f), P(0.06f, 0.42f), P(0.17f, 0.23f));
                heart.AddBezier(P(0.17f, 0.23f), P(0.28f, 0.06f), P(0.44f, 0.07f), P(0.50f, 0.21f));
                heart.AddBezier(P(0.50f, 0.21f), P(0.56f, 0.07f), P(0.72f, 0.06f), P(0.83f, 0.23f));
                heart.AddBezier(P(0.83f, 0.23f), P(0.94f, 0.42f), P(0.82f, 0.64f), P(0.50f, 0.88f));
                heart.CloseFigure();
                g.FillPath(softBrush, heart);
                g.DrawPath(pen, heart);
                break;
            }
            case AppIcon.Download:
            {
                g.DrawLine(pen, P(0.50f, 0.12f), P(0.50f, 0.63f));
                g.DrawLines(pen, Points((0.29f, 0.43f), (0.50f, 0.64f), (0.71f, 0.43f)));
                g.DrawLine(pen, P(0.18f, 0.86f), P(0.82f, 0.86f));
                break;
            }
            case AppIcon.Info:
            {
                g.DrawEllipse(pen, R(0.08f, 0.08f, 0.84f, 0.84f));
                g.DrawLine(pen, P(0.50f, 0.45f), P(0.50f, 0.72f));
                g.FillEllipse(brush, R(0.455f, 0.25f, 0.09f, 0.09f));
                break;
            }
            case AppIcon.Folder:
            {
                using var folder = new GraphicsPath();
                folder.AddPolygon(Points(
                    (0.08f, 0.26f), (0.38f, 0.26f), (0.48f, 0.38f),
                    (0.92f, 0.38f), (0.92f, 0.82f), (0.08f, 0.82f)));
                folder.CloseFigure();
                g.FillPath(softBrush, folder);
                g.DrawPath(pen, folder);
                break;
            }
            case AppIcon.Upload:
            {
                g.DrawLine(pen, P(0.50f, 0.72f), P(0.50f, 0.16f));
                g.DrawLines(pen, Points((0.29f, 0.37f), (0.50f, 0.15f), (0.71f, 0.37f)));
                g.DrawLine(pen, P(0.18f, 0.86f), P(0.82f, 0.86f));
                break;
            }
        }

        g.SmoothingMode = previousMode;
    }

    private static GraphicsPath ShieldPath(RectangleF bounds)
    {
        PointF P(float x, float y) => new(bounds.X + x * bounds.Width, bounds.Y + y * bounds.Height);
        var path = new GraphicsPath();
        path.AddBezier(P(0.50f, 0.06f), P(0.39f, 0.06f), P(0.25f, 0.10f), P(0.12f, 0.15f));
        path.AddLine(P(0.12f, 0.15f), P(0.12f, 0.45f));
        path.AddBezier(P(0.12f, 0.45f), P(0.12f, 0.68f), P(0.28f, 0.84f), P(0.50f, 0.94f));
        path.AddBezier(P(0.50f, 0.94f), P(0.72f, 0.84f), P(0.88f, 0.68f), P(0.88f, 0.45f));
        path.AddLine(P(0.88f, 0.45f), P(0.88f, 0.15f));
        path.AddBezier(P(0.88f, 0.15f), P(0.75f, 0.10f), P(0.61f, 0.06f), P(0.50f, 0.06f));
        path.CloseFigure();
        return path;
    }
}
