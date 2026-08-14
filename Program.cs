using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace ThemeToggleTray;

static class Program
{
    [STAThread]
    static void Main()
    {
        // Wait briefly rather than bailing out immediately: when the app relaunches itself from its
        // install location, the outgoing instance still holds the mutex for a moment.
        using var single = new Mutex(false, @"Local\ThemeToggleTray");

        bool acquired;
        try { acquired = single.WaitOne(TimeSpan.FromSeconds(5)); }
        catch (AbandonedMutexException) { acquired = true; }
        if (!acquired) return;

        try
        {
            ApplicationConfiguration.Initialize();
            Application.Run(new TrayContext());
        }
        finally
        {
            single.ReleaseMutex();
        }
    }
}

static class Native
{
    public const uint WM_SETTINGCHANGE = 0x001A;
    public const uint SMTO_ABORTIFHUNG = 0x0002;
    public const int REG_NOTIFY_CHANGE_LAST_SET = 0x0004;
    public static readonly IntPtr HWND_BROADCAST = new(0xFFFF);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, IntPtr wParam, string lParam,
        uint flags, uint timeoutMs, out IntPtr result);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern int RegNotifyChangeKeyValue(SafeRegistryHandle key,
        [MarshalAs(UnmanagedType.Bool)] bool watchSubtree, int notifyFilter,
        SafeWaitHandle eventHandle, [MarshalAs(UnmanagedType.Bool)] bool asynchronous);
}

/// <summary>The two per-user DWORDs Windows (and PowerToys Light Switch) use for light/dark mode.</summary>
static class Theme
{
    public const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public static bool AppsLight => Read("AppsUseLightTheme");
    public static bool SystemLight => Read("SystemUsesLightTheme");

    static bool Read(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
        // A missing value means light, which is the Windows default.
        return key?.GetValue(name) is not int value || value != 0;
    }

    public static void Set(bool light, SwitchTargets targets)
    {
        using (var key = Registry.CurrentUser.CreateSubKey(PersonalizeKey))
        {
            int value = light ? 1 : 0;
            if (targets.Apps) key.SetValue("AppsUseLightTheme", value, RegistryValueKind.DWord);
            if (targets.System) key.SetValue("SystemUsesLightTheme", value, RegistryValueKind.DWord);
        }

        // SendMessageTimeout, not SendMessage: one hung top-level window would otherwise block us forever.
        Native.SendMessageTimeoutW(Native.HWND_BROADCAST, Native.WM_SETTINGCHANGE, IntPtr.Zero,
            "ImmersiveColorSet", Native.SMTO_ABORTIFHUNG, 100, out _);
    }
}

/// <summary>Which of the two values to write, taken from Light Switch's own settings so we behave identically.</summary>
readonly record struct SwitchTargets(bool Apps, bool System)
{
    public static SwitchTargets Load()
    {
        try
        {
            string path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "PowerToys", "LightSwitch", "settings.json");

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var properties = doc.RootElement.GetProperty("properties");
            var targets = new SwitchTargets(Flag(properties, "changeApps"), Flag(properties, "changeSystem"));

            // Both off would make the tray icon inert; fall back rather than ship a dead toggle.
            return targets.Apps || targets.System ? targets : new SwitchTargets(true, true);
        }
        catch
        {
            // PowerToys is free to move or reshape this file. Not being able to read it is not an error.
            return new SwitchTargets(true, true);
        }

        static bool Flag(JsonElement properties, string name) =>
            !properties.TryGetProperty(name, out var property)
            || !property.TryGetProperty("value", out var value)
            || value.ValueKind != JsonValueKind.False;
    }
}

/// <summary>
/// Keeps the exe somewhere permanent. The startup entry records an absolute path, so enabling it
/// while running from a throwaway location would leave a broken entry the moment that folder is
/// tidied up.
/// </summary>
static class SelfInstall
{
    public static string CurrentExe => Environment.ProcessPath ?? Application.ExecutablePath;

    public static string InstallDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ThemeToggleTray");

    public static string InstalledExe => Path.Combine(InstallDirectory, "ThemeToggleTray.exe");

    public static bool IsInstalled =>
        string.Equals(Path.GetFullPath(CurrentExe), InstalledExe, StringComparison.OrdinalIgnoreCase);

