using System.Diagnostics;
using RobloxVpn.Core;

namespace RobloxVpn.Launcher;

/// <summary>Dark themed read-only information dialog with an optional website button.</summary>
public sealed class GuideDialog : Form
{
    private readonly string? _url;

    public GuideDialog(string title, string body, string? linkText, string? url)
    {
        _url = url;
        Text = title;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        ClientSize = new Size(720, 600);
        MinimumSize = new Size(560, 420);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        Font = UiTheme.FontBody;
        ForeColor = UiTheme.Text;
        BackColor = UiTheme.Background;
        Padding = new Padding(16);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = UiTheme.Background,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 52f));

        var text = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            BackColor = UiTheme.Surface,
            ForeColor = UiTheme.Text,
            Font = UiTheme.FontBody,
            Text = body.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", Environment.NewLine),
            TabStop = false,
            WordWrap = true,
            // Keep the help text flush with the left wall of the dialog (Arabic-first lines
            // still get bidi ordering from Uniscribe, but the block itself is left-aligned).
            RightToLeft = RightToLeft.No,
            TextAlign = HorizontalAlignment.Left,
            Margin = new Padding(0, 0, 0, 12)
        };
        layout.Controls.Add(text, 0, 0);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = UiTheme.Background,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        var ok = new RoundedButton
        {
            Style = ButtonStyle.Primary,
            Text = "حسناً",
            Font = UiTheme.FontButtonSmall,
            CornerRadius = 11,
            Height = 38,
            Width = 130,
            Margin = new Padding(8, 4, 0, 0)
        };
        ok.Click += (_, _) => Close();
        buttons.Controls.Add(ok);
        if (!string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(linkText))
        {
            var open = new RoundedButton
            {
                Style = ButtonStyle.Secondary,
                Text = linkText,
                Font = UiTheme.FontButtonSmall,
                CornerRadius = 11,
                Height = 38,
                Width = 210,
                Margin = new Padding(8, 4, 0, 0)
            };
            open.Click += (_, _) =>
            {
                try
                {
                    Process.Start(new ProcessStartInfo(_url!) { UseShellExecute = true });
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, ex.Message, linkText, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };
            buttons.Controls.Add(open);
        }
        layout.Controls.Add(buttons, 0, 1);
        Controls.Add(layout);
        AcceptButton = ok;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UiTheme.ApplyDarkWindowChrome(Handle, UiTheme.Background);
    }
}

/// <summary>
/// Shown while the environment account is temporarily enabled for the one-time UCPD step.
/// Closing it (button or X) returns to SetupForm which immediately re-locks the account and
/// restarts the guard.
/// </summary>
public sealed class AssociationGuideDialog : Form
{
    private readonly string _password;

