using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;

namespace RobloxIsoBrowser;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        string sid = WindowsIdentity.GetCurrent().User?.Value ?? "nouser";
        string mutexName = @"Local\RobloxIsoBrowser_Mutex_" + sid;
        string pipeName = "RobloxIsoBrowser_Pipe_" + sid;
        var urls = ExtractUrls(args);

        using var mutex = new Mutex(true, mutexName, out bool createdNew);
        if (!createdNew)
        {
            try
            {
                if (mutex.WaitOne(0)) createdNew = true;
            }
            catch (AbandonedMutexException)
            {
                createdNew = true;
            }
        }

        if (!createdNew)
        {
            SendToRunningInstance(pipeName, urls);
            return;
        }

        var context = new BrowserAppContext(pipeName, urls);
        context.StartPipeServer();
        Application.Run(context);
    }

    private static List<string> ExtractUrls(string[] args)
    {
        var urls = new List<string>();
        foreach (var raw in args)
        {
            var arg = raw?.Trim();
            if (string.IsNullOrEmpty(arg)) continue;
            if (arg.StartsWith("--", StringComparison.Ordinal) || arg.StartsWith("-", StringComparison.Ordinal) && arg.Length == 2)
                continue;
            urls.Add(arg);
        }
        return urls;
    }

    private static void SendToRunningInstance(string pipeName, List<string> urls)
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
                client.Connect(700);
                using var writer = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = true };
                if (urls.Count == 0)
                {
                    writer.WriteLine("SHOW");
                }
                else
                {
                    foreach (var url in urls)
                        writer.WriteLine("OPEN " + url.Replace("\r", "").Replace("\n", ""));
                }
                return;
            }
            catch
            {
                Thread.Sleep(450);
            }
        }
    }
}

internal sealed class BrowserAppContext : ApplicationContext
{
    private readonly string _pipeName;
    private readonly CancellationTokenSource _pipeCts = new();
    private readonly List<BrowserForm> _forms = new();
    private readonly object _formsLock = new();
    private readonly Queue<string> _pendingUrls = new();

    public BrowserAppContext(string pipeName, IEnumerable<string> initialUrls)
    {
        _pipeName = pipeName;
        foreach (var url in initialUrls) _pendingUrls.Enqueue(url);
        OpenWindow();
    }

    public void StartPipeServer()
    {
        _ = Task.Run(PipeLoopAsync);
    }

    private async Task PipeLoopAsync()
    {
        while (!_pipeCts.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    _pipeName, PipeDirection.In, 4, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(_pipeCts.Token).ConfigureAwait(false);
                using var reader = new StreamReader(server, Encoding.UTF8);
                string? line;
                while ((line = await reader.ReadLineAsync(_pipeCts.Token).ConfigureAwait(false)) != null)
                {
                    HandlePipeLine(line);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                try { await Task.Delay(250, _pipeCts.Token).ConfigureAwait(false); }
                catch { return; }
            }
        }
    }

    private void HandlePipeLine(string line)
    {
        line = line.Trim();
        if (line.Length == 0) return;
        if (line == "SHOW")
        {
            RunOnUi(() =>
            {
                var form = ActiveBrowser();
                if (form != null) { if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal; form.Activate(); }
            });
            return;
        }
        if (line.StartsWith("OPEN ", StringComparison.Ordinal))
        {
            string url = line.Substring(5).Trim();
            if (url.Length > 0) RunOnUi(() => OpenInActiveWindow(url));
        }
    }

    private void RunOnUi(Action action)
    {
        var form = ActiveBrowser();
        if (form == null || form.IsDisposed) return;
        try
        {
            if (form.InvokeRequired) form.BeginInvoke(action);
            else action();
        }
        catch
        {
            // Window may have closed between check and invoke.
        }
    }

    private BrowserForm? ActiveBrowser()
    {
        lock (_formsLock)
        {
            return _forms.LastOrDefault(f => !f.IsDisposed) ?? _forms.FirstOrDefault(f => !f.IsDisposed);
        }
    }

    public BrowserForm OpenWindow(string? url = null)
    {
        BrowserForm? form = null;
        lock (_formsLock)
        {
            form = new BrowserForm(this, url, formIsFirst: _forms.Count == 0);
            _forms.Add(form);
        }
        form.FormClosed += (_, _) =>
        {
            bool last;
            lock (_formsLock)
            {
                _forms.Remove(form);
                last = _forms.Count == 0;
            }
            if (last)
            {
                _pipeCts.Cancel();
                ExitThread();
            }
        };
        form.Show();
        return form;
    }

    private void OpenInActiveWindow(string url)
    {
        var form = ActiveBrowser();
        if (form == null)
        {
            OpenWindow(url);
            return;
        }
        form.NavigateExternal(url);
        if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal;
        form.Activate();
    }

    public string? NextPendingUrl()
    {
        lock (_pendingUrls)
        {
            return _pendingUrls.Count > 0 ? _pendingUrls.Dequeue() : null;
        }
    }

    public void OpenFromNewWindow(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            OpenWindow(url);
        }
    }
}
