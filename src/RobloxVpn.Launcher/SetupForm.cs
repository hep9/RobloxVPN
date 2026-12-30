using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using RobloxVpn.Core;

namespace RobloxVpn.Launcher;

/// <summary>
/// First-run and repair assistant. Automates everything that can be automated (account,
/// guard service, VPN config normalisation, tunnel service, Roblox download/install) and
/// guides the user through the steps that Windows/Roblox require a human for.
/// </summary>
public sealed class SetupForm : Form
{
    // The setup window shares the dashboard's slate-navy palette so every screen feels
    // like the same product.
    private static readonly Color SetupCanvas = UiTheme.Background;
    private static readonly Color SetupCard = UiTheme.Surface;
    private static readonly Color SetupCardBorder = UiTheme.Border;
    private static readonly Color SetupLogCard = UiTheme.Surface;
    private static readonly Color SetupLogInner = Color.FromArgb(10, 18, 27);
    private static readonly Color SetupLogText = Color.FromArgb(128, 170, 164);
    private static readonly Color SetupLink = Color.FromArgb(104, 184, 170);

    private sealed class StepRow
    {
        public RoundedPanel Panel = new();
        public StepBadge Badge = new();
        public Label Title = new();
        public Label Subtitle = new();
        public Label Status = new();
        public StatusPillView Pill = new();
        public RoundedButton Action = new();
        public IconLink Link1 = new();
        public IconLink Link2 = new();
        public UiTone Tone = UiTone.Muted;
    }

    private readonly bool _standalone;
    private readonly StepRow[] _rows = new StepRow[4];
    private readonly List<Control> _actionControls = new();
    private readonly Label _progressLabel = new();
    private readonly ProgressBar _progressBar = new();
    private readonly IconBadgeView _progressDot = new();
    private readonly SetupProgressView _stepProgress = new();
    private readonly TextBox _log = new();
    private readonly RoundedButton _runButton = new();
    private readonly RoundedButton _refreshButton = new();
    private readonly RoundedButton _updateButton = new();
    private readonly RoundedButton _closeButton = new();
    private readonly Label _headline = new();
    private readonly UiProgress _uiProgress;

    private SetupSnapshot _snapshot = new();
    private bool _busy;
    private bool _loaded;

    public bool LaunchApp { get; private set; }