    public AssociationGuideDialog(string password)
    {
        _password = password;
        Text = "إعداد المتصفح الافتراضي لحساب RobloxEnv";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        ClientSize = new Size(780, 650);
        MinimumSize = new Size(640, 520);
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = true;
        Font = UiTheme.FontBody;
        ForeColor = UiTheme.Text;
        BackColor = UiTheme.Background;
        Padding = new Padding(16);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            BackColor = UiTheme.Background,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 58f));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40f));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 62f));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 54f));

        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = UiTheme.Background,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150f));
        var title = new Label
        {
            Text = "خطوة تفاعلية واحدة لإعداد المتصفح",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = UiTheme.FontHeading,
            ForeColor = UiTheme.Text,
            BackColor = UiTheme.Background,
            AutoEllipsis = true
        };
        header.Controls.Add(title, 0, 0);
        var copy = new RoundedButton
        {
            Style = ButtonStyle.Secondary,
            Text = "نسخ كلمة المرور",
            Font = UiTheme.FontButtonSmall,
            CornerRadius = 10,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 4, 0, 4)
        };
        header.Controls.Add(copy, 1, 0);
        layout.Controls.Add(header, 0, 0);

        var passwordLabel = new Label
        {
            Text = "كلمة مرور حساب RobloxEnv (مؤقتة — تُستبدل بكلمة عشوائية بعد الإنهاء):",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.BottomLeft,
            Font = UiTheme.FontSmall,
            ForeColor = UiTheme.TextSecondary,
            BackColor = UiTheme.Background
        };
        layout.Controls.Add(passwordLabel, 0, 1);

        var passwordBox = new TextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            Text = _password,
            Font = new Font("Consolas", 14f, FontStyle.Bold),
            BackColor = UiTheme.Surface,
            ForeColor = UiTheme.Accent,
            BorderStyle = BorderStyle.FixedSingle,
            TextAlign = HorizontalAlignment.Center,
            Margin = new Padding(0, 0, 0, 10),
            TabStop = false
        };
        passwordBox.Click += (_, _) => passwordBox.SelectAll();
        layout.Controls.Add(passwordBox, 0, 2);

        string account = Environment.MachineName + @"\RobloxEnv";
        string steps =
            "1) افتح قائمة Start ← اضغط اسم المستخدم ← \"تبديل المستخدم\" (Switch user).\n" +
            "   لا تستخدم \"تسجيل الخروج\" لأن ذلك سيغلق هذا التطبيق.\n" +
            "2) اختر \"مستخدم آخر\" وسجّل الدخول:\n" +
            "   الحساب: " + account + "   (أو .\\RobloxEnv)\n" +
            "   كلمة المرور: الكلمة الظاهرة أعلاه.\n" +
            "   ملاحظة: الحماية متوقفة مؤقتاً أثناء هذه الخطوة، وتشغيل Roblox التلقائي معطّل\n" +
            "   داخل الحساب. لا تشغّل Roblox هنا — اضبط المتصفح فقط ثم ارجع فوراً.\n" +
            "3) داخل حساب RobloxEnv افتح الإعدادات ← التطبيقات ← التطبيقات الافتراضية\n" +
            "   (Settings → Apps → Default apps)، ابحث عن \"Roblox Isolated Browser\"،\n" +
            "   ثم اضبط HTTP و HTTPS كمتصفح افتراضي.\n" +
            "4) ارجع لحسابك (تبديل المستخدم مرة أخرى) واضغط \"أنهيت الإعداد\" أدناه.\n\n" +
            "عند الضغط على \"أنهيت الإعداد\" سيقوم التطبيق فوراً بـ:\n" +
            "• استبدال كلمة المرور المؤقتة بكلمة عشوائية قوية وتحديث السر المشفّر.\n" +
            "• تعطيل حساب RobloxEnv وإعادة تشغيل الحارس.\n\n" +
            "إن أغلقت هذه النافذة من زر X فسيتم أيضاً تثبيت الحساب واستعادة الحارس.\n" +
            "إن لم تُكمل الخطوة الآن، يمكنك تجاوزها: تسجيل الدخول سيفتح في متصفح الحساب\n" +
            "الافتراضي (مثل Edge) وهو معزول بنفس الطريقة. لا يتغير متصفح حسابك الأساسي أبداً.";
        var stepsBox = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            BackColor = UiTheme.Surface,
            ForeColor = UiTheme.Text,
            Font = UiTheme.FontBody,
            Text = steps.Replace("\n", Environment.NewLine),
            WordWrap = true,
            TabStop = false,
            Margin = new Padding(0, 0, 0, 12)
        };
        layout.Controls.Add(stepsBox, 0, 3);

        var footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = UiTheme.Background,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        var finish = new RoundedButton
        {
            Style = ButtonStyle.Primary,
            Text = "أنهيت الإعداد — استعادة الحماية",
            Font = UiTheme.FontButtonSmall,
            CornerRadius = 11,
            Height = 40,
            Width = 240,
            Margin = new Padding(8, 4, 0, 0)
        };
        finish.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };
        footer.Controls.Add(finish);
        var cancel = new RoundedButton
        {
            Style = ButtonStyle.Ghost,
            Text = "إلغاء",
            Font = UiTheme.FontButtonSmall,
            CornerRadius = 11,
            Height = 40,
            Width = 100,
            Margin = new Padding(8, 4, 0, 0)
        };
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        footer.Controls.Add(cancel);
        layout.Controls.Add(footer, 0, 4);

        Controls.Add(layout);
        AcceptButton = finish;
        CancelButton = cancel;

        copy.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(_password);
                copy.Text = "تم النسخ ✓";
                copy.Enabled = false;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "نسخ", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        FormClosed += (_, _) =>
        {
            try { Clipboard.Clear(); } catch { }
        };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UiTheme.ApplyDarkWindowChrome(Handle, UiTheme.Background);
    }
}
