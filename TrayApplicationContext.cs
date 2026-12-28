using System.Diagnostics;
using System.Reflection;
using Microsoft.Win32;

namespace AnleOrchardWallpaper;

internal sealed class TrayApplicationContext : ApplicationContext
{
    private const string OfficialPagesRepoUrl = "https://github.com/anle-orchard/anle-orchard.github.io";

    private readonly HostConfig _config;
    private readonly WallpaperForm _form;
    private readonly NotifyIcon _trayIcon;
    private readonly FluentContextMenuStrip _menu;
    private readonly Icon _formIcon;

    private bool _importing;
    private ToolStripMenuItem _modeWallpaperItem = null!;
    private ToolStripMenuItem _modeInteractiveItem = null!;
    private ToolStripMenuItem _pauseItem = null!;
    private ToolStripMenuItem _monitorMenu = null!;
    private ToolStripMenuItem _fpsMenu = null!;
    private ToolStripMenuItem _cameraMenu = null!;

    public TrayApplicationContext()
    {
        _config = HostConfig.Load();
        _ = Task.Run(() => PackageImporter.CleanupOldImportedSites(_config.HtmlPath));

        _formIcon = LoadAppIcon(new Size(48, 48));
        _form = new WallpaperForm(_config) { Icon = _formIcon };
        _form.PickFileRequested += PickHtmlOrZipFile;
        _form.FileDropped += path => _ = ImportPackageAsync(path);
        _form.OpenRepoRequested += OpenOfficialPagesRepo;
        _form.ReturnToWallpaperRequested += () => SetMode("wallpaper");
        _form.ExitRequested += ExitThread;

        _menu = BuildMenu();
        _trayIcon = new NotifyIcon
        {
            Icon = LoadAppIcon(SystemInformation.SmallIconSize),
            Text = "安乐果园 · 桌面壁纸",
            ContextMenuStrip = _menu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => ToggleMode();

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        // Keep auto-start registry path up-to-date if the portable single-file EXE was moved.
        if (_config.StartWithWindows)
        {
            Win32Desktop.SetAutoStart(true);
        }

        // Always start in wallpaper mode when a valid HTML/package is already configured so startup
        // never opens in interactive mode; only open the onboarding window if nothing is configured yet.
        if (string.IsNullOrWhiteSpace(_config.HtmlPath) || !File.Exists(_config.HtmlPath))
        {
            _config.Mode = "interactive";
        }
        else
        {
            _config.Mode = "wallpaper";
        }

        _form.Show();
        SyncMenuChecks();
    }

    private FluentContextMenuStrip BuildMenu()
    {
        var menu = new FluentContextMenuStrip();

        _modeWallpaperItem = CreateItem("壁纸模式", FluentItemKind.Selectable, (_, _) => SetMode("wallpaper"));
        _modeInteractiveItem = CreateItem("互动模式", FluentItemKind.Selectable, (_, _) => SetMode("interactive"));
        menu.Items.Add(_modeWallpaperItem);
        menu.Items.Add(_modeInteractiveItem);
        menu.Items.Add(new FluentSeparator());

        menu.Items.Add(CreateItem("更换离线包…", FluentItemKind.Default, (_, _) => PickHtmlOrZipFile()));

        _monitorMenu = CreateItem("目标显示器", FluentItemKind.Default);
        menu.StyleSubMenu(_monitorMenu);
        RebuildMonitorSubmenu();
        menu.Items.Add(_monitorMenu);

        _fpsMenu = CreateItem("帧率上限", FluentItemKind.Default);
        menu.StyleSubMenu(_fpsMenu);
        foreach (int fps in new[] { 24, 30, 45, 60 })
        {
            int captured = fps;
            var item = CreateItem($"{captured} FPS", FluentItemKind.Selectable, (_, _) =>
            {
                _config.TargetFps = captured;
                _config.Save();
                _form.PushConfigToBridge();
                SyncMenuChecks();
            }, captured, minWidthDip: 108);
            _fpsMenu.DropDownItems.Add(item);
        }
        menu.Items.Add(_fpsMenu);

        _cameraMenu = CreateItem("视角模式", FluentItemKind.Default);
        menu.StyleSubMenu(_cameraMenu);
        foreach (var opt in new[]
        {
            (Key: "keep", Label: "保持当前视角（纯隐藏界面）"),
            (Key: "observe", Label: "联动游戏「安静观察」")
        })
        {
            string capturedKey = opt.Key;
            var item = CreateItem(opt.Label, FluentItemKind.Selectable, (_, _) =>
            {
                _config.WallpaperCameraMode = capturedKey;
                _config.Save();
                _form.PushConfigToBridge();
                SyncMenuChecks();
            }, capturedKey, minWidthDip: 206);
            _cameraMenu.DropDownItems.Add(item);
        }
        menu.Items.Add(_cameraMenu);

        _pauseItem = CreateItem("暂停渲染", FluentItemKind.Selectable, (_, _) =>
        {
            _config.ManualPaused = !_config.ManualPaused;
            _config.Save();
            _form.SyncPauseAndAudio();
            SyncMenuChecks();
        });
        menu.Items.Add(_pauseItem);
        menu.Items.Add(new FluentSeparator());

        menu.Items.Add(CreateToggle("壁纸模式隐藏HUD", () => _config.HideHudInWallpaper, v =>
        {
            _config.HideHudInWallpaper = v;
            _form.PushConfigToBridge();
        }));
        menu.Items.Add(CreateToggle("全屏应用时自动休眠", () => _config.PauseOnFullscreen, v =>
        {
            _config.PauseOnFullscreen = v;
            _form.EvaluateOcclusionNow();
        }));
        menu.Items.Add(CreateToggle("最大化窗口时休眠", () => _config.PauseOnMaximized, v =>
        {
            _config.PauseOnMaximized = v;
            _form.EvaluateOcclusionNow();
        }));
        menu.Items.Add(CreateToggle("壁纸模式点击互动", () => _config.ForwardDesktopClicks, v =>
        {
            _config.ForwardDesktopClicks = v;
            _form.UpdateMouseForwarder();
        }));
        menu.Items.Add(CreateToggle("开机自动启动", () => _config.StartWithWindows, v =>
        {
            _config.StartWithWindows = v;
            Win32Desktop.SetAutoStart(v);
        }));
        menu.Items.Add(new FluentSeparator());

        menu.Items.Add(CreateItem("退出", FluentItemKind.Danger, (_, _) => ExitThread()));

        return menu;
    }

    private static FluentMenuItem CreateItem(
        string label,
        FluentItemKind kind,
        EventHandler? onClick = null,
        object? value = null,
        int rowHeightDip = 26,
        int minWidthDip = 204)
    {
        var item = new FluentMenuItem(label, rowHeightDip, minWidthDip)
        {
            Tag = new FluentMenuTag { Kind = kind, Value = value }
        };
        if (onClick is not null) item.Click += onClick;
        return item;
    }

    private FluentMenuItem CreateToggle(string label, Func<bool> getter, Action<bool> setter)
    {
        var item = CreateItem(label, FluentItemKind.Selectable);
        item.Checked = getter();
        item.Click += (_, _) =>
        {
            bool next = !getter();
            setter(next);
            item.Checked = next;
            _config.Save();
        };
        return item;
    }

    private void RebuildMonitorSubmenu()
    {
        foreach (ToolStripItem old in _monitorMenu.DropDownItems)
        {
            old.Dispose();
        }
        _monitorMenu.DropDownItems.Clear();
        var screens = Screen.AllScreens;
        for (int i = 0; i < screens.Length; i++)
        {
            var s = screens[i];
            string dev = s.DeviceName;
            string tag = s.Primary ? "（主屏）" : string.Empty;
            var item = CreateItem($"显示器 {i + 1} · {s.Bounds.Width}×{s.Bounds.Height}{tag}", FluentItemKind.Selectable, (_, _) =>
            {
                _config.MonitorDeviceName = dev;
                _config.Save();
                _form.ApplyModeAndPlacement();
                SyncMenuChecks();
            }, dev, minWidthDip: 204);
            item.Checked = string.IsNullOrEmpty(_config.MonitorDeviceName)
                ? s.Primary
                : string.Equals(_config.MonitorDeviceName, dev, StringComparison.OrdinalIgnoreCase);
            _monitorMenu.DropDownItems.Add(item);
        }
    }

    private void SetMode(string mode)
    {
        if (mode == "wallpaper" && (string.IsNullOrWhiteSpace(_config.HtmlPath) || !File.Exists(_config.HtmlPath)))
        {
            PickHtmlOrZipFile();
            return;
        }
        _config.Mode = mode;
        _config.Save();
        _form.ApplyModeAndPlacement();
        SyncMenuChecks();
    }

    private void ToggleMode()
    {
        SetMode(_config.Mode == "wallpaper" ? "interactive" : "wallpaper");
    }

    private void PickHtmlOrZipFile()
    {
        if (_importing) return;

        using var dialog = new OpenFileDialog
        {
            Title = "选择安乐果园 ZIP 压缩包或离线 HTML 文件",
            Filter = "安乐果园包或网页 (*.zip;*.html;*.htm)|*.zip;*.html;*.htm|ZIP 压缩包 (*.zip)|*.zip|HTML 网页文件 (*.html;*.htm)|*.html;*.htm|所有文件 (*.*)|*.*",
            CheckFileExists = true
        };

        DialogResult dr;
        using (_form.SuspendMouseHookTemporarily())
        {
            dr = dialog.ShowDialog();
        }
        if (dr == DialogResult.OK)
        {
            _ = ImportPackageAsync(dialog.FileName);
        }
    }

    private async Task ImportPackageAsync(string filePath)
    {
        if (_importing) return;
        _importing = true;
        try
        {
            bool isZip = Path.GetExtension(filePath).Equals(".zip", StringComparison.OrdinalIgnoreCase);
            _form.SetOnboardingStatus(isZip ? "正在解压并校验 ZIP 资源包，请稍候…" : "正在加载离线网页…", isError: false);

            ImportResult result = await PackageImporter.ImportPathAsync(filePath);
            if (_form.IsDisposed) return;

            if (!result.Success)
            {
                _form.SetOnboardingStatus(result.Message, isError: true);
                MessageBox.Show(
                    result.Message,
                    "安乐果园桌面壁纸",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }

            _config.HtmlPath = result.EntryHtmlPath;
            _config.Mode = "wallpaper";
            _config.Save();

            _form.ApplyModeAndPlacement();
            _form.LoadConfiguredHtml();
            SyncMenuChecks();

            string activePath = _config.HtmlPath;
            _ = Task.Run(async () =>
            {
                await Task.Delay(3000);
                PackageImporter.CleanupOldImportedSites(activePath);
            });
        }
        finally
        {
            _importing = false;
        }
    }

    private static void OpenOfficialPagesRepo()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = OfficialPagesRepoUrl,
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignore if default browser cannot be launched.
        }
    }

