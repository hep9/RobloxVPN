using System.Diagnostics;

namespace RobloxVpn.Launcher;

/// <summary>
/// Optional donation destination for the launcher's "support the project" button.
/// Set <see cref="DefaultDonationUrl"/> to a full donation link; the optional
/// <c>donationUrl</c> field in settings.json overrides it without rebuilding.
/// </summary>
internal static class SupportInfo
{
    // Ko-fi page of the project owner (voluntary contributions only).
    public const string DefaultDonationUrl = "https://ko-fi.com/muhannadrobloxvpn";

    public static string? ResolveDonationUrl(string? configured)
    {
        string? raw = !string.IsNullOrWhiteSpace(configured) ? configured.Trim() : DefaultDonationUrl.Trim();
        if (string.IsNullOrWhiteSpace(raw)) return null;

        // Accept a legacy bare PayPal email address as well as a full link.
        if (!raw.Contains("://", StringComparison.Ordinal))
        {
            if (raw.Contains('@', StringComparison.Ordinal))
                return "https://www.paypal.com/donate/?business=" + Uri.EscapeDataString(raw) +
                       "&currency_code=USD";
            raw = "https://" + raw;
        }

        return Uri.TryCreate(raw, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            ? raw
            : null;
    }
}

/// <summary>
/// Read-only dialog that explains the optional contribution. Laid out around a single
/// content card (icon, title, explanation, one Ko-fi-only note) with the two actions in the
/// footer — quiet, generous spacing and no glow or gradient decoration.
/// </summary>
public sealed class SupportDialog : Form
{
    private readonly string? _url;

    public SupportDialog(string? configuredDonationUrl = null)
    {
        _url = SupportInfo.ResolveDonationUrl(configuredDonationUrl);

        const string noteText = "كوفي فقط - التبرع لا يغيّر أي ميزة أو حماية";

        Text = "مساهمة تقديرية إلى صاحب المشروع";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        ClientSize = new Size(760, 548);
        MinimumSize = new Size(660, 520);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        Font = UiTheme.FontBody;
        ForeColor = UiTheme.Text;
        BackColor = UiTheme.Background;
        Padding = new Padding(24, 20, 24, 22);

        try
        {
            using var iconStream = typeof(SupportDialog).Assembly.GetManifestResourceStream("RobloxVpn.Launcher.app.ico");
            Icon = iconStream != null ? new Icon(iconStream) : Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        }
        catch
        {
            // Keep the default icon.
        }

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
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 74f));
        Controls.Add(root);

