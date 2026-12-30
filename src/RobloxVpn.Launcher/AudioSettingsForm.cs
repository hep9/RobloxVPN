using RobloxVpn.Core;

namespace RobloxVpn.Launcher;

/// <summary>
/// Lets the host user choose the microphone and speaker that the isolated RobloxEnv
/// account will use. Roblox itself only sees the environment account's Windows "Default"
/// devices, so the launcher stores these IDs and applies them to RobloxEnv before launch.
/// </summary>
internal sealed class AudioSettingsForm : Form
{
    private readonly AppSettings _settings;
    private readonly ListBox _micList;
    private readonly ListBox _speakerList;
    private readonly Label _statusLabel;
    private readonly Button _saveButton;
    private readonly Button _cancelButton;
    private readonly Button _setupButton;
    private AudioDeviceList? _devices;

    public bool ShowSetupRequested { get; private set; }

    public AudioSettingsForm(AppSettings settings)
    {
        _settings = settings;
        Text = "إعدادات الصوت — RobloxEnv";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = UiTheme.Background;
        ForeColor = UiTheme.Text;
        Font = UiTheme.FontBody;
        ClientSize = new Size(708, 580);

        var title = new Label
        {
            AutoSize = false,
            Text = "أجهزة الصوت لبيئة Roblox",
            Font = UiTheme.FontHeading,
            ForeColor = UiTheme.Text,
            BackColor = Color.Transparent,
            Location = new Point(24, 14),
            Size = new Size(660, 36)
        };
        var subtitle = new Label
        {
            AutoSize = false,
            Text = "Roblox يعمل داخل حساب RobloxEnv. اختر المايك والسماعة اللذين يستخدمهما؛ " +
                   "أجهزة حسابك الرئيسي لا تتغير.",
            Font = UiTheme.FontSmall,
            ForeColor = UiTheme.TextSecondary,
            BackColor = Color.Transparent,
            Location = new Point(24, 52),
            Size = new Size(660, 34)
        };

        var micLabel = new Label
        {
            AutoSize = true,
            Text = "المايك (Input)",
            Font = UiTheme.FontSmallSemibold,
            ForeColor = UiTheme.Text,
            BackColor = Color.Transparent,
            Location = new Point(24, 98)
        };
        _micList = CreateDeviceList(122, 148);
        var speakerLabel = new Label
        {
            AutoSize = true,
            Text = "السماعة (Output)",
            Font = UiTheme.FontSmallSemibold,
            ForeColor = UiTheme.Text,
            BackColor = Color.Transparent,
            Location = new Point(24, 282)
        };
        _speakerList = CreateDeviceList(306, 148);

        _statusLabel = new Label
        {
            AutoSize = false,
            Text = "جارٍ قراءة أجهزة الصوت...",
            Font = UiTheme.FontSmall,
            ForeColor = UiTheme.TextSecondary,
            BackColor = Color.Transparent,
            Location = new Point(24, 462),
            Size = new Size(660, 20)
        };
        var note = new Label
        {
            AutoSize = false,
            Text = "يُطبّق الاختيار تلقائياً على RobloxEnv عند تشغيل Roblox. Roblox نفسه قد يعرض " +
                   "\"Default\" لأن الافتراضي الخاص بالبيئة سيكون الجهاز المختار هنا.",
            Font = UiTheme.FontSmall,
            ForeColor = UiTheme.TextMuted,
            BackColor = Color.Transparent,
            Location = new Point(24, 484),
            Size = new Size(660, 30)
        };

        _saveButton = CreateButton("حفظ", 24, 524, 140, primary: true);
        _saveButton.Enabled = false;
        _cancelButton = CreateButton("إلغاء", 176, 524, 100, primary: false);
        _setupButton = CreateButton("تعليمات إعداد المتصفح (مرة واحدة)", 424, 524, 260, primary: false);

        _saveButton.Click += (_, _) => SaveSelection();
        _cancelButton.Click += (_, _) =>
        {
            DialogResult = DialogResult.Cancel;
            Close();
        };
        _setupButton.Click += (_, _) =>
        {
            ShowSetupRequested = true;
            DialogResult = DialogResult.Cancel;
            Close();
        };

        Controls.AddRange(new Control[]
        {
            title, subtitle,
            micLabel, _micList,
            speakerLabel, _speakerList,
            _statusLabel, note,
            _saveButton, _cancelButton, _setupButton
        });

        AcceptButton = _saveButton;
        CancelButton = _cancelButton;
    }