    public SetupForm(bool standalone = false)
    {
        _standalone = standalone;
        _uiProgress = new UiProgress(this);
        Text = "Roblox VPN — الإعدادات";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        ClientSize = new Size(1108, 856);
        MinimumSize = new Size(1000, 840);
        StartPosition = FormStartPosition.CenterScreen;
        Font = UiTheme.FontBody;
        ForeColor = UiTheme.Text;
        BackColor = SetupCanvas;
        DoubleBuffered = true;

        try
        {
            using var iconStream = typeof(SetupForm).Assembly.GetManifestResourceStream("RobloxVpn.Launcher.app.ico");
            if (iconStream != null) Icon = new Icon(iconStream);
            else Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        }
        catch
        {
            // Keep the default icon.
        }

        BuildUi();
        Load += async (_, _) => await OnLoadAsync();
        FormClosing += OnFormClosing;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            int enabled = 1;
            // Match the dark caption to the setup palette (DWMWA_USE_IMMERSIVE_DARK_MODE).
            if (DwmSetWindowAttribute(Handle, 20, ref enabled, sizeof(int)) != 0)
                DwmSetWindowAttribute(Handle, 19, ref enabled, sizeof(int));
            int captionColor = ColorTranslator.ToWin32(SetupCanvas);
            DwmSetWindowAttribute(Handle, 35, ref captionColor, sizeof(int));
        }
        catch (Exception)
        {
            // The custom theme still works when DWM title-bar styling is unavailable.
        }
    }

    // ------------------------------------------------------------------
    // UI
    // ------------------------------------------------------------------

    private void BuildUi()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            BackColor = SetupCanvas,
            Padding = new Padding(20, 14, 20, 14),
            Margin = new Padding(0)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 76f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 36f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 142f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 54f));
        Controls.Add(root);

        // Header: shield badge + title on the left, step progress summary on the right.
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = SetupCanvas,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 48f));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 252f));
        var badge = new IconBadgeView
        {
            Size = new Size(38, 38),
            Anchor = AnchorStyles.Left | AnchorStyles.Top,
            Margin = new Padding(0, 14, 10, 0),
            Icon = AppIcon.ShieldCheck,
            IconColor = UiTheme.Accent,
            BadgeColor = UiTheme.SurfaceRaised,
            BorderColor = UiTheme.Border,
            BackColor = SetupCanvas,
            CornerRadius = 11
        };
        header.Controls.Add(badge, 0, 0);

        _headline.Text = "إعداد Roblox VPN";
        _headline.Font = UiTheme.FontHeading;
        _headline.ForeColor = UiTheme.Text;
        _headline.Dock = DockStyle.Fill;
        _headline.TextAlign = ContentAlignment.MiddleLeft;
        _headline.AutoEllipsis = true;
        _headline.BackColor = SetupCanvas;
        _headline.Margin = new Padding(0, 6, 8, 0);
        header.Controls.Add(_headline, 1, 0);

        _stepProgress.Total = 4;
        _stepProgress.Completed = 0;
        _stepProgress.BackColor = SetupCanvas;
        _stepProgress.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _stepProgress.Size = new Size(248, 54);
        _stepProgress.Margin = new Padding(0, 10, 0, 0);
        header.Controls.Add(_stepProgress, 2, 0);
        root.Controls.Add(header, 0, 0);

        // Steps.
        var steps = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = SetupCanvas,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        steps.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        for (int i = 0; i < 4; i++) steps.RowStyles.Add(new RowStyle(SizeType.Percent, 25f));

        _rows[0] = CreateRow(1, "التهيئة التلقائية",
            "الحساب المعزول، السر المشفّر، الإعدادات، وخدمة الحارس",
            "تهيئة تلقائية", "Run setup");
        _rows[1] = CreateRow(2, "اتصال VPN (WireGuard)",
            "استيراد ملف .conf من Proton أو أي مزوّد، ثم اختبار النفق",
            "استيراد ملف WireGuard", "Import .conf");
        _rows[2] = CreateRow(3, "تثبيت Roblox",
            "تنزيل مثبّت Roblox الرسمي وتثبيته داخل حساب RobloxEnv",
            "تثبيت Roblox تلقائياً", "Download & install");
        _rows[3] = CreateRow(4, "المتصفح الافتراضي لحساب RobloxEnv (اختياري)",
            "تحديد المتصفح الذي يفتح منه تسجيل دخول Roblox",
            "إعداد المتصفح", "Guided step");
        _rows[1].Link1.Text = "كيف أحصل على ملف VPN؟";
        _rows[1].Link2.Text = "استيراد ملف WireGuard";
        _rows[2].Link1.Text = "تثبيت من ملف محلي...";
        _rows[3].Link1.Text = "لماذا هذه الخطوة اختيارية؟";

        _rows[0].Action.Style = ButtonStyle.AccentOutline;
        _rows[0].Action.Icon = AppIcon.Play;
        _rows[1].Action.Icon = AppIcon.Wifi;
        _rows[2].Action.Icon = AppIcon.Check;
        _rows[3].Action.Icon = AppIcon.Gear;
        _rows[1].Link1.Icon = AppIcon.Globe;
        _rows[1].Link2.Icon = AppIcon.Folder;
        _rows[2].Link1.Icon = AppIcon.Upload;
        _rows[3].Link1.Icon = AppIcon.Info;

        for (int i = 0; i < 4; i++) steps.Controls.Add(_rows[i].Panel, 0, i);
        root.Controls.Add(steps, 0, 1);

        // Readiness line + hidden progress bar (shown while a setup operation runs).
        var progressPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = SetupCanvas,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        progressPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 22f));
        progressPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        progressPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        _progressDot.Size = new Size(16, 16);
        _progressDot.ShowBadge = false;
        _progressDot.Icon = AppIcon.Dot;
        _progressDot.IconColor = UiTheme.Accent;
        _progressDot.BackColor = SetupCanvas;
        _progressDot.Anchor = AnchorStyles.Left;
        _progressDot.Margin = new Padding(0, 0, 6, 0);
        progressPanel.Controls.Add(_progressDot, 0, 0);

        var progressStack = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = SetupCanvas,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        progressStack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        progressStack.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        progressStack.RowStyles.Add(new RowStyle(SizeType.Absolute, 10f));
        _progressLabel.Dock = DockStyle.Fill;
        _progressLabel.Font = UiTheme.FontSmallSemibold;
        _progressLabel.ForeColor = UiTheme.TextSecondary;
        _progressLabel.TextAlign = ContentAlignment.MiddleLeft;
        _progressLabel.AutoEllipsis = true;
        _progressLabel.BackColor = SetupCanvas;
        _progressLabel.Text = "جارٍ الفحص...";
        progressStack.Controls.Add(_progressLabel, 0, 0);
        _progressBar.Dock = DockStyle.Fill;
        _progressBar.Style = ProgressBarStyle.Continuous;
        _progressBar.Visible = false;
        _progressBar.Margin = new Padding(0, 2, 0, 0);
        progressStack.Controls.Add(_progressBar, 0, 1);
        progressPanel.Controls.Add(progressStack, 1, 0);
        root.Controls.Add(progressPanel, 0, 2);

        // Log card.
        var logCard = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            FillColor = SetupLogCard,
            BorderColor = SetupCardBorder,
            CornerRadius = 16,
            Padding = new Padding(14, 10, 14, 12),
            Margin = new Padding(0, 0, 0, 10)
        };
        var logLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = SetupLogCard,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        logLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        logLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 22f));
        logLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        var logHeader = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = SetupLogCard,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        logHeader.Controls.Add(new IconBadgeView
        {
            Size = new Size(18, 18),
            ShowBadge = false,
            Icon = AppIcon.Terminal,
            IconColor = UiTheme.TextSecondary,
            BackColor = SetupLogCard,
            Margin = new Padding(0, 1, 6, 0)
        });
        logHeader.Controls.Add(new Label
        {
            Text = "سجل خطوات الإعداد",
            AutoSize = true,
            Font = UiTheme.FontSmallSemibold,
            ForeColor = UiTheme.Text,
            BackColor = SetupLogCard,
            Margin = new Padding(0)
        });
        logHeader.Controls.Add(new Label
        {
            Text = "Setup log",
            AutoSize = true,
            Font = UiTheme.FontTiny,
            ForeColor = UiTheme.TextMuted,
            BackColor = SetupLogCard,
            Margin = new Padding(6, 4, 0, 0)
        });
        logLayout.Controls.Add(logHeader, 0, 0);

        _log.Multiline = true;
        _log.ReadOnly = true;
        _log.ScrollBars = ScrollBars.Vertical;
        _log.Dock = DockStyle.Fill;
        _log.BackColor = SetupLogInner;
        _log.ForeColor = SetupLogText;
        _log.Font = UiTheme.FontMono;
        _log.BorderStyle = BorderStyle.None;
        _log.WordWrap = true;
        _log.TabStop = false;
        _log.Margin = new Padding(0, 8, 0, 0);
        _log.HandleCreated += (_, _) =>
        {
            try { SetWindowTheme(_log.Handle, "DarkMode_Explorer", null); } catch { }
        };
        logLayout.Controls.Add(_log, 0, 1);
        logCard.Controls.Add(logLayout);
        root.Controls.Add(logCard, 0, 3);

        // Footer buttons.
        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = SetupCanvas,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 168f));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 108f));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 240f));
        footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        // Small update button tucked into the bottom-left corner.
        var updateHolder = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = SetupCanvas,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        updateHolder.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        updateHolder.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        updateHolder.RowStyles.Add(new RowStyle(SizeType.Absolute, 30f));
        _updateButton.Style = ButtonStyle.Secondary;
        _updateButton.Icon = AppIcon.Download;
        _updateButton.Text = "تحديث";
        _updateButton.Font = UiTheme.FontTinyBold;
        _updateButton.CornerRadius = 9;
        _updateButton.Size = new Size(100, 28);
        _updateButton.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
        _updateButton.Margin = new Padding(0);
        updateHolder.Controls.Add(_updateButton, 0, 1);
        footer.Controls.Add(updateHolder, 0, 0);

        _refreshButton.Style = ButtonStyle.Secondary;
        _refreshButton.Text = "إعادة الفحص";
        _refreshButton.SubText = "Check again";
        _refreshButton.Font = UiTheme.FontButtonSmall;
        _refreshButton.SubFont = UiTheme.FontTiny;
        _refreshButton.CornerRadius = 12;
        _refreshButton.Dock = DockStyle.Fill;
        _refreshButton.Margin = new Padding(0, 2, 8, 2);
        footer.Controls.Add(_refreshButton, 1, 0);

        _closeButton.Style = ButtonStyle.Ghost;
        _closeButton.Text = "إغلاق";
        _closeButton.Font = UiTheme.FontButtonSmall;
        _closeButton.CornerRadius = 12;
        _closeButton.Dock = DockStyle.Fill;
        _closeButton.Margin = new Padding(0, 2, 8, 2);
        footer.Controls.Add(_closeButton, 2, 0);

        _runButton.Style = ButtonStyle.AccentSolid;
        _runButton.Icon = AppIcon.ArrowRight;
        _runButton.IconOnRight = true;
        _runButton.Text = _standalone ? "تشغيل Roblox VPN" : "حسناً — رجوع";
        _runButton.SubText = _standalone ? "Open dashboard" : "Back";
        _runButton.Font = UiTheme.FontButton;
        _runButton.SubFont = UiTheme.FontTiny;
        _runButton.CornerRadius = 13;
        _runButton.Dock = DockStyle.Fill;
        _runButton.Margin = new Padding(0, 2, 0, 2);
        footer.Controls.Add(_runButton, 3, 0);
        root.Controls.Add(footer, 0, 4);

        WireEvents();
    }

    private StepRow CreateRow(int number, string title, string subtitle, string actionText, string actionSub)
    {
        var row = new StepRow();
        row.Panel = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            FillColor = SetupCard,
            BorderColor = SetupCardBorder,
            CornerRadius = 18,
            Padding = new Padding(18, 8, 16, 8),
            Margin = new Padding(0, 0, 0, 10)
        };
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = SetupCard,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 54f));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 314f));

        row.Badge.Number = number;
        row.Badge.BackColor = SetupCard;
        row.Badge.Size = new Size(34, 34);
        row.Badge.Anchor = AnchorStyles.Left | AnchorStyles.Top;
        row.Badge.Margin = new Padding(0, 4, 8, 0);
        layout.Controls.Add(row.Badge, 0, 0);

        var stack = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = SetupCard,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        stack.RowStyles.Add(new RowStyle(SizeType.Absolute, 28f));
        stack.RowStyles.Add(new RowStyle(SizeType.Absolute, 19f));
        stack.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        row.Title.Text = title;
        row.Title.Dock = DockStyle.Fill;
        row.Title.TextAlign = ContentAlignment.MiddleLeft;
        row.Title.AutoEllipsis = true;
        row.Title.Font = UiTheme.FontCardTitle;
        row.Title.ForeColor = UiTheme.Text;
        row.Title.BackColor = SetupCard;
        row.Title.Margin = new Padding(0);
        stack.Controls.Add(row.Title, 0, 0);

        row.Subtitle.Text = subtitle;
        row.Subtitle.Dock = DockStyle.Fill;
        row.Subtitle.TextAlign = ContentAlignment.MiddleLeft;
        row.Subtitle.AutoEllipsis = true;
        row.Subtitle.Font = UiTheme.FontSmall;
        row.Subtitle.ForeColor = UiTheme.TextMuted;
        row.Subtitle.BackColor = SetupCard;
        row.Subtitle.Margin = new Padding(0);
        stack.Controls.Add(row.Subtitle, 0, 1);

        row.Status.Text = "جارٍ الفحص...";
        row.Status.Dock = DockStyle.Fill;
        row.Status.TextAlign = ContentAlignment.MiddleLeft;
        row.Status.AutoEllipsis = true;
        row.Status.Font = UiTheme.FontSmallSemibold;
        row.Status.ForeColor = UiTheme.Info;
        row.Status.BackColor = SetupCard;
        row.Status.Margin = new Padding(0, 2, 0, 0);
        stack.Controls.Add(row.Status, 0, 2);
        layout.Controls.Add(stack, 1, 0);

        var actions = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 2,
            BackColor = SetupCard,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 104f));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        actions.RowStyles.Add(new RowStyle(SizeType.Absolute, 44f));
        actions.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        row.Pill = new StatusPillView
        {
            Size = new Size(100, 26),
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            BackColor = SetupCard,
            Margin = new Padding(0, 9, 4, 0),
            PillText = "فحص"
        };
        actions.Controls.Add(row.Pill, 0, 0);

        row.Action.Style = ButtonStyle.Secondary;
        row.Action.Text = actionText;
        row.Action.SubText = actionSub;
        row.Action.Font = UiTheme.FontButton;
        row.Action.SubFont = UiTheme.FontButtonSub;
        row.Action.IconOnRight = true;
        row.Action.CornerRadius = 12;
        row.Action.Dock = DockStyle.Fill;
        row.Action.Margin = new Padding(8, 0, 0, 0);
        actions.Controls.Add(row.Action, 1, 0);

        var links = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = SetupCard,
            Margin = new Padding(0, 2, 0, 0),
            Padding = new Padding(0)
        };
        links.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        links.RowStyles.Add(new RowStyle(SizeType.Absolute, 19f));
        links.RowStyles.Add(new RowStyle(SizeType.Absolute, 19f));
        row.Link1 = CreateLink(AppIcon.Info);
        row.Link2 = CreateLink(AppIcon.Info);
        row.Link2.Visible = false;
        links.Controls.Add(row.Link1, 0, 0);
        links.Controls.Add(row.Link2, 0, 1);
        actions.Controls.Add(links, 0, 1);
        actions.SetColumnSpan(links, 2);
        layout.Controls.Add(actions, 2, 0);

        row.Panel.Controls.Add(layout);
        _actionControls.Add(row.Link1);
        _actionControls.Add(row.Link2);
        return row;
    }

    private static IconLink CreateLink(AppIcon icon)
    {
        return new IconLink
        {
            Icon = icon,
            Text = "",
            BackColor = SetupCard,
            LinkColor = SetupLink,
            Font = UiTheme.FontSmall,
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
            TabStop = true
        };
    }

    private void WireEvents()
    {
        _rows[0].Action.Click += async (_, _) => await ProvisionAsync();
        _rows[1].Action.Click += async (_, _) =>
        {
            if (_snapshot.VpnConfigPresent && _snapshot.VpnConfigValid) await TestVpnAsync();
            else await ImportVpnAsync();
        };
        _rows[1].Link1.Click += (_, _) => ShowVpnGuide();
        _rows[1].Link2.Click += async (_, _) => await ImportVpnAsync();
        _rows[2].Action.Click += async (_, _) => await InstallRobloxAsync(null);
        _rows[2].Link1.Click += async (_, _) => await InstallRobloxFromFileAsync();
        _rows[3].Action.Click += async (_, _) => await AssociationFlowAsync();
        _rows[3].Link1.Click += (_, _) => ShowAssociationInfo();

        _updateButton.Click += (_, _) => ShowUpdateDialog();
        _refreshButton.Click += async (_, _) => await RefreshAsync();
        _closeButton.Click += (_, _) => Close();
        _runButton.Click += (_, _) => FinishAndLaunch();

        // The action buttons are in the "actions" column; add the main buttons last so they
        // participate in busy-state disabling too.
        foreach (var row in _rows) _actionControls.Add(row.Action);
    }

    // ------------------------------------------------------------------
    // Load / refresh
    // ------------------------------------------------------------------

    private async Task OnLoadAsync()
    {
        if (_loaded) return;
        _loaded = true;
        AppendLog("Setup assistant ready.");
        await RefreshAsync();
        if (!_snapshot.ReadyToPlay || !_snapshot.GuardRunning)
        {
            // Automatic provisioning is idempotent and safe to run on every first-run/repair.
            // It also starts a stopped guard, whose startup recovery re-locks RobloxEnv.
            await ProvisionAsync();
        }
        await RefreshUpdateBadgeAsync();
    }

    private async Task RefreshUpdateBadgeAsync()
    {
        if (IsDisposed) return;
        try
        {
            var settings = AppSettings.Load();
            var candidate = await UpdateService.FindAvailableAsync(settings);
            if (IsDisposed) return;
            if (candidate != null)
            {
                _updateButton.Text = "تحديث متاح";
                _updateButton.Style = ButtonStyle.Secondary;
                _updateButton.ShowBadge = true;
            }
            else
            {
                _updateButton.Text = "تحديث";
                _updateButton.Style = ButtonStyle.Secondary;
                _updateButton.ShowBadge = false;
            }
        }
        catch
        {
            // Update discovery must never block the setup assistant.
        }
    }

    private async Task RefreshAsync()
    {
        try
        {
            _snapshot = await Task.Run(() => SetupService.GetSnapshot());
            _progressDot.IconColor = _snapshot.ReadyToPlay ? UiTheme.Accent : UiTheme.Warning;
            _progressDot.Invalidate();
            UpdateRows();
            if (!_busy)
                _progressLabel.Text = (_snapshot.ReadyToPlay
                    ? "الإعداد مكتمل — التطبيق جاهز للتشغيل"
                    : "أكمل الخطوات الناقصة أدناه") +
                    " · آخر فحص " + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            AppendLog("Status checked.");
        }
        catch (Exception ex)
        {
            AppendLog("Status check failed: " + ex.Message);
        }
    }

    private void UpdateRows()
    {
        var s = _snapshot;

        // 0 - provisioning.
        bool provisionReady = s.SettingsPresent && s.AccountExists && s.SecretReadable && s.GuardInstalled && s.GuardRunning;
        if (provisionReady)
            SetRow(0, "جاهزة · الحساب والسر والإعدادات والحارس تعمل", UiTone.Success, "مكتمل");
        else if (s.GuardInstalled && !s.GuardRunning)
            SetRow(0, "الحارس متوقف — اضغط التهيئة التلقائية لإصلاحه", UiTone.Warning, "متوقف");
        else
            SetRow(0, "تحتاج تهيئة — الحساب/السر/الإعدادات/الحارس غير مكتملة", UiTone.Warning, "ناقص");

        // 1 - VPN.
        bool vpnReady = s.VpnConfigPresent && s.VpnConfigValid && s.TunnelServiceInstalled;
        if (vpnReady)
        {
            SetRow(1, "جاهز · ملف WireGuard مستورد وخدمة النفق موجودة", UiTone.Success, "مكتمل");
            _rows[1].Action.Text = "اختبار الاتصال";
            _rows[1].Action.SubText = "Test VPN";
            _rows[1].Link2.Visible = true;
        }
        else if (s.VpnConfigPresent && s.VpnConfigValid)
        {
            SetRow(1, "الملف جاهز — خدمة النفق ستُنشأ تلقائياً عند الاختبار", UiTone.Warning, "مطلوب");
            _rows[1].Action.Text = "اختبار الاتصال";
            _rows[1].Action.SubText = "Test VPN";
            _rows[1].Link2.Visible = true;
        }
        else if (s.VpnConfigPresent)
        {
            SetRow(1, "الملف غير صالح: " + (s.VpnConfigMessage ?? "تحقق من الملف"), UiTone.Warning, "غير صالح");
            _rows[1].Action.Text = "استيراد ملف WireGuard";
            _rows[1].Action.SubText = "Import .conf";
            _rows[1].Link2.Visible = false;
        }
        else
        {
            SetRow(1, "لم يُستورد ملف VPN بعد — اضغط \"كيف أحصل على ملف VPN؟\" للشرح", UiTone.Warning, "مطلوب");
            _rows[1].Action.Text = "استيراد ملف WireGuard";
            _rows[1].Action.SubText = "Import .conf";
            _rows[1].Link2.Visible = false;
        }

        // 2 - Roblox.
        if (s.RobloxInstalled)
        {
            SetRow(2, "مثبّت لحساب RobloxEnv", UiTone.Success, "مثبت");
            _rows[2].Action.Text = "إعادة تثبيت Roblox";
            _rows[2].Action.SubText = "Reinstall";
            _rows[2].Action.Enabled = true;
        }
        else
        {
            SetRow(2, "غير مثبّت — التثبيت تلقائي داخل حساب RobloxEnv", UiTone.Warning, "مطلوب");
            _rows[2].Action.Text = "تثبيت Roblox تلقائياً";
            _rows[2].Action.SubText = "Download & install";
        }

        // 3 - default browser (optional).
        if (!s.BrowserInstalled)
            SetRow(3, "المتصفح الداخلي غير موجود — أعد تثبيت التطبيق", UiTone.Danger, "غير متوفر");
        else if (s.AssociationsConfigured)
            SetRow(3, "المتصفح الداخلي هو الافتراضي لحساب RobloxEnv", UiTone.Success, "مفعّل");
        else
            SetRow(3, "اختياري — إن لم يُضبط، يفتح تسجيل الدخول في متصفح الحساب (Edge) ضمن نفس العزل", UiTone.Info, "اختياري");

        int completed = 0;
        if (_rows[0].Tone == UiTone.Success) completed++;
        if (_rows[1].Tone == UiTone.Success) completed++;
        if (_rows[2].Tone == UiTone.Success) completed++;
        if (s.BrowserInstalled) completed++;
        _stepProgress.Completed = completed;

        if (!_busy)
        {
            // Restore enabled state for rows that can be clicked again.
            foreach (var row in _rows) row.Action.Enabled = true;
            _rows[2].Action.Enabled = true;
            foreach (var link in new[] { _rows[1].Link1, _rows[1].Link2, _rows[2].Link1, _rows[3].Link1 })
                link.Enabled = true;
            _runButton.Enabled = true;
            _refreshButton.Enabled = true;
            _closeButton.Enabled = true;
        }
    }

    private void SetRow(int index, string status, UiTone tone, string? pillText = null)
    {
        var row = _rows[index];
        row.Tone = tone;
        row.Status.Text = status;
        row.Status.ForeColor = tone == UiTone.Success
            ? Color.FromArgb(104, 190, 164)
            : UiTheme.ToneColor(tone);
        row.Badge.Tone = tone;
        row.Pill.PillText = pillText ?? tone switch
        {
            UiTone.Success => "مكتمل",
            UiTone.Warning => "ناقص",
            UiTone.Danger => "خطأ",
            UiTone.Info => "اختياري",
            _ => "فحص"
        };
        row.Pill.Tone = tone;
        row.Pill.ShowIcon = tone != UiTone.Muted;
        // Every row keeps the same neutral outline; the pill text and the status line carry
        // the state colour, so no card is surrounded by a coloured glow.
        row.Panel.BorderColor = SetupCardBorder;
    }

    // ------------------------------------------------------------------
    // Operations
    // ------------------------------------------------------------------

    private async Task ProvisionAsync()
    {
        var outcome = await RunBusyAsync("جارٍ التهيئة التلقائية (الحساب، الأسرار، الخدمة)...",
            async () => await SetupService.ProvisionAsync(_uiProgress));
        if (outcome == null) return;
        AppendLog("Automatic setup: " + outcome.Message);
        await RefreshAsync();
        if (!outcome.Ok) ShowInfo("التهيئة التلقائية", outcome.Message, MessageBoxIcon.Warning);
    }

    private async Task ImportVpnAsync()
    {
        if (_busy) return;
        using var dialog = new OpenFileDialog
        {
            Title = "اختر ملف WireGuard (.conf)",
            Filter = "WireGuard config (*.conf)|*.conf|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        var imported = await RunBusyAsync("جارٍ استيراد إعداد VPN...",
            async () => await SetupService.ImportVpnConfigAsync(dialog.FileName, _uiProgress));
        if (imported == null) return;
        AppendLog("VPN import: " + imported.Message);
        await RefreshAsync();
        if (!imported.Ok)
        {
            ShowInfo("استيراد إعداد VPN", imported.Message, MessageBoxIcon.Warning);
            return;
        }

        var answer = MessageBox.Show(this,
            "تم استيراد إعداد VPN وضبط إعداداته تلقائياً (AllowedIPs مقسّم، DNS وKeepalive).\n\n" +
            "هل تريد اختبار الاتصال الآن؟ سيتم تشغيل النفق مؤقتاً والتحقق من أن الخروج ليس في دولة محظورة.",
            "اختبار VPN", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer == DialogResult.Yes) await TestVpnAsync();
    }

    private async Task TestVpnAsync()
    {
        var outcome = await RunBusyAsync("جارٍ اختبار اتصال VPN...",
            async () => await SetupService.TestVpnAsync(_uiProgress));
        if (outcome == null) return;
        AppendLog("VPN test: " + outcome.Message);
        await RefreshAsync();
        if (outcome.Ok)
        {
            bool robloxMissing = !_snapshot.RobloxInstalled;
            string text = "تم التحقق من اتصال VPN.\n\n" + outcome.Message;
            if (robloxMissing)
            {
                text += "\n\nRoblox غير مثبت بعد. هل تريد تنزيله وتثبيته الآن تلقائياً؟";
                var answer = MessageBox.Show(this, text, "VPN جاهز", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                if (answer == DialogResult.Yes) await InstallRobloxAsync(null);
                return;
            }
            ShowInfo("VPN جاهز", text, MessageBoxIcon.Information);
        }
        else
        {
            ShowInfo("فشل اختبار VPN", outcome.Message, MessageBoxIcon.Warning);
        }
    }

    private async Task InstallRobloxAsync(string? localInstaller)
    {
        var outcome = await RunBusyAsync(
            "جارٍ تنزيل/تثبيت Roblox داخل حساب RobloxEnv. إن ظهرت نافذة المثبّت اضغط Install وانتظر...",
            async () => await SetupService.InstallRobloxAsync(localInstaller, _uiProgress, force: true));
        if (outcome == null) return;
        AppendLog("Roblox install: " + outcome.Message);
        await RefreshAsync();
        if (!outcome.Ok)
            ShowInfo("تثبيت Roblox", outcome.Message, MessageBoxIcon.Warning);
    }

    private async Task InstallRobloxFromFileAsync()
    {
        if (_busy) return;
        using var dialog = new OpenFileDialog
        {
            Title = "اختر RobloxPlayerInstaller.exe",
            Filter = "Roblox installer (RobloxPlayerInstaller.exe)|RobloxPlayerInstaller.exe|Executables (*.exe)|*.exe",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        await InstallRobloxAsync(dialog.FileName);
    }

    private async Task AssociationFlowAsync()
    {
        if (_busy) return;
        var confirm = MessageBox.Show(this,
            "سيتم إيقاف الحارس مؤقتاً وتفعيل حساب RobloxEnv بكلمة مرور مؤقتة.\n\n" +
            "ثم تستخدم \"تبديل المستخدم\" في Windows (لا تسجيل الخروج) لتسجيل الدخول إلى RobloxEnv، " +
            "وتضبط \"Roblox Isolated Browser\" كمتصفح افتراضي لـ HTTP/HTTPS، ثم ترجع وتضغط زر الإنهاء هنا.\n\n" +
            "هذه الخطوة اختيارية: إن تخطيتها سيفتح تسجيل الدخول في المتصفح الافتراضي لحساب RobloxEnv (عادة Edge) " +
            "وهو معزول بنفس عزل الشبكة.\n\n" +
            "تنبيه: خلال هذه الخطوة الحماية متوقفة مؤقتاً والتطبيق يعطّل تشغيل Roblox التلقائي في حساب RobloxEnv؛ " +
            "لا تشغّل Roblox هنا، اضبط المتصفح فقط ثم ارجع وأكمل فوراً.\n\nمتابعة؟",
            "إعداد المتصفح الافتراضي", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (confirm != DialogResult.Yes) return;

        var begun = await RunBusyAsync("جارٍ تحضير حساب RobloxEnv للخطوة التفاعلية...",
            async () => await SetupService.BeginBrowserAssociationAsync(_uiProgress));
        if (begun == null) return;
        if (!begun.Ok)
        {
            AppendLog("Association setup: " + begun.Message);
            ShowInfo("إعداد المتصفح", begun.Message, MessageBoxIcon.Warning);
            await RefreshAsync();
            return;
        }
        try
        {
            using var guide = new AssociationGuideDialog(begun.TemporaryPassword ?? "");
            guide.ShowDialog(this);
        }
        finally
        {
            var completed = await RunBusyAsync("جارٍ إعادة تأمين الحساب وتشغيل الحارس...",
                async () => await SetupService.CompleteBrowserAssociationAsync(_uiProgress));
            if (completed != null)
            {
                AppendLog("Association setup restored: " + completed.Message);
                if (!completed.Ok) ShowInfo("إعداد المتصفح", completed.Message, MessageBoxIcon.Warning);
            }
            await RefreshAsync();

            // If the VPN is ready, confirm the association inside a real short protected
            // session so the checklist shows an accurate result.
            if (_snapshot.VpnConfigValid && _snapshot.VpnConfigPresent)
            {
                var verified = await RunBusyAsync("جارٍ التحقق من المتصفح داخل جلسة محمية قصيرة...",
                    async () => await SetupService.VerifyAssociationAsync(_uiProgress));
                if (verified != null)
                {
                    AppendLog("Association verification: " + verified.Message);
                    if (!verified.Ok) ShowInfo("التحقق من المتصفح", verified.Message, MessageBoxIcon.Information);
                }
                await RefreshAsync();
            }
        }
    }

    private void ShowVpnGuide()
    {
        string body =
            "كيف تحصل على ملف WireGuard من Proton VPN؟\n" +
            "الخطة المجانية تكفي. أي مزوّد WireGuard آخر يعمل بنفس الطريقة.\n\n" +
            "1) سجّل الدخول ثم افتح صفحة WireGuard configuration\n" +
            "   account.protonvpn.com  →  Downloads  →  WireGuard configuration\n\n" +
            "2) \"Give a name to the config to be generated\"\n" +
            "   اكتب اسماً واضحاً للملف، مثال: RobloxVPN\n\n" +
            "3) \"Select platform\"\n" +
            "   اختر: Windows\n\n" +
            "4) \"Select VPN options\"\n" +
            "   اتركها كما هي: VPN Accelerator مفعّل، و NAT-PMP (Port Forwarding) غير مفعّل\n\n" +
            "5) \"Select a server to connect to\"\n" +
            "   تأكد أن الخادم بعيد عن دول الخليج؛ مثلاً اختر US-FREE#79\n" +
            "   من قسم \"Free server configs\" (وليس تلقائياً حسب موقعك)\n" +
            "   ثم اضغط: Create\n\n" +
            "6) نزّل ملف .conf الناتج\n" +
            "   مثال: RobloxVPN-US-FREE-79.conf\n\n" +
            "7) ارجع إلى هذه النافذة واضغط \"استيراد ملف WireGuard\"\n" +
            "   واختر الملف الذي نزّلته.\n\n" +
            "ملاحظة: إن فشل اختبار الاتصال، أنشئ ملفاً جديداً من خادم آخر وأعد الاستيراد.\n" +
            "تنبيه: لا تشارك ملف .conf مع أحد؛ فهو يحتوي مفتاحك الخاص.";
        using var guide = new GuideDialog("الحصول على ملف VPN", body,
            "فتح موقع Proton VPN", "https://account.protonvpn.com/downloads");
        guide.ShowDialog(this);
    }

    private void ShowAssociationInfo()
    {
        string body =
            "لماذا هذه الخطوة اختيارية؟\n\n" +
            "• Roblox يفتح صفحة تسجيل الدخول في المتصفح الافتراضي الخاص بحساب RobloxEnv.\n" +
            "• إن ضبطت \"Roblox Isolated Browser\" كافتراضي، يتم تسجيل الدخول داخل المتصفح الداخلي.\n" +
            "• إن لم تضبطه، سيستخدم الحساب Edge (أو المتصفح المثبت) داخل حساب RobloxEnv، " +
            "وهو محمي بنفس عزل الشبكة (WFP) لأن العزل مرتبط بالحساب لا بالتطبيق.\n" +
            "• Windows يمنع البرامج من تغيير المتصفح الافتراضي برمجياً (حماية UCPD)، " +
            "لذلك هذه الخطوة الوحيدة التي تحتاج تسجيل دخول مؤقت لحساب RobloxEnv.\n\n" +
            "لا يقوم التطبيق أبداً بتغيير متصفح حسابك الأساسي.";
        using var guide = new GuideDialog("المتصفح الافتراضي", body, null, null);
        guide.ShowDialog(this);
    }

    private async void ShowUpdateDialog()
    {
        if (_busy) return;
        try
        {
            var settings = AppSettings.Load();
            using var dialog = new UpdateDialog(settings, stopProtection: async () =>
            {
                try
                {
                    string password = SecretStore.ReadEnvironmentPassword();
                    var orchestrator = new ProtectionOrchestrator(settings, password);
                    var outcome = await orchestrator.StopEnvironmentAsync();
                    return (outcome.Ok, outcome.Message);
                }
                catch (Exception ex)
                {
                    return (false, ex.Message);
                }
            });
            dialog.ShowDialog(this);
            await RefreshUpdateBadgeAsync();
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ShowInfo("تحديث البرنامج", ex.Message, MessageBoxIcon.Warning);
        }
    }

    private void FinishAndLaunch()
    {
        if (_busy) return;
        if (!_snapshot.ReadyToPlay)
        {
            string missing = string.Join("\n • ", _snapshot.Issues);
            string text = "ما زالت هناك خطوات ناقصة:\n\n" +
                          (string.IsNullOrWhiteSpace(missing) ? " • أكمل خطوات الإعداد" : " • " + missing) +
                          "\n\nيمكنك إغلاق هذه النافذة والعودة إليها لاحقاً من زر \"الإعدادات\" في التطبيق.";
            ShowInfo("الإعداد غير مكتمل", text, MessageBoxIcon.Warning);
            return;
        }
        LaunchApp = true;
        Close();
    }

    // ------------------------------------------------------------------
    // Busy / progress / logging
    // ------------------------------------------------------------------

    private async Task<T?> RunBusyAsync<T>(string label, Func<Task<T>> action) where T : class
    {
        if (_busy) return null;
        SetBusy(true, label);
        try
        {
            return await action();
        }
        catch (Exception ex)
        {
            AppendLog("Error: " + ex.Message);
            ShowInfo("Roblox VPN", ex.Message, MessageBoxIcon.Error);
            return null;
        }
        finally
        {
            SetBusy(false, null);
        }
    }

    private void SetBusy(bool busy, string? label)
    {
        _busy = busy;
        if (!string.IsNullOrWhiteSpace(label)) _progressLabel.Text = label;
        _progressBar.Visible = busy;
        _progressBar.Style = busy ? ProgressBarStyle.Marquee : ProgressBarStyle.Continuous;
        _progressBar.MarqueeAnimationSpeed = busy ? 30 : 0;
        if (!busy) _progressBar.Value = 0;

        foreach (var row in _rows) row.Action.Enabled = !busy;
        foreach (var control in _actionControls) control.Enabled = !busy;
        _runButton.Enabled = !busy;
        _refreshButton.Enabled = !busy;
        _updateButton.Enabled = !busy;
        _closeButton.Enabled = !busy;
        if (!busy && _loaded) UpdateRows();
        Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
    }

    private void OnProgress(SetupProgress progress)
    {
        if (IsDisposed) return;
        if (!string.IsNullOrWhiteSpace(progress.Message)) _progressLabel.Text = progress.Message;
    }

    private void AppendLog(string message)
    {
        if (IsDisposed) return;
        string line = $"[{DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture)}] {message}{Environment.NewLine}";
        if (_log.InvokeRequired)
        {
            try { _log.BeginInvoke(() => _log.AppendText(line)); } catch { }
            return;
        }
        _log.AppendText(line);
        if (_log.TextLength > 40000) _log.Text = _log.Text[^20000..];
    }

    private void ShowInfo(string title, string text, MessageBoxIcon icon)
    {
        if (IsDisposed) return;
        MessageBox.Show(this, text, title, MessageBoxButtons.OK, icon);
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_busy)
        {
            e.Cancel = true;
            MessageBox.Show(this, "هناك عملية جارية. انتظر انتهاءها قبل إغلاق النافذة.",
                "Roblox VPN Setup", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private sealed class UiProgress : IProgress<SetupProgress>
    {
        private readonly SetupForm _form;
        public UiProgress(SetupForm form) => _form = form;

        public void Report(SetupProgress value)
        {
            if (_form.IsDisposed) return;
            try
            {
                if (_form.InvokeRequired) _form.BeginInvoke(() => _form.OnProgress(value));
                else _form.OnProgress(value);
            }
            catch
            {
                // Progress updates must never break setup.
            }
        }
    }

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string? subAppName, string? subIdList);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