        var card = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            FillColor = UiTheme.Surface,
            BorderColor = UiTheme.Border,
            CornerRadius = 24,
            Padding = new Padding(34, 28, 34, 26),
            Margin = new Padding(0, 0, 0, 12)
        };
        root.Controls.Add(card, 0, 0);

        var cardLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = UiTheme.Surface,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        cardLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        cardLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 78f));
        cardLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        cardLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 50f));
        cardLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24f));
        card.Controls.Add(cardLayout);

        // ---- header: coffee-cup badge + title + amber subtitle -------------------------
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = UiTheme.Surface,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80f));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        var badge = new IconBadgeView
        {
            Size = new Size(62, 62),
            Anchor = AnchorStyles.Left | AnchorStyles.Top,
            Margin = new Padding(0, 4, 0, 0),
            Icon = AppIcon.Coffee,
            IconColor = UiTheme.Warning,
            BadgeColor = UiTheme.SurfaceRaised,
            BorderColor = UiTheme.Border,
            BackColor = UiTheme.Surface,
            CornerRadius = 16
        };
        header.Controls.Add(badge, 0, 0);

        var heading = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = UiTheme.Surface,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        heading.RowStyles.Add(new RowStyle(SizeType.Absolute, 44f));
        heading.RowStyles.Add(new RowStyle(SizeType.Absolute, 28f));
        heading.Controls.Add(new Label
        {
            Text = "ادعم مشروعنا",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = UiTheme.FontDialogTitle,
            ForeColor = UiTheme.Text,
            BackColor = UiTheme.Surface,
            AutoEllipsis = true,
            Margin = new Padding(0)
        }, 0, 0);
        heading.Controls.Add(new Label
        {
            Text = "مساهمة تقديرية اختيارية إلى صاحب المشروع",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = UiTheme.FontDialogSubtitle,
            ForeColor = UiTheme.Warning,
            BackColor = UiTheme.Surface,
            AutoEllipsis = true,
            Margin = new Padding(0)
        }, 0, 1);
        header.Controls.Add(heading, 1, 0);
        cardLayout.Controls.Add(header, 0, 0);

        // ---- body ---------------------------------------------------------------------
        var body = new Label
        {
            Text =
                "يُطوَّر التطبيق ويُصان بشكل تطوعي، وإن كان مفيداً لك يمكنك تقديم مساهمة تقديرية " +
                "لدعم التطوير والصيانة عبر كوفي (Ko-fi).\n\n" +
                "التبرع اختياري تماماً، ولا يغيّر أي ميزة أو مستوى حماية في التطبيق.\n\n" +
                "سيُفتح موقع كوفي في متصفحك لإتمام العملية، ولا يُرسل التطبيق أي بيانات حساب.",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.TopLeft,
            Font = UiTheme.FontDialogBody,
            ForeColor = UiTheme.TextSecondary,
            BackColor = UiTheme.Surface,
            AutoEllipsis = false,
            Margin = new Padding(1, 16, 0, 0)
        };
        cardLayout.Controls.Add(body, 0, 1);

        // ---- Ko-fi-only note (quiet outlined pill) ------------------------------------
        Size noteSize = TextRenderer.MeasureText(noteText, UiTheme.FontNote,
            new Size(int.MaxValue, int.MaxValue),
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        var note = new NotePillView
        {
            NoteText = noteText,
            ToneColor = UiTheme.Warning,
            BackColor = UiTheme.Surface,
            Size = new Size(noteSize.Width + 58, 44),
            Anchor = AnchorStyles.Left | AnchorStyles.Bottom,
            Margin = new Padding(0, 4, 0, 2)
        };
        cardLayout.Controls.Add(note, 0, 2);

        if (_url == null)
        {
            cardLayout.Controls.Add(new Label
            {
                Text = "رابط كوفي غير مضبوط بعد — لم يُضف صاحب المشروع حساب التبرع.",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.BottomLeft,
                Font = UiTheme.FontSmallSemibold,
                ForeColor = UiTheme.Warning,
                BackColor = UiTheme.Surface,
                AutoEllipsis = true,
                Margin = new Padding(1, 0, 0, 0)
            }, 0, 3);
        }

        // ---- footer actions -----------------------------------------------------------
        var footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = UiTheme.Background,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };

        var donate = new RoundedButton
        {
            Style = ButtonStyle.Donate,
            Icon = AppIcon.Heart,
            Text = "تبرع عبر كوفي",
            SubText = "اختياري",
            Font = UiTheme.FontDialogButton,
            SubFont = UiTheme.FontDialogButtonSub,
            CornerRadius = 14,
            Height = 52,
            Width = 300,
            Enabled = _url != null,
            Margin = new Padding(28, 6, 0, 6)
        };
        donate.Click += (_, _) => OpenDonation();
        footer.Controls.Add(donate);

        var close = new RoundedButton
        {
            Style = ButtonStyle.Ghost,
            Text = "لاحقاً",
            Font = UiTheme.FontDialogButton,
            CornerRadius = 14,
            Height = 52,
            Width = 160,
            Margin = new Padding(0, 6, 0, 6)
        };
        close.Click += (_, _) => Close();
        footer.Controls.Add(close);
        root.Controls.Add(footer, 0, 1);

        AcceptButton = donate;
        CancelButton = close;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UiTheme.ApplyDarkWindowChrome(Handle, UiTheme.Background);
    }

    private void OpenDonation()
    {
        if (_url == null) return;
        try
        {
            Process.Start(new ProcessStartInfo(_url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "كوفي", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
