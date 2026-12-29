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

/// <summary>Polished, read-only dialog that explains the optional contribution.</summary>
public sealed class SupportDialog : Form
{
    private readonly string? _url;

    public SupportDialog(string? configuredDonationUrl = null)
    {
        _url = SupportInfo.ResolveDonationUrl(configuredDonationUrl);

        Text = "مساهمة تقديرية إلى صاحب المشروع";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        ClientSize = new Size(650, 440);
        MinimumSize = new Size(560, 420);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        Font = UiTheme.FontBody;
        ForeColor = UiTheme.Text;
        BackColor = UiTheme.Background;
        Padding = new Padding(18);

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
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 60f));
        Controls.Add(root);

        var card = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            FillColor = UiTheme.Surface,
            BorderColor = UiTheme.Mix(UiTheme.Border, UiTheme.WarningBorder, 0.62f),
            CornerRadius = 20,
            Padding = new Padding(24, 22, 24, 20),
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
        cardLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 62f));
        cardLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        cardLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26f));
        cardLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30f));
        card.Controls.Add(cardLayout);

        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = UiTheme.Surface,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 60f));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        var badge = new IconBadgeView
        {
            Size = new Size(46, 46),
            Anchor = AnchorStyles.Left | AnchorStyles.Top,
            Margin = new Padding(0, 4, 0, 0),
            Icon = AppIcon.Heart,
            IconColor = UiTheme.Warning,
            BadgeColor = UiTheme.WarningDark,
            BorderColor = UiTheme.WarningBorder,
            BackColor = UiTheme.Surface,
            CornerRadius = 14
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
        heading.RowStyles.Add(new RowStyle(SizeType.Absolute, 30f));
        heading.RowStyles.Add(new RowStyle(SizeType.Absolute, 20f));
        heading.Controls.Add(new Label
        {
            Text = "ادعم مشروعنا",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = UiTheme.FontBrand,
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
            Font = UiTheme.FontTiny,
            ForeColor = UiTheme.Warning,
            BackColor = UiTheme.Surface,
            AutoEllipsis = true,
            Margin = new Padding(0)
        }, 0, 1);
        header.Controls.Add(heading, 1, 0);
        cardLayout.Controls.Add(header, 0, 0);

        var body = new Label
        {
            Text =
                "يُطوَّر التطبيق ويُصان بشكل تطوعي، وإن كان مفيداً لك يمكنك تقديم مساهمة تقديرية " +
                "لدعم التطوير والصيانة عبر كوفي (Ko-fi).\n\n" +
                "التبرع اختياري تماماً، ولا يغيّر أي ميزة أو مستوى حماية في التطبيق.\n\n" +
                "سيُفتح موقع كوفي في متصفحك لإتمام العملية، ولا يُرسل التطبيق أي بيانات حساب.",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.TopLeft,
            Font = UiTheme.FontBody,
            ForeColor = UiTheme.TextSecondary,
            BackColor = UiTheme.Surface,
            AutoEllipsis = false,
            Margin = new Padding(2, 14, 0, 0)
        };
        cardLayout.Controls.Add(body, 0, 1);

        cardLayout.Controls.Add(new Label
        {
            Text = "كوفي فقط · التبرع لا يغيّر أي ميزة أو حماية",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.BottomLeft,
            Font = UiTheme.FontTinyBold,
            ForeColor = UiTheme.Mix(UiTheme.TextSecondary, UiTheme.Warning, 0.35f),
            BackColor = UiTheme.Surface,
            AutoEllipsis = true,
            Margin = new Padding(2, 0, 0, 0)
        }, 0, 2);

        if (_url == null)
        {
            cardLayout.Controls.Add(new Label
            {
                Text = "رابط كوفي غير مضبوط بعد — لم يُضف صاحب المشروع حساب التبرع.",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.BottomLeft,
                Font = UiTheme.FontTinyBold,
                ForeColor = UiTheme.Warning,
                BackColor = UiTheme.Surface,
                AutoEllipsis = true,
                Margin = new Padding(2, 0, 0, 0)
            }, 0, 3);
        }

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
            Font = UiTheme.FontButtonSmall,
            SubFont = UiTheme.FontTiny,
            CornerRadius = 13,
            Height = 44,
            Width = 240,
            Enabled = _url != null,
            Margin = new Padding(8, 4, 0, 4)
        };
        donate.Click += (_, _) => OpenDonation();
        footer.Controls.Add(donate);

        var close = new RoundedButton
        {
            Style = ButtonStyle.Ghost,
            Text = "لاحقاً",
            Font = UiTheme.FontButtonSmall,
            CornerRadius = 13,
            Height = 44,
            Width = 115,
            Margin = new Padding(8, 4, 0, 4)
        };
        close.Click += (_, _) => Close();
        footer.Controls.Add(close);
        root.Controls.Add(footer, 0, 1);

        AcceptButton = donate;
        CancelButton = close;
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
