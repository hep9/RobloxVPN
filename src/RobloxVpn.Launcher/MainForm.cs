using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using RobloxVpn.Core;

namespace RobloxVpn.Launcher;

public sealed class MainForm : Form
{
    private readonly AppSettings? _settings;
    private readonly ProtectionOrchestrator? _orchestrator;
    private readonly string? _fatal;

    private readonly SectionHeadingView _header = new()
    {
        Dock = DockStyle.Fill,
        ShowSubtitle = false,
        Margin = new Padding(0)
    };
    private readonly RoundedButton _donateButton = new()
    {
        Style = ButtonStyle.DonateSubtle,
        Icon = AppIcon.Heart,
        Text = "مساهمة تقديرية إلى صاحب المشروع",
        SubText = "دعم اختياري",
        Font = UiTheme.FontButtonSmall,
        SubFont = UiTheme.FontTiny,
        CornerRadius = 12,
        Height = 44,
        Width = 274
    };

    private readonly RoundedButton _verifyButton = new()
    {
        Style = ButtonStyle.Secondary,
        Icon = AppIcon.Refresh,
        Text = "تحقق من الحماية",
        SubText = "Verify Protection",
        Font = UiTheme.FontButtonSmall,
        SubFont = UiTheme.FontTiny,
        CornerRadius = 12,
        Height = 44,
        Width = 176
    };

    private readonly NavItem _navProtection = new()
    {
        Title = "VPN والحماية",
        Subtitle = "Verify protection",
        Icon = AppIcon.ShieldCheck,
        BadgeText = "...",
        BadgeTone = UiTone.Info,
        Selected = true,
        Dock = DockStyle.Fill,
        Margin = new Padding(10, 4, 10, 4)
    };

    private readonly NavItem _navRoblox = new()
    {
        Title = "Roblox",
        Subtitle = "Start Roblox",
        Icon = AppIcon.Cube,
        BadgeText = "...",
        BadgeTone = UiTone.Info,
        Dock = DockStyle.Fill,
        Margin = new Padding(10, 4, 10, 4)
    };

    private readonly NavItem _navBrowser = new()
    {
        Title = "المتصفح",
        Subtitle = "Open browser",
        Icon = AppIcon.Globe,
        BadgeText = "...",
        BadgeTone = UiTone.Info,
        Dock = DockStyle.Fill,
        Margin = new Padding(10, 4, 10, 4)
    };

    private readonly NavItem _navStop = new()
    {
        Title = "إيقاف البيئة",
        Subtitle = "Stop apps",
        Icon = AppIcon.Stop,
        BadgeTone = UiTone.Info,
        Dock = DockStyle.Fill,
        Margin = new Padding(10, 4, 10, 4)
    };

    private readonly NavItem _navSettings = new()
    {
        Title = "الإعدادات",
        Subtitle = "Initial setup",
        Icon = AppIcon.Gear,
        Dock = DockStyle.Fill,
        Margin = new Padding(10, 4, 10, 4)
    };

    // Small, unobtrusive update button in the bottom-left corner of the dashboard.
    private readonly RoundedButton _updateButton = new()
    {
        Style = ButtonStyle.Secondary,
        Icon = AppIcon.Download,
        Text = "تحديث",
        Font = UiTheme.FontTinyBold,
        CornerRadius = 9,
        Height = 30,
        Width = 100,
        Margin = new Padding(0)
    };

    private readonly AppCard _robloxCard = new()
    {
        Title = "Roblox",
        Subtitle = "Official Roblox client",
        Icon = AppIcon.Cube,
        PreviewKind = PreviewKind.Roblox,
        StatusText = "...",
        StatusTone = UiTone.Info,
        CallToAction = "Launch",
        Dock = DockStyle.Fill,
        Margin = new Padding(0, 0, 0, 5)
    };

    private readonly AppCard _browserCard = new()
    {
        Title = "Lite Web Browser",
        Subtitle = "Internal WebView2",
        Icon = AppIcon.Globe,
        PreviewKind = PreviewKind.Browser,
        StatusText = "...",
        StatusTone = UiTone.Info,
        CallToAction = "Open",
        Dock = DockStyle.Fill,
        Margin = new Padding(0, 5, 0, 0)
    };

