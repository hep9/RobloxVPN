using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace RobloxIsoBrowser;

internal sealed class BrowserForm : Form
{
    private const string HomeUrl = "https://www.roblox.com/";

    private readonly BrowserAppContext _context;
    private readonly string? _initialUrl;
    private readonly bool _isFirstWindow;

    private readonly Panel _toolbar = new() { Dock = DockStyle.Top, Height = 40, BackColor = Color.FromArgb(32, 32, 32) };
    private readonly Button _back = MakeButton("◀", 34);
    private readonly Button _forward = MakeButton("▶", 34);
    private readonly Button _reload = MakeButton("↻", 34);
    private readonly Button _home = MakeButton("Home", 60);
    private readonly Button _go = MakeButton("Go", 44);
    private readonly TextBox _address = new()
    {
        BorderStyle = BorderStyle.FixedSingle,
        BackColor = Color.FromArgb(48, 48, 48),
        ForeColor = Color.White,
        Font = new Font("Segoe UI", 10f),
        Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top
    };
    private readonly WebView2 _webView = new() { Dock = DockStyle.Fill };
    private readonly StatusStrip _statusStrip = new() { Dock = DockStyle.Bottom, SizingGrip = false };
    private readonly ToolStripStatusLabel _statusLabel = new("Starting internal browser...") { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private string? _pendingNavigation;
    private bool _initialized;
    private bool _showingLocalPage;

    public BrowserForm(BrowserAppContext context, string? initialUrl, bool formIsFirst)
    {
        _context = context;
        _initialUrl = initialUrl;
        _isFirstWindow = formIsFirst;

        Text = "Roblox Isolated Browser";
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        Width = 1120;
        Height = 760;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(540, 380);
        BackColor = Color.FromArgb(24, 24, 24);
        KeyPreview = true;

        _statusStrip.Items.Add(_statusLabel);
        _statusStrip.BackColor = Color.FromArgb(32, 32, 32);

        _toolbar.Controls.AddRange(new Control[] { _back, _forward, _reload, _home, _address, _go });
        Controls.Add(_webView);
        Controls.Add(_toolbar);
        Controls.Add(_statusStrip);

        _toolbar.Resize += (_, _) => LayoutToolbar();
        _address.KeyDown += async (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await NavigateFromAddressAsync(); }
        };
        _go.Click += async (_, _) => await NavigateFromAddressAsync();
        _back.Click += (_, _) => { if (_webView.CanGoBack) _webView.GoBack(); };
        _forward.Click += (_, _) => { if (_webView.CanGoForward) _webView.GoForward(); };
        _reload.Click += (_, _) => _webView.Reload();
        _home.Click += (_, _) => ShowStartPage();

        Shown += async (_, _) => await InitializeAsync();
        FormClosed += (_, _) => Cleanup();

        LayoutToolbar();
    }

    private static Button MakeButton(string text, int width)
    {
        var b = new Button
        {
            Text = text, Width = width,
            FlatStyle = FlatStyle.Flat,
            ForeColor = Color.White,
            BackColor = Color.FromArgb(55, 55, 55),
            TabStop = false
        };
        b.FlatAppearance.BorderSize = 0;
        return b;
    }

    private void LayoutToolbar()
    {
        int x = 6;
        foreach (var button in new[] { _back, _forward, _reload, _home })
        {
            button.Left = x;
            button.Top = 5;
            button.Height = 30;
            x += button.Width + 6;
        }
        _go.Width = 44;
        _go.Height = 30;
        _go.Left = Math.Max(x, _toolbar.ClientSize.Width - _go.Width - 6);
        _go.Top = 5;
        int addressLeft = x;
        int addressRight = _go.Left - 6;
        _address.Left = addressLeft;
        _address.Width = Math.Max(80, addressRight - addressLeft);
        _address.Top = 6;
        _address.Height = 28;
    }