    private ListBox CreateDeviceList(int top, int height)
    {
        return new ListBox
        {
            Location = new Point(24, top),
            Size = new Size(660, height),
            BackColor = UiTheme.SurfaceRaised,
            ForeColor = UiTheme.Text,
            BorderStyle = BorderStyle.FixedSingle,
            Font = UiTheme.FontBody,
            IntegralHeight = false,
            HorizontalScrollbar = true,
            SelectionMode = SelectionMode.One,
            TabStop = true
        };
    }

    private Button CreateButton(string text, int left, int top, int width, bool primary)
    {
        var button = new Button
        {
            Text = text,
            Location = new Point(left, top),
            Size = new Size(width, 36),
            FlatStyle = FlatStyle.Flat,
            BackColor = primary ? UiTheme.Accent : UiTheme.SurfaceRaised,
            ForeColor = primary ? Color.FromArgb(4, 27, 18) : UiTheme.Text,
            Font = UiTheme.FontButtonSmall,
            TabStop = true
        };
        button.FlatAppearance.BorderSize = primary ? 0 : 1;
        button.FlatAppearance.BorderColor = UiTheme.Border;
        button.FlatAppearance.MouseOverBackColor = primary
            ? UiTheme.Mix(UiTheme.Accent, Color.White, 0.07f)
            : UiTheme.SurfaceHover;
        return button;
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        await LoadDevicesAsync();
    }

    private async Task LoadDevicesAsync()
    {
        _statusLabel.Text = "جارٍ قراءة أجهزة الصوت...";
        var list = await AudioDeviceService.ListAsync();
        _devices = list;
        if (list.Ok)
        {
            Populate(_micList, list.Recording.OrderByDescending(d => d.Default).ThenBy(d => d.Name).ToList(),
                _settings.AudioRecordingDeviceId, list.CurrentRecordingId);
            Populate(_speakerList, list.Playback.OrderByDescending(d => d.Default).ThenBy(d => d.Name).ToList(),
                _settings.AudioPlaybackDeviceId, list.CurrentPlaybackId);
            _statusLabel.Text = "اختر جهازاً لكل قسم ثم اضغط حفظ.";
            _saveButton.Enabled = true;
        }
        else
        {
            _statusLabel.Text = "تعذّر قراءة أجهزة الصوت: " + (list.Error ?? "unknown error");
            MessageBox.Show(this, _statusLabel.Text, "إعدادات الصوت", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static void Populate(ListBox list, List<AudioDeviceInfo> devices, string? savedId, string? currentId)
    {
        list.BeginUpdate();
        try
        {
            list.Items.Clear();
            foreach (var device in devices) list.Items.Add(new DeviceItem(device));
            int index = FindDevice(list, savedId);
            if (index < 0) index = FindDevice(list, currentId);
            if (index < 0 && list.Items.Count > 0) index = 0;
            if (index >= 0) list.SelectedIndex = index;
        }
        finally
        {
            list.EndUpdate();
        }
    }

    private static int FindDevice(ListBox list, string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return -1;
        for (int i = 0; i < list.Items.Count; i++)
        {
            if (list.Items[i] is DeviceItem item &&
                string.Equals(item.Device.Id, id, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        return -1;
    }

    private void SaveSelection()
    {
        if (_micList.SelectedItem is not DeviceItem mic ||
            _speakerList.SelectedItem is not DeviceItem speaker)
        {
            MessageBox.Show(this, "اختر المايك والسماعة أولاً.", "إعدادات الصوت",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        _settings.AudioRecordingDeviceId = mic.Device.Id;
        _settings.AudioRecordingDeviceName = mic.Device.Name;
        _settings.AudioPlaybackDeviceId = speaker.Device.Id;
        _settings.AudioPlaybackDeviceName = speaker.Device.Name;
        try
        {
            _settings.Save();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "تعذّر حفظ إعدادات الصوت:\n" + ex.Message, "إعدادات الصوت",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        MessageBox.Show(this,
            "تم حفظ أجهزة الصوت.\n\nالمايك: " + mic.Device.Name + "\nالسماعة: " + speaker.Device.Name +
            "\n\nستُطبّق على RobloxEnv عند تشغيل Roblox القادم.",
            "إعدادات الصوت", MessageBoxButtons.OK, MessageBoxIcon.Information);
        DialogResult = DialogResult.OK;
        Close();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UiTheme.ApplyDarkWindowChrome(Handle, UiTheme.Background);
    }

    private sealed class DeviceItem
    {
        public AudioDeviceInfo Device { get; }
        public DeviceItem(AudioDeviceInfo device) => Device = device;
        public override string ToString() => Device.Name;
    }
}