    public static bool TryInstall(out string error)
    {
        try
        {
            Directory.CreateDirectory(InstallDirectory);
            // Safe despite running from it: Windows permits an executing image to be read.
            // Overwriting is safe too, since the mutex guarantees no other instance is running.
            File.Copy(CurrentExe, InstalledExe, overwrite: true);
            error = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return false;
        }
    }
}

/// <summary>An <see cref="Icon"/> that owns its underlying HICON, because Bitmap.GetHicon leaks otherwise.</summary>
sealed class ManagedIcon : IDisposable
{
    readonly IntPtr _handle;

    public Icon Icon { get; }

    public ManagedIcon(Bitmap bitmap)
    {
        _handle = bitmap.GetHicon();
        Icon = Icon.FromHandle(_handle);
    }

    public void Dispose()
    {
        Icon.Dispose();
        Native.DestroyIcon(_handle);
    }
}

static class IconFactory
{
    // Segoe Fluent Icons: E706 = Brightness, E708 = QuietHours (a moon).
    const string SunGlyph = "";
    const string MoonGlyph = "";

    public static ManagedIcon Build(bool dark, bool taskbarDark)
    {
        int size = Math.Max(SystemInformation.SmallIconSize.Width, 16);
        using var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);

        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            // Keep the icon legible: the tray sits on the taskbar, which has its own theme.
            var colour = taskbarDark ? Color.White : Color.Black;
            if (!TryDrawGlyph(g, size, dark, colour)) DrawFallback(g, size, dark, colour);
        }

        return new ManagedIcon(bitmap);
    }

    static bool TryDrawGlyph(Graphics g, int size, bool dark, Color colour)
    {
        foreach (string name in new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" })
        {
            FontFamily family;
            try { family = new FontFamily(name); }
            catch (ArgumentException) { continue; }

            using (family)
            using (var font = new Font(family, size * 0.72f, GraphicsUnit.Pixel))
            using (var brush = new SolidBrush(colour))
            using (var format = new StringFormat
                   { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.DrawString(dark ? MoonGlyph : SunGlyph, font, brush,
                    new RectangleF(0, 0, size, size), format);
            }

            return true;
        }

        return false;
    }

    static void DrawFallback(Graphics g, int size, bool dark, Color colour)
    {
        using var brush = new SolidBrush(colour);
        float pad = size * 0.15f;
        var disc = new RectangleF(pad, pad, size - 2 * pad, size - 2 * pad);

        if (!dark)
        {
            g.FillEllipse(brush, disc);
            return;
        }

        // Crescent: a disc with a second, offset disc punched out of it.
        using var full = new GraphicsPath();
        full.AddEllipse(disc);

        var bite = disc;
        bite.Offset(size * 0.28f, -size * 0.12f);
        using var cutout = new GraphicsPath();
        cutout.AddEllipse(bite);

        using var region = new Region(full);
        region.Exclude(cutout);
        g.FillRegion(brush, region);
    }
}

/// <summary>
/// Watches the Personalize key so the icon reflects reality no matter who changed the theme —
/// us, the Light Switch hotkey, or the Settings app. Event-driven; nothing is polled.
/// </summary>
sealed class ThemeWatcher : IDisposable
{
    readonly RegistryKey _key;
    readonly ManualResetEvent _signal = new(false);
    readonly ManualResetEvent _stop = new(false);
    readonly Action _onChange;
    readonly Thread _thread;
    volatile bool _disposed;

    public ThemeWatcher(Action onChange)
    {
        _onChange = onChange;
        _key = Registry.CurrentUser.OpenSubKey(Theme.PersonalizeKey)
               ?? Registry.CurrentUser.CreateSubKey(Theme.PersonalizeKey);

        // A dedicated thread, deliberately not the thread pool: RegNotifyChangeKeyValue must be
        // called from a persistent thread, or the event is signalled every time the calling pool
        // thread terminates rather than only on a real registry change.
        _thread = new Thread(Loop) { IsBackground = true, Name = "ThemeWatcher" };
        _thread.Start();
    }

    void Loop()
    {
        var handles = new WaitHandle[] { _signal, _stop };

        while (!_disposed)
        {
            _signal.Reset();

            // Each call reports a single change, so this is re-armed on every pass.
            int result = Native.RegNotifyChangeKeyValue(_key.Handle, false,
                Native.REG_NOTIFY_CHANGE_LAST_SET, _signal.SafeWaitHandle, true);

            // If it can't be armed, give up quietly: SystemEvents still covers the common cases.
            if (result != 0) return;

            if (WaitHandle.WaitAny(handles) != 0 || _disposed) return;

            _onChange();
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _stop.Set();
        _thread.Join(TimeSpan.FromSeconds(1));

        _key.Dispose();
        _signal.Dispose();
        _stop.Dispose();
    }
}

sealed class TrayContext : ApplicationContext
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunValue = "ThemeToggleTray";

    readonly SwitchTargets _targets = SwitchTargets.Load();
    readonly Control _marshal = new();
    readonly NotifyIcon _notifyIcon;
    readonly ToolStripMenuItem _startupItem;
    readonly ThemeWatcher _watcher;
    ManagedIcon? _icon;

    public TrayContext()
    {
        _ = _marshal.Handle; // Force handle creation so the watcher thread can BeginInvoke onto us.

        _startupItem = new ToolStripMenuItem("Start with Windows", null, (_, _) => ToggleStartup())
        {
            Checked = IsStartupEnabled(),
        };

        var menu = new ContextMenuStrip();
        menu.Items.Add(_startupItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Exit", null, (_, _) => ExitThread()));

        _notifyIcon = new NotifyIcon { ContextMenuStrip = menu, Visible = true };
        // MouseClick, not Click: Click also fires on right-click and would toggle while opening the menu.
        _notifyIcon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Toggle(); };

        Refresh();

        _watcher = new ThemeWatcher(RefreshOnUiThread);
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    bool CurrentlyLight => _targets.Apps ? Theme.AppsLight : Theme.SystemLight;

    void Toggle()
    {
        Theme.Set(!CurrentlyLight, _targets);
        Refresh(); // The watcher will fire too; refreshing twice is harmless and this feels instant.
    }

    void Refresh()
    {
        bool dark = !CurrentlyLight;

        var next = IconFactory.Build(dark, taskbarDark: !Theme.SystemLight);
        var previous = _icon;
        _icon = next;
        _notifyIcon.Icon = next.Icon;
        previous?.Dispose(); // Only after the tray holds the new handle.

        _notifyIcon.Text = dark ? "Theme: Dark — click for Light" : "Theme: Light — click for Dark";
    }

    void RefreshOnUiThread()
    {
        if (_marshal.IsDisposed || !_marshal.IsHandleCreated) return;
        try { _marshal.BeginInvoke(Refresh); }
        catch (ObjectDisposedException) { /* shutting down */ }
        catch (InvalidOperationException) { /* handle went away mid-call */ }
    }

    void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General
            or UserPreferenceCategory.VisualStyle
            or UserPreferenceCategory.Color)
        {
            RefreshOnUiThread();
        }
    }

    void OnDisplaySettingsChanged(object? sender, EventArgs e) => RefreshOnUiThread();

    static bool IsStartupEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunValue) is string;
    }

    static void SetStartupPath(string exe)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        key.SetValue(RunValue, $"\"{exe}\"", RegistryValueKind.String);
    }

    void ToggleStartup()
    {
        if (_startupItem.Checked)
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            key.DeleteValue(RunValue, throwOnMissingValue: false);
            _startupItem.Checked = false;
            return;
        }

        if (SelfInstall.IsInstalled)
        {
            SetStartupPath(SelfInstall.CurrentExe);
            _startupItem.Checked = true;
            return;
        }

        // Running from wherever it was unzipped to. Move somewhere permanent before recording a
        // startup path, then hand over to the installed copy.
        if (!SelfInstall.TryInstall(out string error))
        {
            MessageBox.Show($"Could not install to:\n\n{SelfInstall.InstallDirectory}\n\n{error}",
                "ThemeToggleTray", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        SetStartupPath(SelfInstall.InstalledExe);

        MessageBox.Show(
            $"ThemeToggleTray has been copied to:\n\n{SelfInstall.InstalledExe}\n\n"
            + "It now runs from there, so the copy you started can be deleted.",
            "ThemeToggleTray", MessageBoxButtons.OK, MessageBoxIcon.Information);

        Process.Start(SelfInstall.InstalledExe);
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            _watcher?.Dispose();

            _notifyIcon.Visible = false; // Remove now, rather than leaving a ghost icon until hover.
            _notifyIcon.Dispose();
            _icon?.Dispose();
            _marshal.Dispose();
        }

        base.Dispose(disposing);
    }
}