    private void SyncMenuChecks()
    {
        _modeWallpaperItem.Checked = _config.Mode == "wallpaper";
        _modeInteractiveItem.Checked = _config.Mode == "interactive";
        _pauseItem.Checked = _config.ManualPaused;

        foreach (ToolStripMenuItem item in _fpsMenu.DropDownItems)
        {
            item.Checked = item.Tag is FluentMenuTag tag && tag.Value is int fps && fps == _config.TargetFps;
        }
        foreach (ToolStripMenuItem item in _cameraMenu.DropDownItems)
        {
            item.Checked = item.Tag is FluentMenuTag tag && tag.Value is string key && key == _config.WallpaperCameraMode;
        }
        // Only update monitor checkmarks without rebuilding/allocating new menu items on every click.
        var screens = Screen.AllScreens;
        if (_monitorMenu.DropDownItems.Count != screens.Length)
        {
            RebuildMonitorSubmenu();
        }
        else
        {
            string primaryDev = (Screen.PrimaryScreen ?? screens[0]).DeviceName;
            string targetDev = string.IsNullOrEmpty(_config.MonitorDeviceName) ? primaryDev : _config.MonitorDeviceName;
            foreach (ToolStripMenuItem item in _monitorMenu.DropDownItems)
            {
                item.Checked = item.Tag is FluentMenuTag tag &&
                    tag.Value is string dev &&
                    string.Equals(dev, targetDev, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_form.IsDisposed || !_form.IsHandleCreated) return;
        _form.BeginInvoke(() =>
        {
            RebuildMonitorSubmenu();
            _form.ApplyModeAndPlacement();
        });
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (_form.IsDisposed || !_form.IsHandleCreated) return;
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock)
        {
            bool locked = e.Reason == SessionSwitchReason.SessionLock;
            _form.BeginInvoke(() => _form.SetSessionLocked(locked));
        }
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (_form.IsDisposed || !_form.IsHandleCreated) return;
        if (e.Mode is PowerModes.Suspend or PowerModes.Resume)
        {
            bool suspending = e.Mode == PowerModes.Suspend;
            _form.BeginInvoke(() => _form.OnPowerModeChanged(suspending));
        }
    }

    private static Icon LoadAppIcon(Size desiredSize)
    {
        var asm = Assembly.GetExecutingAssembly();
        using Stream? stream = asm.GetManifestResourceStream("AnleOrchardWallpaper.peach.ico");
        if (stream is not null)
        {
            return new Icon(stream, desiredSize);
        }

        return Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
    }

    protected override void ExitThreadCore()
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _trayIcon.Visible = false;
        _trayIcon.Icon?.Dispose();
        _trayIcon.Dispose();
        _menu.Dispose();
        if (!_form.IsDisposed)
        {
            _form.AllowExit();
            _form.Close();
        }
        _formIcon.Dispose();
        base.ExitThreadCore();
    }
}