    private async Task InitializeAsync()
    {
        try
        {
            string userData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RobloxVPN", "WebView2");
            var environment = await CoreWebView2Environment.CreateAsync(null, userData);
            await _webView.EnsureCoreWebView2Async(environment);

            var core = _webView.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = true;
            core.Settings.AreBrowserAcceleratorKeysEnabled = true;
            core.Settings.IsBuiltInErrorPageEnabled = true;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;

            core.NavigationStarting += OnNavigationStarting;
            core.NavigationCompleted += OnNavigationCompleted;
            core.NewWindowRequested += OnNewWindowRequested;
            core.PermissionRequested += (_, e) => { e.Handled = true; e.State = CoreWebView2PermissionState.Deny; };
            core.SourceChanged += (_, _) => UpdateAddressFromSource();
            core.DocumentTitleChanged += (_, _) => UpdateTitle();
            core.DownloadStarting += (_, e) =>
            {
                SetStatus("Download started: " + SafeHost(e.ResultFilePath));
                Log("download_started");
            };

            _initialized = true;
            _statusLabel.Text = "All traffic is routed by the system VPN kill switch.";

            string? url = _initialUrl;
            if (string.IsNullOrEmpty(url)) url = _pendingNavigation;
            if (string.IsNullOrEmpty(url)) url = _context.NextPendingUrl();
            _pendingNavigation = null;
            if (!string.IsNullOrEmpty(url))
            {
                NavigateExternal(url);
            }
            else
            {
                ShowStartPage();
            }
        }
        catch (Exception ex)
        {
            _initialized = false;
            _statusLabel.Text = "WebView2 initialization failed.";
            Log("init_error: " + ex.Message);
            MessageBox.Show(this,
                "The internal browser could not start its WebView2 engine.\n\n" + ex.Message,
                "Roblox Isolated Browser", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (_showingLocalPage)
        {
            // NavigateToString creates an internal document URL whose exact shape is not
            // part of the public contract. This flag is only set immediately before that
            // local call and admits exactly one navigation.
            _showingLocalPage = false;
            return;
        }

        if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps ||
                uri.Scheme.Equals("about", StringComparison.OrdinalIgnoreCase))
            {
                SetStatus("Loading " + uri.Host + "...");
                return;
            }

            if (IsRobloxProtocol(uri.Scheme))
            {
                e.Cancel = true;
                LaunchRobloxProtocol(uri.AbsoluteUri);
                SetStatus("Handed to the official Roblox client.");
                return;
            }
        }

        e.Cancel = true;
        SetStatus("Blocked navigation to a non-web scheme.");
        Log("navigation_blocked");
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (e.IsSuccess)
        {
            SetStatus("Ready: " + SafeHost(_webView.Source?.ToString()));
            Log("navigation_ok: " + SafeHost(_webView.Source?.ToString()));
        }
        else
        {
            SetStatus("Navigation failed: " + e.WebErrorStatus);
            Log("navigation_failed: " + e.WebErrorStatus);
        }
        UpdateToolbarState();
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            {
                _context.OpenFromNewWindow(e.Uri);
                return;
            }
            if (IsRobloxProtocol(uri.Scheme))
            {
                LaunchRobloxProtocol(uri.AbsoluteUri);
                return;
            }
        }
        SetStatus("Blocked a popup with a non-web scheme.");
    }

    public void NavigateExternal(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            SetStatus("Invalid URL.");
            return;
        }
        if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        {
            if (!_initialized)
            {
                _pendingNavigation = url;
                return;
            }
            _webView.CoreWebView2.Navigate(url);
            return;
        }
        if (IsRobloxProtocol(uri.Scheme))
        {
            LaunchRobloxProtocol(url);
            return;
        }
        SetStatus("Blocked URL scheme.");
    }

    private async Task NavigateFromAddressAsync()
    {
        string text = _address.Text.Trim();
        if (text.Length == 0) return;
        if (!text.Contains("://", StringComparison.Ordinal))
        {
            if (text.StartsWith("about:", StringComparison.OrdinalIgnoreCase) || IsRobloxProtocol(text.Split(':')[0]))
            {
                // leave as is
            }
            else
            {
                text = "https://" + text;
            }
        }
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri))
        {
            SetStatus("Invalid address.");
            return;
        }
        if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        {
            NavigateExternal(text);
        }
        else if (IsRobloxProtocol(uri.Scheme))
        {
            LaunchRobloxProtocol(text);
        }
        else
        {
            SetStatus("Only http, https, and Roblox links are allowed.");
        }
        await Task.CompletedTask;
    }

    private void ShowStartPage()
    {
        _pendingNavigation = null;
        if (!_initialized) return;
        _showingLocalPage = true;
        _webView.CoreWebView2.NavigateToString(BuildStartPage());
    }

    private void UpdateAddressFromSource()
    {
        try
        {
            string source = _webView.Source?.ToString() ?? "";
            if (source.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return;
            if (_address.Text != source) _address.Text = source;
            UpdateToolbarState();
        }
        catch { }
    }

    private void UpdateToolbarState()
    {
        try
        {
            _back.Enabled = _webView.CanGoBack;
            _forward.Enabled = _webView.CanGoForward;
        }
        catch { }
    }

    private void UpdateTitle()
    {
        try
        {
            string? title = _webView.CoreWebView2?.DocumentTitle;
            Text = string.IsNullOrWhiteSpace(title)
                ? "Roblox Isolated Browser"
                : title + " - Roblox Isolated Browser";
        }
        catch { }
    }

    private static bool IsRobloxProtocol(string scheme) =>
        scheme.Equals("roblox", StringComparison.OrdinalIgnoreCase) ||
        scheme.Equals("roblox-player", StringComparison.OrdinalIgnoreCase);

    private void LaunchRobloxProtocol(string url)
    {
        try
        {
            // ShellExecute runs in this process's (environment account) context.
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            Log("roblox_protocol_handoff");
        }
        catch (Exception ex)
        {
            SetStatus("Could not hand the link to Roblox.");
            Log("roblox_protocol_error: " + ex.Message);
        }
    }

    private void SetStatus(string text)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { try { BeginInvoke(() => _statusLabel.Text = text); } catch { } return; }
        _statusLabel.Text = text;
    }

    private static string SafeHost(string? url)
    {
        if (string.IsNullOrEmpty(url)) return "";
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : "local page";
    }

    private static string BuildStartPage() => """
        <!doctype html>
        <html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
        <style>
          body{margin:0;font-family:'Segoe UI',sans-serif;background:#141414;color:#e8e8e8;display:flex;align-items:center;justify-content:center;min-height:100vh}
          .card{max-width:640px;padding:36px;border:1px solid #303030;border-radius:12px;background:#1c1c1c}
          h1{font-size:24px;margin:0 0 8px} p{color:#b5b5b5;line-height:1.5}
          a{color:#7cc4ff;text-decoration:none} a:hover{text-decoration:underline}
          .links{margin-top:20px;display:flex;gap:18px;flex-wrap:wrap}
          code{background:#282828;padding:2px 6px;border-radius:4px}
        </style></head>
        <body><div class="card">
          <h1>Roblox Isolated Browser</h1>
          <p>This is the environment's internal browser. It runs under the isolated environment account and every network connection it makes is forced through the WireGuard VPN by the Windows firewall kill switch.</p>
          <p>Only http, https, and Roblox links are allowed. Other URL schemes are blocked.</p>
          <div class="links">
            <a href="https://www.roblox.com/">Roblox</a>
            <a href="https://en.help.roblox.com/">Roblox Help</a>
            <a href="https://www.cloudflare.com/cdn-cgi/trace">VPN trace</a>
          </div>
          <p style="margin-top:24px;font-size:12px;color:#777">Type an address in the bar above or open a link from Roblox.</p>
        </div></body></html>
        """;

    private void Cleanup()
    {
        try
        {
            if (_webView.CoreWebView2 != null)
            {
                _webView.CoreWebView2.NavigationStarting -= OnNavigationStarting;
                _webView.CoreWebView2.NavigationCompleted -= OnNavigationCompleted;
                _webView.CoreWebView2.NewWindowRequested -= OnNewWindowRequested;
            }
            _webView.Dispose();
        }
        catch { }
    }

    private static void Log(string message)
    {
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RobloxVPN", "Logs");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "browser.log"),
                $"{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} {message}{Environment.NewLine}");
        }
        catch { }
    }
}
