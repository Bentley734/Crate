using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

[assembly: TargetFramework(".NETFramework,Version=v4.8")]
[assembly: AssemblyTitle("Crate")]
[assembly: AssemblyProduct("Crate")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]

namespace Crate;

internal static class Host
{
    internal static string Profile { get; private set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Crate");
    internal static string SmokeDirectory { get; private set; }
    internal static bool RolledBack { get; private set; }

    [STAThread]
    internal static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--apply-update")
            return UpdateInstaller.Apply(args, text => MessageBox.Show(text, "Crate update", MessageBoxButtons.OK, MessageBoxIcon.Warning));
        UpdateInstaller.ExpectConfirmation(args);
        RolledBack = UpdateInstaller.AwaitingStartup && Array.IndexOf(args, "--rollback") >= 0;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try
        {
            if (args.Length == 2 && args[0] is "--smoke-test" or "--smoke-welcome")
            {
                SmokeDirectory = Path.GetFullPath(args[1]);
                Profile = Path.Combine(SmokeDirectory, "profiles", Guid.NewGuid().ToString("N"));
            }
            Directory.CreateDirectory(Profile);
#if TESTS
            if (SmokeDirectory != null)
                new Preferences { Destination = Path.Combine(Profile, "Music") }.Save();
#endif
            // Delay the first WebView2 type reference until its embedded assemblies can resolve.
            AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
            {
                var name = new AssemblyName(e.Name).Name;
                return name is "Microsoft.Web.WebView2.Core" or "Microsoft.Web.WebView2.WinForms"
                    ? Assembly.Load(Read(name + ".dll")) : null;
            };
            Run(LoaderFolder(), args.Length > 0 && args[0] is "--demo" or "--smoke-test");
            return Environment.ExitCode;
        }
        catch (Exception error)
        {
            Fail(error);
            return 1;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run(string loader, bool demo)
    {
        CoreWebView2Environment.SetLoaderDllFolderPath(loader);
        using var window = new MainWindow(demo);
        Application.Run(window);
    }

    internal static void Fail(Exception error)
    {
        Environment.ExitCode = 1;
        if (UpdateInstaller.AwaitingStartup) return;
        if (SmokeDirectory != null)
        {
            try { File.WriteAllText(Path.Combine(SmokeDirectory, "error.txt"), error.ToString()); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return;
        }
        MessageBox.Show("Crate couldn't start. Check that Microsoft Edge WebView2 Runtime is installed " +
            "and your Windows account can write to its local app data folder.",
            "Crate", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    static byte[] Read(string name)
    {
        using var source = typeof(Host).Assembly.GetManifestResourceStream("Crate." + name);
        using var buffer = new MemoryStream();
        source.CopyTo(buffer);
        return buffer.ToArray();
    }

    // The native WebView2 loader needs an on-disk path. Each version and architecture
    // gets its own directory so an upgrade never overwrites an in-use library.
    static string LoaderFolder()
    {
        var architecture = !Environment.Is64BitProcess ? "x86" :
            Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE") == "ARM64" ? "arm64" : "x64";
        byte[] loader = Read(architecture + ".WebView2Loader.dll");
        using var sha = SHA256.Create();
        string hash = BitConverter.ToString(sha.ComputeHash(loader)).Replace("-", "");
        string folder = Path.Combine(Profile, "Runtime", hash);
        string file = Path.Combine(folder, "WebView2Loader.dll");
        Directory.CreateDirectory(folder);
        if (!File.Exists(file))
        {
            string temp = Path.Combine(folder, Path.GetRandomFileName());
            try
            {
                File.WriteAllBytes(temp, loader);
                try { File.Move(temp, file); }
                catch (IOException) when (File.Exists(file)) { }
            }
            finally { File.Delete(temp); }
        }
        using var stream = File.OpenRead(file);
        if (BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "") != hash)
            throw new InvalidDataException("Unexpected WebView2 loader checksum.");
        return folder;
    }
}

internal sealed class MainWindow : Form
{
    const string Page = "https://crate.local/";
    const string Headers = "X-Content-Type-Options: nosniff\r\nCache-Control: no-store\r\n" +
        "Content-Security-Policy: default-src 'none'; script-src 'self'; img-src 'self' data:; " +
        "style-src 'self' 'unsafe-inline'; font-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'\r\n";
    readonly WebView2 view = new() { Dock = DockStyle.Fill };
    readonly Controller controller;
    readonly bool demo;
    readonly float scale;
    bool stopping, stopped;

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    public MainWindow(bool demo)
    {
        this.demo = demo;
        Text = "Crate";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        BackColor = view.DefaultBackgroundColor = Color.FromArgb(21, 21, 22);
        StartPosition = FormStartPosition.CenterScreen;
        using (var graphics = Graphics.FromHwnd(IntPtr.Zero)) scale = graphics.DpiX / 96f;
        ClientSize = Scaled(1240, 816);
        if (Host.SmokeDirectory == null)
        {
            Size available = Screen.FromPoint(Cursor.Position).WorkingArea.Size;
            Size Fit(Size size) => new(Math.Min(size.Width, available.Width), Math.Min(size.Height, available.Height));
            Size = Fit(Size);
            MinimumSize = Fit(SizeFromClientSize(Scaled(920, 600)));
        }
        else
        {
            ShowInTaskbar = false;
            Opacity = 0;
        }
        Controls.Add(view);
        controller = new Controller(this, Send, demo);
        Shown += OnShown;
        FormClosing += OnClosing;
        FormClosed += (_, _) => { controller.Dispose(); Icon?.Dispose(); };
    }

    Size Scaled(int w, int h) => new((int)(w * scale), (int)(h * scale));

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = 1;
        if (DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)) != 0)
            DwmSetWindowAttribute(Handle, 19, ref dark, sizeof(int));
    }

    async void OnShown(object sender, EventArgs args)
    {
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Host.Profile, "WebView"));
            if (stopping) return;
            await view.EnsureCoreWebView2Async(env);
            if (stopping) return;
            CoreWebView2 core = view.CoreWebView2;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.NavigationStarting += (_, e) => e.Cancel = e.Uri != Page;
            core.FrameNavigationStarting += (_, e) => e.Cancel = true;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += Resource;
            core.WebMessageReceived += (_, e) =>
            {
                if (stopping || e.Source != Page) return;
                string json = e.WebMessageAsJson;
                // Leave the WebView callback before showing native modal dialogs.
                BeginInvoke(new Action(async () =>
                {
                    if (!stopping) await controller.HandleAsync(json);
                }));
            };
            core.Navigate(Page);
            if (Host.SmokeDirectory != null)
            {
                await SmokeTest(core);
                Close();
            }
        }
        catch (Exception error)
        {
            if (!stopping) { Host.Fail(error); Close(); }
        }
    }

    void Send(object message)
    {
        if (stopping || !IsHandleCreated) return;
        string json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(message);
        void Post()
        {
            if (!stopping) view.CoreWebView2?.PostWebMessageAsJson(json);
        }
        if (!InvokeRequired) Post();
        else
        {
            try { BeginInvoke((Action)Post); }
            catch (InvalidOperationException) when (stopping || IsDisposed) { }
        }
    }

    async void Resource(object sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var deferral = e.GetDeferral();
        var env = view.CoreWebView2.Environment;
        try
        {
            string url = e.Request.Uri;
            string mime = null;
            Stream stream = null;
            if (!stopping && e.Request.Method == "GET" && url.StartsWith(Page, StringComparison.Ordinal))
            {
                string path = new Uri(url).AbsolutePath.Substring(1);
                if (path.StartsWith("art/", StringComparison.Ordinal) &&
                    e.ResourceContext == CoreWebView2WebResourceContext.Image && view.Source?.AbsoluteUri == Page)
                {
                    byte[] bytes = await controller.ArtAsync(Uri.UnescapeDataString(path.Substring(4)));
                    if (stopping) return;
                    if (bytes != null && bytes.Length >= 12)
                    {
                        mime = bytes[0] switch
                        {
                            0x89 => "image/png", 0x47 => "image/gif", 0x52 => "image/webp", _ => "image/jpeg"
                        };
                        stream = new MemoryStream(bytes, false);
                    }
                }
                else if (!path.Contains("/"))
                {
                    if (path.Length == 0) path = "index.html";
                    mime = Path.GetExtension(path) switch
                    {
                        ".html" => "text/html; charset=utf-8", ".css" => "text/css; charset=utf-8",
                        ".js" => "text/javascript; charset=utf-8", ".png" => "image/png",
                        ".jpg" => "image/jpeg", ".svg" => "image/svg+xml", ".woff2" => "font/woff2", _ => null
                    };
                    if (mime != null) stream = typeof(Host).Assembly.GetManifestResourceStream("Crate.Web." + path);
                }
            }
            e.Response = stream == null
                ? env.CreateWebResourceResponse(null, 404, "Not Found", Headers)
                : env.CreateWebResourceResponse(stream, 200, "OK", Headers + "Content-Type: " + mime);
        }
        catch (Exception)
        {
            if (!stopping) e.Response = env.CreateWebResourceResponse(null, 503, "Unavailable", Headers);
        }
        finally
        {
            try { deferral.Complete(); }
            catch (Exception) when (stopping) { }
        }
    }

    async void OnClosing(object sender, FormClosingEventArgs e)
    {
        if (stopped) return;
        e.Cancel = true;
        if (stopping || controller.ApplyingUpdate) return;
        if (Host.SmokeDirectory == null && e.CloseReason == CloseReason.UserClosing && controller.Busy &&
            MessageBox.Show(this, "Cancel unfinished downloads and close Crate?", Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        stopping = true;
        Enabled = false;
        await controller.StopAsync();
        stopped = true;
        BeginInvoke(new Action(Close));
    }

    async Task SmokeTest(CoreWebView2 core)
    {
        async Task Capture(string name)
        {
            await Task.Delay(600);
            using var output = File.Create(Path.Combine(Host.SmokeDirectory, name + ".png"));
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, output);
            if (output.Length < 4096) throw new InvalidDataException("Empty screenshot for " + name);
        }
        for (int i = 0; ; i++)
        {
            await Task.Delay(150);
            if (await core.ExecuteScriptAsync("!!document.querySelector('[data-ready]')") == "true") break;
            if (i >= 99) throw new TimeoutException("The Crate UI never indicated readiness.");
        }
        await Capture(demo ? "desktop" : "welcome");
#if TESTS
        if (demo) await UiChecks.Run(core, Capture);
#endif
        if (demo)
        {
            foreach (var section in new[] { "folders", "tracks", "albums" })
            {
                string click = $"(() => {{document.querySelector('[data-nav={section}]').click();return true}})()";
                if (await core.ExecuteScriptAsync(click) != "true")
                    throw new InvalidOperationException("No navigation button for " + section);
                await Capture(section);
            }
        }
        ClientSize = Scaled(920, 600);
        await Capture(demo ? "small" : "welcome-small");
    }
}
