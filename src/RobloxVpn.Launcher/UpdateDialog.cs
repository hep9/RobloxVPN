using RobloxVpn.Core;

namespace RobloxVpn.Launcher;

/// <summary>
/// Compact update notification. It only states whether an update exists, and lets the user
/// update now or postpone. Updates come from the configured feed / shared release channel;
/// there is no user-facing file picker.
/// </summary>
public sealed class UpdateDialog : Form
{
    private readonly AppSettings _settings;
    private readonly UpdateCandidate? _initialCandidate;
    private readonly Func<Task<(bool Ok, string Message)>>? _stopProtection;
    private readonly Label _status = new();
    private readonly ProgressBar _progress = new();
    private readonly RoundedButton _installButton = new();
    private readonly RoundedButton _closeButton = new();

    private UpdateCandidate? _candidate;
    private bool _busy;
    private bool _exiting;

    /// <summary>True when the helper was started and the app is about to restart.</summary>
    public bool UpdatedStarted { get; private set; }

    public UpdateDialog(AppSettings settings, UpdateCandidate? candidate = null, bool notification = false,
        Func<Task<(bool Ok, string Message)>>? stopProtection = null)
    {
        _settings = settings;
        _initialCandidate = candidate;
        _stopProtection = stopProtection;

        Text = notification ? "تحديث متوفر" : "تحديث البرنامج";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        ClientSize = new Size(560, 300);
        MinimumSize = new Size(500, 280);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = false;
        Font = UiTheme.FontBody;
        ForeColor = UiTheme.Text;
        BackColor = UiTheme.Background;
        Padding = new Padding(18);

        try
        {
            using var iconStream = typeof(UpdateDialog).Assembly.GetManifestResourceStream("RobloxVpn.Launcher.app.ico");
            Icon = iconStream != null ? new Icon(iconStream) : Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        }
        catch
        {
            // Keep the default icon.
        }

        BuildUi();
        Shown += async (_, _) => await LoadCandidateAsync();
        FormClosing += (_, e) =>
        {
            if (_busy && !_exiting)
            {
                e.Cancel = true;
                MessageBox.Show(this, "هناك عملية تحديث جارية. انتظر انتهاءها أولاً.",
                    "Roblox VPN", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UiTheme.ApplyDarkWindowChrome(Handle, UiTheme.Background);
    }

    private void BuildUi()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = UiTheme.Background,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 62f));
        Controls.Add(root);

        var card = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            FillColor = UiTheme.Surface,
            BorderColor = UiTheme.Border,
            CornerRadius = 20,
            Padding = new Padding(24, 22, 24, 18),
            Margin = new Padding(0, 0, 0, 12)
        };
        root.Controls.Add(card, 0, 0);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = UiTheme.Surface,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 56f));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 16f));
        card.Controls.Add(layout);

        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = UiTheme.Surface,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 58f));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        header.Controls.Add(new IconBadgeView
        {
            Size = new Size(42, 42),
            Anchor = AnchorStyles.Left | AnchorStyles.Top,
            Margin = new Padding(0, 4, 0, 0),
            Icon = AppIcon.Download,
            IconColor = UiTheme.Info,
            BadgeColor = UiTheme.SurfaceRaised,
            BorderColor = UiTheme.Border,
            BackColor = UiTheme.Surface,
            CornerRadius = 13
        }, 0, 0);
        header.Controls.Add(new Label
        {
            Text = "تحديث Roblox VPN",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = UiTheme.FontBrand,
            ForeColor = UiTheme.Text,
            BackColor = UiTheme.Surface,
            AutoEllipsis = true,
            Margin = new Padding(0)
        }, 1, 0);
        layout.Controls.Add(header, 0, 0);

        _status.Text = "جارٍ الفحص...";
        _status.Dock = DockStyle.Fill;
        _status.TextAlign = ContentAlignment.MiddleCenter;
        _status.Font = UiTheme.FontHeading;
        _status.ForeColor = UiTheme.TextSecondary;
        _status.BackColor = UiTheme.Surface;
        _status.AutoEllipsis = false;
        _status.Margin = new Padding(0, 6, 0, 0);
        layout.Controls.Add(_status, 0, 1);

        _progress.Dock = DockStyle.Fill;
        _progress.Style = ProgressBarStyle.Continuous;
        _progress.Visible = false;
        _progress.Margin = new Padding(0, 4, 0, 0);
        layout.Controls.Add(_progress, 0, 2);

        var footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = UiTheme.Background,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };

        _installButton.Style = ButtonStyle.Primary;
        _installButton.Text = "تحديث الآن";
        _installButton.SubText = "Update now";
        _installButton.Icon = AppIcon.Play;
        _installButton.Font = UiTheme.FontButtonSmall;
        _installButton.SubFont = UiTheme.FontTiny;
        _installButton.CornerRadius = 13;
        _installButton.Height = 46;
        _installButton.Width = 190;
        _installButton.Margin = new Padding(8, 4, 0, 4);
        _installButton.Visible = false;
        _installButton.Click += async (_, _) => await InstallAsync();
        footer.Controls.Add(_installButton);

        _closeButton.Style = ButtonStyle.Ghost;
        _closeButton.Text = "إغلاق";
        _closeButton.Font = UiTheme.FontButtonSmall;
        _closeButton.CornerRadius = 13;
        _closeButton.Height = 46;
        _closeButton.Width = 100;
        _closeButton.Margin = new Padding(8, 4, 0, 4);
        _closeButton.Click += (_, _) => Close();
        footer.Controls.Add(_closeButton);
        root.Controls.Add(footer, 0, 1);

        CancelButton = _closeButton;
    }

    private async Task LoadCandidateAsync()
    {
        if (_busy) return;
        SetBusy(true);
        try
        {
            UpdateCandidate? candidate = _initialCandidate;
            if (candidate == null)
                candidate = await UpdateService.FindAvailableAsync(_settings);
            ShowCandidate(candidate);
        }
        catch (Exception ex)
        {
            _status.ForeColor = UiTheme.Warning;
            _status.Text = ex.Message;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void ShowCandidate(UpdateCandidate? candidate)
    {
        _candidate = candidate;
        _installButton.Visible = candidate != null;

        if (candidate == null)
        {
            _status.ForeColor = UiTheme.TextSecondary;
            _status.Text = $"أنت على أحدث إصدار ({AppInfo.Version})";
            _closeButton.Text = "إغلاق";
            return;
        }

        _status.ForeColor = UiTheme.Accent;
        _status.Text = $"يوجد تحديث جديد ({candidate.Version})";
        _closeButton.Text = "لاحقاً";
    }

    private async Task InstallAsync()
    {
        if (_busy) return;
        var candidate = _candidate;
        if (candidate == null) return;

        var idle = await UpdateService.EnsureIdleForUpdateAsync(_settings);
        if (!idle.Ok)
        {
            if (_stopProtection == null)
            {
                _status.ForeColor = UiTheme.Warning;
                _status.Text = idle.Message;
                return;
            }

            var confirm = MessageBox.Show(this,
                "الحماية مفعّلة حالياً (وقد يكون Roblox أو المتصفح مفتوحاً).\n\n" +
                "لإكمال التحديث سنوقف Roblox VPN مؤقتاً ونغلق تطبيقات البيئة المعزولة، ثم يكمل التثبيت " +
                "ويعيد فتح التطبيق من جديد.\n\nهل تريد إيقاف الحماية والمتابعة؟",
                "إيقاف الحماية للتحديث", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (confirm != DialogResult.Yes)
            {
                _status.ForeColor = UiTheme.Accent;
                _status.Text = $"يوجد تحديث جديد ({candidate.Version})";
                return;
            }

            SetBusy(true);
            _status.ForeColor = UiTheme.Info;
            _status.Text = "جارٍ إيقاف الحماية...";
            try
            {
                var stopped = await _stopProtection();
                if (!stopped.Ok)
                {
                    _status.ForeColor = UiTheme.Warning;
                    _status.Text = "تعذّر إيقاف الحماية: " + stopped.Message;
                    return;
                }

                // The orchestrator waits for teardown, but give the guard/account a brief
                // moment to report Idle before re-checking.
                for (int attempt = 0; attempt < 6; attempt++)
                {
                    idle = await UpdateService.EnsureIdleForUpdateAsync(_settings);
                    if (idle.Ok) break;
                    await Task.Delay(800);
                }
            }
            finally
            {
                SetBusy(false);
            }

            if (!idle.Ok)
            {
                _status.ForeColor = UiTheme.Warning;
                _status.Text = idle.Message;
                return;
            }

            _status.ForeColor = UiTheme.Accent;
            _status.Text = $"يوجد تحديث جديد ({candidate.Version})";
        }

        string? installer = candidate.FilePath;
        string? expectedSha = candidate.Sha256;

        if (string.IsNullOrWhiteSpace(installer) && candidate.NeedsDownload && candidate.Check != null)
        {
            SetBusy(true);
            _status.ForeColor = UiTheme.Info;
            _status.Text = "جارٍ التحديث...";
            _progress.Visible = true;
            _progress.Value = 0;
            var progress = new Progress<double>(v =>
            {
                if (!IsDisposed) _progress.Value = Math.Clamp((int)Math.Round(v * 100), 0, 100);
            });
            var download = await UpdateService.DownloadAsync(candidate.Check, progress);
            if (!download.Ok || string.IsNullOrWhiteSpace(download.FilePath))
            {
                _status.ForeColor = UiTheme.Warning;
                _status.Text = download.Message;
                _progress.Visible = false;
                SetBusy(false);
                return;
            }

            installer = download.FilePath;
            expectedSha = candidate.Manifest?.Sha256;
            _progress.Visible = false;
            SetBusy(false);
        }

        if (string.IsNullOrWhiteSpace(installer) || !File.Exists(installer))
        {
            _status.ForeColor = UiTheme.Warning;
            _status.Text = "التحديث غير جاهز.";
            return;
        }

        var started = UpdateService.StartUpdateHelper(installer, Environment.ProcessId, expectedSha);
        if (!started.Ok)
        {
            _status.ForeColor = UiTheme.Warning;
            _status.Text = started.Message;
            return;
        }

        UpdatedStarted = true;
        _exiting = true;
        _status.ForeColor = UiTheme.Accent;
        _status.Text = "جارٍ التحديث...";
        SetBusy(true);
        await Task.Delay(500);
        Application.Exit();
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _installButton.Enabled = !busy;
        _closeButton.Enabled = !busy;
        UseWaitCursor = busy;
    }
}