    private readonly HeroCard _hero = new() { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 8, 0) };
    private readonly StatusCard _environmentCard = new()
    {
        Title = "حالة البيئة",
        Value = "جارٍ الفحص...",
        Icon = AppIcon.Monitor,
        Tone = UiTone.Info,
        Dock = DockStyle.Fill,
        Margin = new Padding(0, 0, 0, 8)
    };
    private readonly StatusCard _networkCard = new()
    {
        Title = "حالة الشبكة",
        Value = "جارٍ الفحص...",
        Icon = AppIcon.Wifi,
        Tone = UiTone.Info,
        Dock = DockStyle.Fill,
        Margin = new Padding(0, 0, 0, 8)
    };
    private readonly StatusCard _killSwitchCard = new()
    {
        Title = "عزل بيئة RobloxEnv",
        Value = "جارٍ الفحص...",
        Icon = AppIcon.ShieldCheck,
        Tone = UiTone.Info,
        Dock = DockStyle.Fill,
        Margin = new Padding(0, 0, 0, 8)
    };
    private readonly PolicyCard _policyCard = new()
    {
        Title = "قاعدة الحماية",
        Subtitle = "قاعدة الإغلاق الآمن",
        Body = "لا حماية تعني لا إنترنت للبيئة المعزولة.\nالعزل خاص بحساب البيئة فقط، ولا يمس إنترنت جهازك أو شبكتك المحلية.\nالاتصال المباشر للبيئة ممنوع.",
        Tone = UiTone.Warning,
        Dock = DockStyle.Fill,
        Margin = new Padding(0)
    };

    private readonly TextBox _log = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 5000 };
    private readonly ToolTip _toolTip = new()
    {
        AutoPopDelay = 12000,
        InitialDelay = 350,
        ReshowDelay = 150,
        ShowAlways = true
    };

    private bool _busy;
    private bool _refreshing;
    private bool _closingApproved;
    private bool _actionsAvailable;
    private bool _routeProtected;
    private int _ticks;
    private bool _updateCheckRunning;
    private bool _updatePromptOpen;
    private bool _setupOpen;

    private bool _lastVpnVerified;
    private string? _lastColo;
    private string? _lastLocation;
    private bool? _lastWarp;
    private ProtectionStatus? _lastStatus;

    private readonly int _ownerPid;
    private readonly DateTime _ownerStartUtc;
    private readonly System.Threading.Timer _heartbeatTimer;

    private bool _sessionActive;
    private DateTime _sessionStartedUtc;
    private bool _sessionSawApp;
    private DateTime _sessionLastAppSeenUtc;

    public MainForm()
    {
        Text = $"{AppInfo.ProductName} {AppInfo.Version} — Isolated Sandbox";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        ClientSize = new Size(1264, 760);
        MinimumSize = new Size(1120, 780);
        StartPosition = FormStartPosition.CenterScreen;
        Font = UiTheme.FontBody;
        ForeColor = UiTheme.Text;
        BackColor = UiTheme.Background;
        DoubleBuffered = true;

        try
        {
            using var iconStream = typeof(MainForm).Assembly.GetManifestResourceStream("RobloxVpn.Launcher.app.ico");
            if (iconStream != null)
                Icon = new Icon(iconStream);
            else
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        }
        catch
        {
            // Keep the default icon when the embedded artwork is unavailable.
        }

        try
        {
            _settings = AppSettings.Load();
            string password = SecretStore.ReadEnvironmentPassword();
            _orchestrator = new ProtectionOrchestrator(_settings, password);
        }
        catch (Exception ex)
        {
            _fatal = ex.Message;
        }

        _actionsAvailable = _orchestrator != null && _fatal == null;

        _ownerPid = Environment.ProcessId;
        _ownerStartUtc = OwnerProcess.GetCurrentStartUtc();
        _heartbeatTimer = new System.Threading.Timer(_ =>
        {
            try { OwnerHeartbeat.Write(_ownerPid, _ownerStartUtc); } catch { }
        }, null, 500, 2000);

        BuildUi();
        WireActions();

        if (_fatal != null)
            ShowFatalState();
        else
        {
            SetLoadingState();
            AppendLog("Launcher ready. Checking guard, VPN, per-account isolation and environment state...");
        }

        SetBusy(false);

        Load += async (_, _) =>
        {
            // Heal a stopped guard (for example after setup was interrupted mid-way): the
            // guard's startup recovery re-disables RobloxEnv and clears stale isolation.
            try { await SetupService.StartGuardAsync(); } catch { }
            await RefreshAsync(true, true);
            await CheckForUpdateAsync(notify: true);
        };
        FormClosing += OnFormClosing;
        FormClosed += (_, _) =>
        {
            _toolTip.Dispose();
            _heartbeatTimer.Dispose();
            OwnerHeartbeat.Delete(_ownerPid);
        };
        _timer.Tick += async (_, _) => await TimerTickAsync();
        if (_fatal == null)
            _timer.Start();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            int enabled = 1;
            // DWMWA_USE_IMMERSIVE_DARK_MODE (20 on current Windows 11, 19 on older builds).
            if (DwmSetWindowAttribute(Handle, 20, ref enabled, sizeof(int)) != 0)
                DwmSetWindowAttribute(Handle, 19, ref enabled, sizeof(int));
            int captionColor = ColorTranslator.ToWin32(UiTheme.Background);
            DwmSetWindowAttribute(Handle, 35, ref captionColor, sizeof(int));
        }
        catch (Exception)
        {
            // The custom theme still works when DWM title-bar styling is unavailable.
        }
    }

    private void BuildUi()
    {
        _header.Title = "جارٍ التحقق من الحماية";
        _header.Subtitle = "Checking protection status";
        _header.DotColor = UiTheme.Info;

        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = UiTheme.Background,
            Margin = new Padding(0),
            Padding = new Padding(14, 14, 14, 14)
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 224f));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        var sidebar = BuildSidebar();
        body.Controls.Add(sidebar, 0, 0);

        var main = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = UiTheme.Background,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        main.RowStyles.Add(new RowStyle(SizeType.Absolute, 60f));
        main.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        main.RowStyles.Add(new RowStyle(SizeType.Absolute, 124f));
        body.Controls.Add(main, 1, 0);

        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = UiTheme.Background,
            Margin = new Padding(0, 0, 0, 6),
            Padding = new Padding(0)
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 282f));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 184f));

        _header.Margin = new Padding(0, 2, 8, 0);
        header.Controls.Add(_header, 0, 0);

        _donateButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _donateButton.Margin = new Padding(0, 2, 6, 0);
        header.Controls.Add(_donateButton, 1, 0);

        _verifyButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _verifyButton.Margin = new Padding(0, 2, 0, 0);
        header.Controls.Add(_verifyButton, 2, 0);
        main.Controls.Add(header, 0, 0);

        var cards = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = UiTheme.Background,
            Margin = new Padding(0, 0, 0, 10),
            Padding = new Padding(0)
        };
        cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36.5f));
        cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 39.5f));
        cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 24f));
        cards.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        main.Controls.Add(cards, 0, 1);

        var apps = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = UiTheme.Background,
            Margin = new Padding(0, 0, 8, 0),
            Padding = new Padding(0)
        };
        apps.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        apps.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
        apps.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
        apps.Controls.Add(_robloxCard, 0, 0);
        apps.Controls.Add(_browserCard, 0, 1);
        cards.Controls.Add(apps, 0, 0);

        cards.Controls.Add(_hero, 1, 0);

        var right = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = UiTheme.Background,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 88f));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 88f));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 88f));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        right.Controls.Add(_environmentCard, 0, 0);
        right.Controls.Add(_networkCard, 0, 1);
        right.Controls.Add(_killSwitchCard, 0, 2);
        right.Controls.Add(_policyCard, 0, 3);
        cards.Controls.Add(right, 2, 0);

        main.Controls.Add(BuildLogCard(), 0, 2);
        Controls.Add(body);
    }

    private Control BuildSidebar()
    {
        var sidebar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 8,
            BackColor = UiTheme.Sidebar,
            Margin = new Padding(0, 0, 10, 0),
            Padding = new Padding(0)
        };
        sidebar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        sidebar.RowStyles.Add(new RowStyle(SizeType.Absolute, 78f));
        for (int i = 0; i < 4; i++)
            sidebar.RowStyles.Add(new RowStyle(SizeType.Absolute, 60f));
        sidebar.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        sidebar.RowStyles.Add(new RowStyle(SizeType.Absolute, 60f));
        sidebar.RowStyles.Add(new RowStyle(SizeType.Absolute, 40f));
        sidebar.Paint += (_, e) =>
        {
            using var line = new Pen(UiTheme.BorderSoft, 1f);
            e.Graphics.DrawLine(line, sidebar.Width - 1, 0, sidebar.Width - 1, sidebar.Height);
        };

        var brand = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.Sidebar,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        // Brand mark: the owner-approved ROshield logo. Keeps the old cube badge only as a
        // fallback if the embedded icon resource cannot be read.
        Control brandBadge;
        Bitmap? brandLogo = LoadEmbeddedAppIcon(40);
        if (brandLogo != null)
        {
            brandBadge = new PictureBox
            {
                Location = new Point(15, 18),
                Size = new Size(40, 40),
                BackColor = UiTheme.Sidebar,
                SizeMode = PictureBoxSizeMode.Zoom,
                Image = brandLogo
            };
        }
        else
        {
            brandBadge = new IconBadgeView
            {
                Location = new Point(15, 18),
                Size = new Size(40, 40),
                Icon = AppIcon.Cube,
                IconColor = UiTheme.Info,
                BadgeColor = UiTheme.SurfaceRaised,
                BorderColor = UiTheme.Border,
                BackColor = UiTheme.Sidebar,
                CornerRadius = 12
            };
        }
        var brandTitle = new Label
        {
            Text = AppInfo.ProductName,
            AutoSize = true,
            Font = UiTheme.FontBrand,
            ForeColor = UiTheme.Text,
            BackColor = UiTheme.Sidebar,
            Location = new Point(64, 15)
        };
        var brandSub = new Label
        {
            Text = "ISOLATED SANDBOX",
            AutoSize = true,
            Font = UiTheme.FontTinyBold,
            ForeColor = UiTheme.TextMuted,
            BackColor = UiTheme.Sidebar,
            Location = new Point(65, 40)
        };
        brand.Controls.Add(brandBadge);
        brand.Controls.Add(brandTitle);
        brand.Controls.Add(brandSub);
        sidebar.Controls.Add(brand, 0, 0);

        sidebar.Controls.Add(_navProtection, 0, 1);
        sidebar.Controls.Add(_navRoblox, 0, 2);
        sidebar.Controls.Add(_navBrowser, 0, 3);
        sidebar.Controls.Add(_navStop, 0, 4);
        sidebar.Controls.Add(_navSettings, 0, 6);

        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = UiTheme.Sidebar,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 104f));
        footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        footer.Controls.Add(new Label
        {
            Text = AppInfo.Version,
            AutoSize = false,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = UiTheme.FontTiny,
            ForeColor = UiTheme.TextMuted,
            BackColor = UiTheme.Sidebar,
            Padding = new Padding(18, 0, 0, 0),
            Margin = new Padding(0)
        }, 0, 0);
        _updateButton.Dock = DockStyle.Fill;
        _updateButton.Margin = new Padding(0, 4, 12, 4);
        footer.Controls.Add(_updateButton, 1, 0);
        sidebar.Controls.Add(footer, 0, 7);

        return sidebar;
    }

    private Control BuildLogCard()
    {
        var logCard = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            FillColor = UiTheme.Surface,
            BorderColor = UiTheme.Border,
            CornerRadius = 16,
            Padding = new Padding(14, 10, 14, 12),
            Margin = new Padding(0)
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = UiTheme.Surface,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 22f));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 1,
            BackColor = UiTheme.Surface,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        var titleRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = UiTheme.Surface,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        titleRow.Controls.Add(new IconBadgeView
        {
            Size = new Size(18, 18),
            ShowBadge = false,
            Icon = AppIcon.Terminal,
            IconColor = UiTheme.TextSecondary,
            BackColor = UiTheme.Surface,
            Margin = new Padding(0, 1, 6, 0)
        });
        titleRow.Controls.Add(new Label
        {
            Text = "سجل النشاط",
            AutoSize = true,
            Font = UiTheme.FontSmallSemibold,
            ForeColor = UiTheme.Text,
            BackColor = UiTheme.Surface,
            Margin = new Padding(0, 0, 0, 0)
        });
        titleRow.Controls.Add(new Label
        {
            Text = "Activity log",
            AutoSize = true,
            Font = UiTheme.FontTiny,
            ForeColor = UiTheme.TextMuted,
            BackColor = UiTheme.Surface,
            Margin = new Padding(6, 4, 0, 0)
        });
        header.Controls.Add(titleRow, 0, 0);

        layout.Controls.Add(header, 0, 0);

        _log.Multiline = true;
        _log.ReadOnly = true;
        _log.ScrollBars = ScrollBars.Vertical;
        _log.Dock = DockStyle.Fill;
        _log.BackColor = Color.FromArgb(10, 18, 27);
        _log.ForeColor = Color.FromArgb(146, 164, 180);
        _log.Font = UiTheme.FontMono;
        _log.BorderStyle = BorderStyle.None;
        _log.WordWrap = true;
        _log.ShortcutsEnabled = true;
        _log.TabStop = false;
        _log.Margin = new Padding(0, 8, 0, 0);
        _log.HandleCreated += (_, _) =>
        {
            try { SetWindowTheme(_log.Handle, "DarkMode_Explorer", null); } catch { }
        };
        layout.Controls.Add(_log, 0, 1);

        logCard.Controls.Add(layout);
        return logCard;
    }

    private void WireActions()
    {
        // The big hero button starts ONLY the VPN tunnel + RobloxEnv isolation. It never
        // launches Roblox. Roblox is launched from the Roblox card / sidebar buttons, which
        // stay locked until the guard reports a verified protected session.
        Task<ActionOutcome> StartProtectionAsync() => _orchestrator!.EnsureProtectedAsync();

        Task<ActionOutcome> StartRobloxAsync() =>
            _orchestrator!.StartRobloxAsync(onProtectionActive: protection =>
                PostToUi(() => ShowProtectedStartingState(protection)),
                onProgress: message => PostToUi(() => AppendLog(message)));

        _hero.PrimaryButton.Click += async (_, _) =>
            await RunProtectedActionAsync("Start protection", StartProtectionAsync, startSession: true, vpnOnly: true);

        // Sidebar shortcuts and app tiles only act while a verified protected route is active.
        // Before that they are visually locked and disabled, so a click can never start a
        // session (or wait on a tunnel handshake) in the unprotected state.
        _robloxCard.Click += async (_, _) => await RunProtectedActionAsync("Start Roblox", StartRobloxAsync, startSession: true, requireProtected: true);
        _navRoblox.Click += async (_, _) => await RunProtectedActionAsync("Start Roblox", StartRobloxAsync, startSession: true, requireProtected: true);

        _browserCard.Click += async (_, _) => await RunProtectedActionAsync("Open Browser", () => _orchestrator!.OpenBrowserAsync(), startSession: true, requireProtected: true);
        _navBrowser.Click += async (_, _) => await RunProtectedActionAsync("Open Browser", () => _orchestrator!.OpenBrowserAsync(), startSession: true, requireProtected: true);

        _navStop.Click += async (_, _) => await RunProtectedActionAsync("Stop Environment",
            () => _orchestrator!.StopEnvironmentAsync(), endSession: true);
        _navSettings.Click += (_, _) => ShowSetupWizard();
        _donateButton.Click += (_, _) => ShowSupportDialog();
        _updateButton.Click += async (_, _) => await ShowUpdateDialogAsync(notify: false);
        _verifyButton.Click += async (_, _) => await VerifyAsync();
        _navProtection.Click += async (_, _) => await VerifyAsync();

        _toolTip.SetToolTip(_hero.PrimaryButton, "Start the VPN and per-account isolation for RobloxEnv only. Use the Roblox tile or sidebar to launch Roblox after protection is active.");
        _toolTip.SetToolTip(_robloxCard, "Start official Roblox inside the isolated environment.");
        _toolTip.SetToolTip(_navRoblox, "Start official Roblox inside the isolated environment.");
        _toolTip.SetToolTip(_browserCard, "Open the internal WebView2 browser.");
        _toolTip.SetToolTip(_navBrowser, "Open the internal WebView2 browser.");
        _toolTip.SetToolTip(_navStop, "Stop Roblox and the browser, remove the isolation and stop the VPN. Host internet is never blocked.");
        _toolTip.SetToolTip(_navProtection, "Re-check per-account isolation, VPN, browser association and Roblox installation.");
        _toolTip.SetToolTip(_verifyButton, "Re-check per-account isolation, VPN, browser association and Roblox installation.");
        _toolTip.SetToolTip(_navSettings, "Open the setup / repair wizard (VPN config, Roblox install, browser association).");
        _toolTip.SetToolTip(_donateButton, "مساهمة تقديرية اختيارية لدعم تطوير المشروع عبر كوفي (Ko-fi).");
        _toolTip.SetToolTip(_updateButton,
            "التحقق من وجود تحديث جديد وتثبيته. إذا كانت الحماية مفعّلة نطلب موافقتك على إيقافها مؤقتاً قبل التثبيت.");
    }

    private void SetLoadingState()
    {
        _header.Title = "جارٍ التحقق من الحماية";
        _header.TitleColor = UiTheme.Text;
        _header.Subtitle = "Checking protection status";
        _header.DotColor = UiTheme.Info;

        _hero.Tone = UiTone.Info;
        _hero.Icon = AppIcon.Shield;
        _hero.Headline = "جارٍ التحقق";
        _hero.Caption = "Checking protection";
        _hero.VpnHeadline = "VPN";
        _hero.VpnCaption = "Probing tunnel and egress";
        _hero.DetailText = "One moment...";
        _hero.KillSwitchText = "جارٍ فحص عزل بيئة RobloxEnv";
        _hero.KillSwitchOn = false;
        _hero.PrimaryButton.Text = "تشغيل الحماية";
        _hero.PrimaryButton.SubText = "Start protection";

        _environmentCard.Tone = UiTone.Info;
        _environmentCard.Value = "جارٍ الفحص...";
        _environmentCard.Subtitle = "";
        _networkCard.Tone = UiTone.Info;
        _networkCard.Value = "جارٍ الفحص...";
        _networkCard.Subtitle = "";
        _killSwitchCard.Tone = UiTone.Info;
        _killSwitchCard.Value = "جارٍ الفحص...";
        _killSwitchCard.Subtitle = "";
        _policyCard.Tone = UiTone.Danger;

        _routeProtected = false;
        _robloxCard.StatusTone = UiTone.Info;
        _robloxCard.StatusText = "...";
        _robloxCard.Locked = true;
        _browserCard.StatusTone = UiTone.Info;
        _browserCard.StatusText = "...";
        _browserCard.Locked = true;

        _navProtection.BadgeText = "...";
        _navProtection.BadgeTone = UiTone.Info;
        _navProtection.HighlightTone = UiTone.Info;
        _navRoblox.BadgeText = "...";
        _navRoblox.BadgeTone = UiTone.Info;
        _navBrowser.BadgeText = "...";
        _navBrowser.BadgeTone = UiTone.Info;
        _navStop.BadgeText = "";
    }

    /// <summary>
    /// Shown the instant a protected start begins. Arming the tunnel takes several seconds;
    /// leaving the previous "Protection Disarmed · VPN disconnected" dashboard on screen made
    /// it look like the main button had started Roblox without a VPN.
    /// </summary>
    private void SetArmingState()
    {
        if (IsDisposed) return;

        _header.Title = "جارٍ تشغيل الحماية";
        _header.Subtitle = "Protection starting · connecting VPN and applying RobloxEnv isolation";
        _header.TitleColor = UiTheme.Text;
        _header.DotColor = UiTheme.Info;

        _hero.Tone = UiTone.Info;
        _hero.Icon = AppIcon.Shield;
        _hero.Headline = "جارٍ التأمين";
        _hero.Caption = "Arming protection";
        _hero.VpnHeadline = "VPN";
        _hero.VpnCaption = "جارٍ الاتصال والتحقق...";
        _hero.DetailText = "Please wait...";
        _hero.KillSwitchText = "جارٍ تفعيل عزل RobloxEnv";
        _hero.KillSwitchOn = false;
        _hero.PrimaryButton.Text = "جارٍ تشغيل الحماية...";
        _hero.PrimaryButton.SubText = "Starting protection";

        _environmentCard.Tone = UiTone.Info;
        _environmentCard.Value = "قيد التجهيز";
        _environmentCard.Subtitle = "";
        _networkCard.Tone = UiTone.Info;
        _networkCard.Value = "جارٍ الاتصال";
        _networkCard.Subtitle = "";
        _killSwitchCard.Tone = UiTone.Info;
        _killSwitchCard.Value = "قيد التفعيل";
        _killSwitchCard.Subtitle = "";
        _policyCard.Tone = UiTone.Danger;

        _routeProtected = false;
        _robloxCard.Locked = true;
        _robloxCard.StatusTone = UiTone.Info;
        _robloxCard.StatusText = "...";
        _browserCard.Locked = true;
        _browserCard.StatusTone = UiTone.Info;
        _browserCard.StatusText = "...";

        _navProtection.BadgeText = "...";
        _navProtection.BadgeTone = UiTone.Info;
        _navProtection.HighlightTone = UiTone.Info;
        _navRoblox.BadgeText = "...";
        _navRoblox.BadgeTone = UiTone.Info;
        _navBrowser.BadgeText = "...";
        _navBrowser.BadgeTone = UiTone.Info;
        _navStop.BadgeText = "";

        UpdateActionAvailability();
    }

    /// <summary>
    /// Called from the orchestrator the moment the guard reports a verified session, before
    /// the Roblox process is launched. Keeps the dashboard honest while Roblox is starting.
    /// </summary>
    private void ShowProtectedStartingState(ActionOutcome protection)
    {
        if (IsDisposed) return;
        bool vpnReady = protection.Vpn?.Ready == true;
        if (protection.Vpn != null)
        {
            _lastVpnVerified = vpnReady;
            if (!string.IsNullOrWhiteSpace(protection.Vpn.Colo)) _lastColo = protection.Vpn.Colo;
            if (!string.IsNullOrWhiteSpace(protection.Vpn.Location)) _lastLocation = protection.Vpn.Location;
            _lastWarp = protection.Vpn.Warp;
        }

        UiTone tone = vpnReady ? UiTone.Success : UiTone.Info;
        _header.Title = "الحماية مفعّلة — جارٍ تشغيل Roblox";
        _header.Subtitle = "Protection active · launching Roblox";
        _header.TitleColor = UiTheme.Text;
        _header.DotColor = UiTheme.ToneColor(tone);

        _hero.Tone = tone;
        _hero.Icon = vpnReady ? AppIcon.ShieldCheck : AppIcon.Shield;
        _hero.Headline = "جارٍ تشغيل Roblox";
        _hero.Caption = "Launching Roblox";
        _hero.VpnHeadline = vpnReady ? "VPN متصل" : "VPN قيد التحقق";
        _hero.VpnCaption = vpnReady ? "Connected · VPN Verified" : "Checking protection...";
        _hero.DetailText = vpnReady ? BuildEgressDetail() : "Please wait...";
        _hero.KillSwitchText = "عزل RobloxEnv مفعّل — إنترنت جهازك غير متأثر";
        _hero.KillSwitchOn = vpnReady;
        _hero.PrimaryButton.Text = "الحماية مفعّلة";
        _hero.PrimaryButton.SubText = "Protection active";

        _environmentCard.Tone = tone;
        _environmentCard.Value = "قيد التشغيل";
        _environmentCard.Subtitle = "";
        _networkCard.Tone = vpnReady ? UiTone.Success : UiTone.Info;
        _networkCard.Value = vpnReady ? "نفق VPN مشفر" : "قيد الاتصال";
        _networkCard.Subtitle = vpnReady ? BuildEgressDetail(shortForm: true) : "";
        _killSwitchCard.Tone = vpnReady ? UiTone.Success : UiTone.Info;
        _killSwitchCard.Value = vpnReady ? "مفعّل ونشط" : "قيد التفعيل";
        _killSwitchCard.Subtitle = "حساب RobloxEnv فقط";
        _policyCard.Tone = UiTone.Danger;

        _routeProtected = vpnReady;
        _robloxCard.Locked = !vpnReady;
        _robloxCard.StatusTone = tone;
        _robloxCard.StatusText = "جارٍ التشغيل";
        _navProtection.Icon = vpnReady ? AppIcon.ShieldCheck : AppIcon.Lock;
        _navProtection.BadgeText = vpnReady ? "متصل" : "...";
        _navProtection.BadgeTone = tone;
        _navProtection.HighlightTone = tone;
        _navRoblox.BadgeText = "جارٍ التشغيل";
        _navRoblox.BadgeTone = UiTone.Info;
        _navBrowser.BadgeText = "جاهز";
        _navBrowser.BadgeTone = vpnReady ? UiTone.Success : UiTone.Info;
        _navStop.BadgeText = "";

        AppendLog("Start Roblox: protection active" +
                  (vpnReady ? " (VPN verified)" : "") + "; launching Roblox...");
        UpdateActionAvailability();
    }

    private void PostToUi(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(action); } catch { }
    }

    private void ShowFatalState()
    {
        AppendLog("FATAL: " + _fatal);
        _header.Title = "الحماية غير متاحة";
        _header.TitleColor = UiTheme.Danger;
        _header.Subtitle = "Configuration error · actions disabled";
        _header.DotColor = UiTheme.Danger;

        _hero.Tone = UiTone.Danger;
        _hero.Icon = AppIcon.Alert;
        _hero.Headline = "غير متاح";
        _hero.Caption = "Unavailable";
        _hero.VpnHeadline = "VPN";
        _hero.VpnCaption = "Configuration missing";
        _hero.DetailText = "";
        _hero.KillSwitchText = "تعذّر قراءة إعدادات الحماية";
        _hero.KillSwitchOn = false;
        _hero.PrimaryButton.Text = "تشغيل الحماية";
        _hero.PrimaryButton.SubText = "Start protection";

        _environmentCard.Tone = UiTone.Danger;
        _environmentCard.Value = "غير متاحة";
        _environmentCard.Subtitle = "Configuration error";
        _networkCard.Tone = UiTone.Danger;
        _networkCard.Value = "غير متاح";
        _networkCard.Subtitle = "Configuration error";
        _killSwitchCard.Tone = UiTone.Danger;
        _killSwitchCard.Value = "غير متاح";
        _killSwitchCard.Subtitle = "Configuration error";
        _policyCard.Tone = UiTone.Danger;

        _routeProtected = false;
        _robloxCard.StatusTone = UiTone.Danger;
        _robloxCard.StatusText = "غير متاح";
        _robloxCard.Locked = true;
        _browserCard.StatusTone = UiTone.Danger;
        _browserCard.StatusText = "غير متاح";
        _browserCard.Locked = true;
        _navProtection.BadgeText = "خطأ";
        _navProtection.BadgeTone = UiTone.Danger;
        _navProtection.HighlightTone = UiTone.Danger;
        _navRoblox.BadgeText = "خطأ";
        _navRoblox.BadgeTone = UiTone.Danger;
        _navBrowser.BadgeText = "خطأ";
        _navBrowser.BadgeTone = UiTone.Danger;
        _navStop.BadgeText = "";
    }

    private async Task TimerTickAsync()
    {
        if (_busy || _refreshing || _closingApproved) return;
        _ticks++;
        // The full association check is deliberately infrequent; lightweight turns only
        // check the guard, tunnel and process state so the UI never queues slow scans.
        bool full = _ticks % 6 == 0;
        await RefreshAsync(full, full);
        if (_sessionActive && !_busy && !_refreshing && !_closingApproved)
            await CheckSessionLivenessAsync();
        // Fail closed: any environment process that is still alive while the guard reports
        // no active protection must be swept immediately, not left running unprotected.
        if (!_busy && !_refreshing && !_closingApproved &&
            _lastStatus is { KillSwitchArmed: false, EnvironmentProcessCount: > 0 })
        {
            await StopUnprotectedEnvironmentAsync();
            return;
        }
        // Keep the update button state fresh even while protection is active (silent check);
        // the popup notification itself is still limited to the idle state.
        if (!_busy && !_refreshing && !_sessionActive && !_closingApproved && _ticks % 12 == 0)
            await CheckForUpdateAsync(notify: _lastStatus is not { KillSwitchArmed: true });
    }

    private async Task StopUnprotectedEnvironmentAsync()
    {
        if (_orchestrator == null || _busy || _refreshing || _closingApproved) return;
        SetBusy(true);
        try
        {
            AppendLog("Unprotected environment app detected — stopping it...");
            var result = await _orchestrator.StopEnvironmentAsync();
            AppendLog("Unprotected environment stopped: " + result.Message);
        }
        catch (Exception ex)
        {
            AppendLog("Automatic stop failed: " + ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
        await RefreshAsync(probe: true, checkAssociations: true);
    }

    private async Task CheckSessionLivenessAsync()
    {
        if (_orchestrator == null || _lastStatus == null) return;
        if (!_lastStatus.KillSwitchArmed)
        {
            _sessionActive = false;
            return;
        }

        if (_lastStatus.EnvironmentProcessCount > 0)
        {
            _sessionSawApp = true;
            _sessionLastAppSeenUtc = DateTime.UtcNow;
            return;
        }

        DateTime now = DateTime.UtcNow;
        bool stop = _sessionSawApp
            ? now - _sessionLastAppSeenUtc > TimeSpan.FromSeconds(5)
            : now - _sessionStartedUtc > TimeSpan.FromSeconds(45);
        if (!stop) return;

        _sessionActive = false;
        SetBusy(true);
        try
        {
            var result = await _orchestrator.StopEnvironmentAsync();
            AppendLog("Environment closed: " + result.Message);
        }
        catch (Exception ex)
        {
            AppendLog("Automatic stop failed: " + ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
        await RefreshAsync(probe: true, checkAssociations: true);
    }

    private async Task RefreshAsync(bool probe, bool checkAssociations)
    {
        if (_orchestrator == null || _refreshing) return;
        _refreshing = true;
        try
        {
            var status = await _orchestrator.GetStatusAsync(probe, checkAssociations);
            _lastStatus = status;
            ApplyStatus(status, probe);
        }
        catch (Exception ex)
        {
            AppendLog("Status refresh failed: " + ex.Message);
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void ApplyStatus(ProtectionStatus status, bool probe)
    {
        bool killSwitchArmed = status.KillSwitchArmed;
        // A healthy WireGuard tunnel with the guard's per-account isolation applied is a live
        // protected state even while an egress probe is being retried (for example during a
        // slow Roblox self-update download that saturates the link). The guard tears the
        // session down itself when the tunnel actually fails, so never flip the whole UI to
        // "unprotected" just because one probe timed out.
        bool vpnReady = status.Vpn.Ready || (killSwitchArmed && status.Vpn.TunnelUp);
        if (probe)
        {
            _lastVpnVerified = vpnReady;
            _lastColo = status.Vpn.Colo;
            _lastLocation = status.Vpn.Location;
            _lastWarp = status.Vpn.Warp;
        }

        bool routeProtected = killSwitchArmed && vpnReady;
        _routeProtected = routeProtected;
        UiTone protectionTone = routeProtected ? UiTone.Success : UiTone.Danger;

        // Section heading.
        if (routeProtected)
        {
            _header.Title = "جاهزة وتعمل بالكامل";
            _header.Subtitle = "Unlocked & Fully Operational · VPN and per-account isolation verified";
        }
        else if (killSwitchArmed)
        {
            _header.Title = "عزل RobloxEnv مفعّل — بانتظار VPN";
            _header.Subtitle = "Isolation active — waiting for VPN verification";
        }
        else
        {
            _header.Title = "الحماية غير مفعّلة";
            _header.Subtitle = "Protection Disarmed · environment apps are not secured · host internet untouched";
        }
        _header.TitleColor = UiTheme.Text;
        _header.DotColor = UiTheme.ToneColor(routeProtected ? UiTone.Success : killSwitchArmed ? UiTone.Warning : UiTone.Danger);

        // Hero protection card.
        _hero.Tone = protectionTone;
        if (routeProtected)
        {
            _hero.Icon = AppIcon.ShieldCheck;
            _hero.Headline = "آمن تماماً";
            _hero.Caption = "Secured";
            _hero.VpnHeadline = "VPN متصل";
            _hero.VpnCaption = _lastWarp == true ? "Connected · WARP Verified" : "Connected · VPN Verified";
            _hero.DetailText = BuildEgressDetail();
            _hero.KillSwitchText = "عزل RobloxEnv (Kill Switch) مفعّل ونشط — إنترنت جهازك غير متأثر";
            _hero.KillSwitchOn = true;
            _hero.PrimaryButton.Text = "الحماية مفعّلة";
            _hero.PrimaryButton.SubText = "Protection active";
        }
        else if (killSwitchArmed)
        {
            _hero.Icon = AppIcon.Wifi;
            _hero.Headline = "VPN غير متصل";
            _hero.Caption = "Kill switch armed — no egress";
            _hero.VpnHeadline = "VPN غير متصل";
            _hero.VpnCaption = "Offline · network blocked";
            _hero.DetailText = "Kill switch armed — internet blocked";
            _hero.KillSwitchText = "العزل مفعّل — بانتظار التحقق من VPN";
            _hero.KillSwitchOn = true;
            _hero.PrimaryButton.Text = "تشغيل الحماية";
            _hero.PrimaryButton.SubText = "Start protection";
        }
        else
        {
            _hero.Icon = AppIcon.Alert;
            _hero.Headline = "غير محمي";
            _hero.Caption = "Unprotected — start protection to connect VPN";
            _hero.VpnHeadline = "VPN غير متصل";
            _hero.VpnCaption = "Offline";
            _hero.DetailText = "Start protection to connect VPN";
            _hero.KillSwitchText = "عزل RobloxEnv غير مفعّل — إنترنت جهازك طبيعي";
            _hero.KillSwitchOn = false;
            _hero.PrimaryButton.Text = "تشغيل الحماية";
            _hero.PrimaryButton.SubText = "Start protection";
        }

        // Right-hand status cards.
        _environmentCard.Tone = protectionTone;
        _environmentCard.Value = routeProtected ? "نشطة وآمنة" : killSwitchArmed ? "شبكة مقيدة" : "غير محمية";
        _environmentCard.Subtitle = status.EnvironmentProcessCount > 0
            ? $"التطبيقات النشطة: {status.EnvironmentProcessCount}"
            : "لا توجد تطبيقات نشطة";

        _networkCard.Tone = vpnReady ? UiTone.Success : UiTone.Danger;
        _networkCard.Value = vpnReady ? "نفق VPN مشفر" : "VPN غير متصل";
        _networkCard.Subtitle = vpnReady
            ? BuildEgressDetail(shortForm: true)
            : killSwitchArmed ? "VPN غير متحقق" : "ابدأ الحماية لتشغيل VPN";

        _killSwitchCard.Tone = killSwitchArmed ? UiTone.Success : UiTone.Danger;
        _killSwitchCard.Value = killSwitchArmed ? "مفعّل ونشط" : "غير مفعّل";
        _killSwitchCard.Subtitle = killSwitchArmed ? "حساب RobloxEnv فقط" : "البيئة غير معزولة";

        _policyCard.Tone = UiTone.Danger;

        // Isolated app tiles stay locked until both the VPN and kill switch are verified.
        // The internal browser is optional as the default handler; the environment account's
        // normal default browser is isolated by the same per-account WFP rules.
        bool browserInstalled = status.BrowserInstalled;
        bool browserDefault = status.AssociationsConfigured;
        if (routeProtected)
        {
            _robloxCard.Locked = false;
            _robloxCard.StatusTone = status.RobloxInstalled ? UiTone.Success : UiTone.Warning;
            _robloxCard.StatusText = status.RobloxInstalled ? "جاهز" : "غير مثبت";
            _browserCard.Locked = false;
            _browserCard.StatusTone = browserInstalled
                ? (browserDefault ? UiTone.Success : UiTone.Warning)
                : UiTone.Danger;
            _browserCard.StatusText = browserInstalled
                ? (browserDefault ? "جاهز" : "غير افتراضي")
                : "غير مثبت";
        }
        else
        {
            _robloxCard.Locked = true;
            _robloxCard.StatusTone = UiTone.Danger;
            _robloxCard.StatusText = "مقفل";
            _browserCard.Locked = true;
            _browserCard.StatusTone = UiTone.Danger;
            _browserCard.StatusText = "مقفل";
        }

        // Sidebar quick actions.
        _navProtection.Icon = vpnReady ? AppIcon.ShieldCheck : killSwitchArmed ? AppIcon.Lock : AppIcon.Alert;
        _navProtection.BadgeText = vpnReady ? "متصل" : killSwitchArmed ? "مقيد" : "خطر";
        _navProtection.BadgeTone = protectionTone;
        _navProtection.HighlightTone = protectionTone;

        if (routeProtected)
        {
            _navRoblox.BadgeText = status.RobloxInstalled ? "مثبت" : "ناقص";
            _navRoblox.BadgeTone = status.RobloxInstalled ? UiTone.Success : UiTone.Warning;
            _navBrowser.BadgeText = browserInstalled ? (browserDefault ? "جاهز" : "غير افتراضي") : "ناقص";
            _navBrowser.BadgeTone = browserInstalled
                ? (browserDefault ? UiTone.Success : UiTone.Warning)
                : UiTone.Warning;
        }
        else
        {
            _navRoblox.BadgeText = "مقفل";
            _navRoblox.BadgeTone = UiTone.Danger;
            _navBrowser.BadgeText = "مقفل";
            _navBrowser.BadgeTone = UiTone.Danger;
        }
        _navStop.BadgeText = status.EnvironmentProcessCount > 0 ? $"{status.EnvironmentProcessCount} نشط" : "";
        _navStop.BadgeTone = UiTone.Info;

        UpdateActionAvailability();
    }

    private string BuildEgressDetail(bool shortForm = false)
    {
        var locationParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(_lastLocation))
            locationParts.Add("Exit " + _lastLocation);
        if (!string.IsNullOrWhiteSpace(_lastColo))
            locationParts.Add(_lastColo!);

        if (shortForm)
        {
            var parts = new List<string>();
            if (_lastWarp == true) parts.Add("WARP");
            parts.AddRange(locationParts);
            return parts.Count == 0 ? "VPN egress verified" : string.Join(" · ", parts);
        }

        if (_lastWarp == true)
            return locationParts.Count == 0 ? "WARP Verified" : "WARP Verified · " + string.Join(" · ", locationParts);
        return locationParts.Count == 0 ? "VPN egress verified" : "VPN egress · " + string.Join(" · ", locationParts);
    }

    private async Task RunProtectedActionAsync(string name, Func<Task<ActionOutcome>> action,
        bool startSession = false, bool endSession = false, bool requireProtected = false, bool vpnOnly = false)
    {
        if (_busy || !_actionsAvailable) return;
        if (requireProtected && !_routeProtected)
        {
            AppendLog($"{name}: locked — protection is not active yet.");
            return;
        }
        // Arming a session can take a while when the tunnel has to be started and verified.
        // Show immediately that the click was received instead of leaving the log silent.
        AppendLog($"{name}: starting...");
        SetBusy(true);
        if (startSession && !_routeProtected) SetArmingState();
        try
        {
            var result = await action();
            AppendLog($"{name}: {result.Message}");
            if (result.Ok)
            {
                if (startSession && !vpnOnly)
                {
                    _sessionActive = true;
                    _sessionStartedUtc = DateTime.UtcNow;
                    _sessionSawApp = false;
                    _sessionLastAppSeenUtc = DateTime.MinValue;
                }
                if (endSession) _sessionActive = false;
            }
            else if (startSession)
            {
                _sessionActive = false;
            }
            if (!result.Ok)
                MessageBox.Show(this, result.Message, name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (Exception ex)
        {
            AppendLog($"{name} failed: {ex.Message}");
            MessageBox.Show(this, ex.Message, name, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            SetBusy(false);
            await RefreshAsync(probe: true, checkAssociations: true);
        }
    }

    private async Task VerifyAsync()
    {
        if (_busy || !_actionsAvailable || _orchestrator == null) return;
        SetBusy(true);
        try
        {
            AppendLog("Verifying current protection state...");
            var status = await _orchestrator.GetStatusAsync(probe: true, checkAssociations: true);
            ApplyStatus(status, probe: true);
            var issues = new List<string>();
            if (!status.KillSwitchArmed) issues.Add("Per-account WFP isolation for RobloxEnv is not active. (Start protection with the main button first.)");
            if (!status.Vpn.Ready) issues.Add("VPN is not verified: " + (status.Vpn.Message ?? "no egress verification"));
            if (!status.RobloxInstalled) issues.Add("Official Roblox is not installed. Open Setup (the Settings page) to install it automatically.");
            const string associationNote =
                "\n\nNote: the internal browser is not set as the environment default. Roblox login will use the environment " +
                "account's default browser (for example Edge), which is still covered by the same per-account isolation.";
            string summary = issues.Count == 0
                ? "Protection verified: per-account WFP isolation active for RobloxEnv only, WireGuard handshake fresh, " +
                  $"egress through VPN ({status.Vpn.EgressIp}" +
                  (string.IsNullOrWhiteSpace(status.Vpn.Location) ? "" : $", exit {status.Vpn.Location}") + ")" +
                  (status.Vpn.Warp == true ? " with Cloudflare WARP confirmed." : ".") +
                  "\n\nWindows Firewall profile defaults were not changed; host internet and LAN are unaffected." +
                  (status.AssociationsConfigured ? "" : associationNote)
                : "Verification found problems:\n\n - " + string.Join("\n - ", issues);
            AppendLog("Verify: " + (issues.Count == 0 ? "PASS" : "FAIL: " + string.Join("; ", issues)));
            MessageBox.Show(this, summary, "Protection Verification",
                MessageBoxButtons.OK, issues.Count == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }
        catch (Exception ex)
        {
            AppendLog("Verify failed: " + ex.Message);
            MessageBox.Show(this, ex.Message, "Protection Verification", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void ShowSetupWizard()
    {
        if (_busy) return;
        _setupOpen = true;
        try
        {
            using (var setup = new SetupForm(standalone: false) { Text = AppInfo.ProductName + " — الإعدادات" })
            {
                setup.ShowDialog(this);
            }
        }
        finally
        {
            _setupOpen = false;
        }
        await RefreshAsync(probe: true, checkAssociations: true);
        await CheckForUpdateAsync(notify: true);
    }

    private static Bitmap? LoadEmbeddedAppIcon(int size)
    {
        try
        {
            using var stream = typeof(MainForm).Assembly.GetManifestResourceStream("RobloxVpn.Launcher.app.ico");
            if (stream == null) return null;
            using var icon = new Icon(stream, new Size(size, size));
            return icon.ToBitmap();
        }
        catch
        {
            return null;
        }
    }

    private void ShowSupportDialog()
    {
        if (_busy)
        {
            try { AppLogger.Info("Support dialog skipped: launcher busy."); } catch { }
            return;
        }
        try { AppLogger.Info("Support dialog opening."); } catch { }
        using var dialog = new SupportDialog(_settings?.DonationUrl);
        dialog.ShowDialog(this);
        try { AppLogger.Info("Support dialog closed."); } catch { }
    }

    private async Task ShowUpdateDialogAsync(bool notify)
    {
        if (_busy || _settings == null || _closingApproved || _updatePromptOpen) return;
        _updatePromptOpen = true;
        try
        {
            var candidate = await UpdateService.FindAvailableAsync(_settings);
            UpdateUpdateButtonState(candidate);
            using var dialog = new UpdateDialog(_settings, candidate,
                notification: notify && candidate != null,
                stopProtection: StopProtectionForUpdateAsync);
            dialog.ShowDialog(this);
            if (!dialog.UpdatedStarted && notify && candidate != null)
            {
                _settings.IgnoredUpdateVersion = candidate.Version;
                try { _settings.Save(); } catch { }
            }
        }
        catch (Exception ex)
        {
            AppendLog("Update dialog failed: " + ex.Message);
        }
        finally
        {
            _updatePromptOpen = false;
        }
        if (!IsDisposed) await RefreshAsync(probe: true, checkAssociations: true);
    }

    /// <summary>
    /// Invoked only after the user confirms (inside the update dialog) that an active protection
    /// session may be stopped to install an update. Keeps the safety rule: the installer never
    /// runs while Roblox/browser or the VPN session is still active.
    /// </summary>
    private async Task<(bool Ok, string Message)> StopProtectionForUpdateAsync()
    {
        if (_orchestrator == null) return (false, "المكوّنات غير متاحة.");
        if (_busy) return (false, "هناك عملية أخرى جارية. انتظر انتهاءها ثم أعد المحاولة.");
        SetBusy(true);
        try
        {
            AppendLog("Update: stopping protection and environment apps before installing...");
            var result = await _orchestrator.StopEnvironmentAsync();
            AppendLog("Update: stop result: " + result.Message);
            _sessionActive = false;
            return (result.Ok, result.Message);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task CheckForUpdateAsync(bool notify)
    {
        if (_fatal != null || _settings == null || _busy || _closingApproved ||
            _updatePromptOpen || _updateCheckRunning || _setupOpen)
            return;

        _updateCheckRunning = true;
        try
        {
            var candidate = await UpdateService.FindAvailableAsync(_settings);
            UpdateUpdateButtonState(candidate);

            if (!notify || candidate == null || _busy || _closingApproved || _setupOpen)
                return;
            if (_sessionActive || _lastStatus is { KillSwitchArmed: true })
                return;
            if (string.Equals(candidate.Version, _settings.IgnoredUpdateVersion, StringComparison.OrdinalIgnoreCase))
                return;

            // Never interrupt a protected session. The guard must be fully idle (and stale
            // session files cleaned) before the installer is allowed to stop the services.
            var idle = await UpdateService.EnsureIdleForUpdateAsync(_settings);
            if (!idle.Ok) return;

            _updatePromptOpen = true;
            bool updated = false;
            try
            {
                using var dialog = new UpdateDialog(_settings, candidate, notification: true,
                    stopProtection: StopProtectionForUpdateAsync);
                dialog.ShowDialog(this);
                updated = dialog.UpdatedStarted;
            }
            finally
            {
                _updatePromptOpen = false;
            }

            if (!updated && !IsDisposed)
                await RefreshAsync(probe: true, checkAssociations: true);

            if (!updated && candidate != null)
            {
                _settings.IgnoredUpdateVersion = candidate.Version;
                try { _settings.Save(); } catch { }
            }
        }
        catch (Exception ex)
        {
            try { AppLogger.Warn("Update check failed: " + ex.Message); } catch { }
        }
        finally
        {
            _updateCheckRunning = false;
        }
    }

    private void UpdateUpdateButtonState(UpdateCandidate? candidate)
    {
        if (IsDisposed) return;
        if (candidate != null)
        {
            _updateButton.Text = "تحديث متاح";
            // Keep the sidebar button neutral even when an update is waiting: the amber
            // notification dot + "تحديث متاح" label are the signal, never a permanent green CTA.
            _updateButton.Style = ButtonStyle.Secondary;
            _updateButton.ShowBadge = true;
            _toolTip.SetToolTip(_updateButton,
                $"يتوفر تحديث \u200E{candidate.Version}\u200E. اضغط للتحديث أو التأجيل.");
        }
        else
        {
            _updateButton.Text = "تحديث";
            _updateButton.Style = ButtonStyle.Secondary;
            _updateButton.ShowBadge = false;
            _toolTip.SetToolTip(_updateButton,
                "أنت على أحدث إصدار. اضغط للتحقق مرة أخرى.");
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        UpdateActionAvailability();
        Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
    }

    /// <summary>
    /// Central place for action enabled state. The two environment apps stay disabled until
    /// the guard reports an active per-account isolation and a verified VPN route, so clicking
    /// them in the idle/unprotected state can never block the UI while the tunnel is started.
    /// </summary>
    private void UpdateActionAvailability()
    {
        bool enabled = !_busy && _actionsAvailable;
        _hero.PrimaryButton.Enabled = enabled;
        _verifyButton.Enabled = enabled;
        _navProtection.Enabled = enabled;
        _navStop.Enabled = enabled;
        // Optional support and setup/repair stay reachable even when protection is idle or
        // configuration is missing; they only wait while another action is running.
        _navSettings.Enabled = !_busy;
        _donateButton.Enabled = !_busy;
        // The button stays clickable while protection is active: it only checks for updates,
        // and the install step asks for confirmation before stopping protection/session apps.
        _updateButton.Enabled = !_busy;

        bool unlocked = enabled && _routeProtected;
        _navRoblox.Enabled = unlocked;
        _navBrowser.Enabled = unlocked;
        _robloxCard.Enabled = unlocked;
        _browserCard.Enabled = unlocked;

        string lockedTip = "مقفل — شغّل الحماية أولاً من الزر الأخضر الرئيسي.";
        _toolTip.SetToolTip(_navRoblox, _routeProtected
            ? "Start official Roblox inside the isolated environment."
            : lockedTip);
        _toolTip.SetToolTip(_robloxCard, _routeProtected
            ? "Start official Roblox inside the isolated environment."
            : lockedTip);
        _toolTip.SetToolTip(_navBrowser, _routeProtected
            ? "Open the internal WebView2 browser."
            : lockedTip);
        _toolTip.SetToolTip(_browserCard, _routeProtected
            ? "Open the internal WebView2 browser."
            : lockedTip);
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
        if (_log.TextLength > 60000) _log.Text = _log.Text[^30000..];
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_fatal != null || _orchestrator == null) return;
        if (_busy)
        {
            e.Cancel = true;
            MessageBox.Show(this, "An operation is still running. Wait for it to finish before closing.",
                AppInfo.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (_settings != null)
        {
            var procs = EnvironmentProcessManager.GetManagedProcesses(_settings);
            if (procs.Count > 0 && !_closingApproved)
            {
                var answer = MessageBox.Show(this,
                    "Closing will stop Roblox and the internal browser, remove the RobloxEnv isolation " +
                    "and stop the VPN.\n\nYour host internet and LAN access are never blocked.",
                    "Stop Environment and Close?", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
                if (answer != DialogResult.OK)
                {
                    e.Cancel = true;
                    return;
                }
            }
        }
        _closingApproved = true;
        _timer.Stop();
        try
        {
            Task.Run(async () => await _orchestrator.StopEnvironmentAsync()).Wait(TimeSpan.FromSeconds(15));
            AppendLog("Window closed. Environment stopped; per-account isolation removed and VPN stopped. Host internet is unaffected.");
        }
        catch (Exception ex)
        {
            AppLogger.Warn("StopEnvironment on close failed: " + ex.Message);
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string? subAppName, string? subIdList);
}
