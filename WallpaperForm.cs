using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AnleOrchardWallpaper;

internal sealed class WallpaperForm : Form
{
    private const string VirtualHost = "orchard.local";
    private const string VirtualOrigin = "https://orchard.local/";
    private const string SingleFileUrl = "https://orchard.local/index.html";
    private const string WebView2DownloadUrl = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";
    private const int WM_SETTINGCHANGE = 0x001A;
    private const int SPI_SETWORKAREA = 0x002F;

    private readonly HostConfig _config;
    private readonly WebView2 _webView;
    private readonly System.Windows.Forms.Timer _occlusionTimer;
    private readonly System.Windows.Forms.Timer _reattachTimer;
    private readonly System.Windows.Forms.Timer _revealFallbackTimer;
    private readonly DesktopMouseForwarder _mouseForwarder;
    private readonly uint _taskbarCreatedMsg;
    private readonly Queue<DateTime> _recentRecoveries = new();

    private bool _webReady;
    private bool _initialRevealed;
    private bool _isAttachedToDesktop;
    private bool _isSuspended;
    private bool _occludedPaused;
    private bool _sessionLocked;
    private bool _powerSuspended;
    private bool _allowExit;
    private double _cachedMonitorScale = 1.0;
    private bool _cdpMoveInFlight;
    private (int X, int Y, int Buttons)? _pendingCdpMove;
    private byte[]? _singleHtmlBytes;
    private CancellationTokenSource? _suspendCts;

    public event Action? PickFileRequested;
    public event Action<string>? FileDropped;
    public event Action? OpenRepoRequested;
    public event Action? ReturnToWallpaperRequested;
    public event Action? ExitRequested;

    public WallpaperForm(HostConfig config)
    {
        _config = config;
        _taskbarCreatedMsg = Win32Desktop.RegisterTaskbarCreatedMessage();

        Text = "安乐果园 · 桌面壁纸";
        BackColor = Color.FromArgb(248, 245, 242);
        StartPosition = FormStartPosition.Manual;
        // Start tiny & off-screen while WebView2 boots so no white box appears at (0,0),
        // without touching WinForms Form.Opacity (which conflicts with Win32 WS_CHILD / WS_EX_LAYERED).
        Bounds = new Rectangle(-32000, -32000, 1, 1);
        // Set WinForms border/taskbar properties ONCE here. Subsequent mode switches use pure Win32
        // SetWindowLongPtr so WinForms never calls RecreateHandle() on a live WebView2 HWND.
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = BackColor,
            AllowExternalDrop = false
        };
        Controls.Add(_webView);

        _occlusionTimer = new System.Windows.Forms.Timer { Interval = 500 };
        _occlusionTimer.Tick += (_, _) => EvaluateOcclusion();

        _reattachTimer = new System.Windows.Forms.Timer { Interval = 1200 };
        _reattachTimer.Tick += (_, _) =>
        {
            _reattachTimer.Stop();
            if (HasConfiguredHtml && !IsDisposed && IsHandleCreated)
            {
                ApplyModeAndPlacement();
            }
        };

        _revealFallbackTimer = new System.Windows.Forms.Timer { Interval = 1800 };
        _revealFallbackTimer.Tick += (_, _) =>
        {
            _revealFallbackTimer.Stop();
            RevealAfterInitialLoad();
        };

        _mouseForwarder = new DesktopMouseForwarder(
            GetTargetScreen().WorkingArea,
            (kind, localX, localY, buttons, wheelDeltaY) =>
            {
                if (!IsHandleCreated || IsDisposed || !_webReady || !_isAttachedToDesktop || ShouldPauseRendering()) return;
                BeginInvoke(() => DispatchDesktopPointerViaCdp(kind, localX, localY, buttons, wheelDeltaY));
            });

        Shown += async (_, _) => await InitializeWebViewAsync();
        FormClosing += OnFormClosing;
    }

    public void AllowExit() => _allowExit = true;

    protected override void WndProc(ref Message m)
    {
        // Automatically re-attach wallpaper if explorer.exe restarts or taskbar work-area changes (e.g. auto-hide toggle).
        if (HasConfiguredHtml &&
            ((_taskbarCreatedMsg != 0 && m.Msg == (int)_taskbarCreatedMsg) ||
             (m.Msg == WM_SETTINGCHANGE && m.WParam.ToInt32() == SPI_SETWORKAREA)))
        {
            _reattachTimer.Stop();
            _reattachTimer.Start();
        }
        base.WndProc(ref m);
    }

    public Screen GetTargetScreen()
    {
        if (!string.IsNullOrWhiteSpace(_config.MonitorDeviceName))
        {
            var found = Screen.AllScreens.FirstOrDefault(s =>
                string.Equals(s.DeviceName, _config.MonitorDeviceName, StringComparison.OrdinalIgnoreCase));
            if (found is not null) return found;
        }
        return Screen.PrimaryScreen ?? Screen.AllScreens[0];
    }

    public void SetSessionLocked(bool locked)
    {
        _sessionLocked = locked;
        if (!locked)
        {
            _mouseForwarder.ReinstallIfEnabled();
        }
        SyncPauseAndAudio();
    }

    public void OnPowerModeChanged(bool suspending)
    {
        _powerSuspended = suspending;
        if (suspending)
        {
            SyncPauseAndAudio();
        }
        else
        {
            // Delay re-attach & hook recovery slightly after system wake so Explorer & GPU finish resuming.
            _reattachTimer.Stop();
            _reattachTimer.Start();
            SyncPauseAndAudio();
        }
    }

    /// <summary>
    /// Temporarily unhooks WH_MOUSE_LL while a modal file dialog is open so Windows never times out
    /// and silently drops the hook during long user interactions.
    /// </summary>
    public IDisposable SuspendMouseHookTemporarily()
    {
        bool isInteractive = _config.Mode == "interactive";
        bool shouldBeEnabled = _isAttachedToDesktop && (isInteractive || _config.ForwardDesktopClicks);
        _mouseForwarder.SetEnabled(false);
        return new ActionDisposable(() =>
        {
            if (!IsDisposed && IsHandleCreated)
            {
                bool nowInteractive = _config.Mode == "interactive";
                bool nowEnabled = _isAttachedToDesktop && (nowInteractive || _config.ForwardDesktopClicks);
                _mouseForwarder.SetEnabled(shouldBeEnabled && nowEnabled, allowDragAndWheel: nowInteractive);
            }
        });
    }

    private sealed class ActionDisposable(Action onDispose) : IDisposable
    {
        private Action? _onDispose = onDispose;
        public void Dispose()
        {
            Interlocked.Exchange(ref _onDispose, null)?.Invoke();
        }
    }

    public void EvaluateOcclusionNow()
    {
        if (!_isAttachedToDesktop)
        {
            if (_occludedPaused)
            {
                _occludedPaused = false;
                SyncPauseAndAudio();
            }
            return;
        }
        EvaluateOcclusion();
    }

    private bool HasConfiguredHtml =>
        !string.IsNullOrWhiteSpace(_config.HtmlPath) && File.Exists(_config.HtmlPath);

    public void ApplyModeAndPlacement()
    {
        Screen screen = GetTargetScreen();
        Rectangle workArea = screen.WorkingArea;
        _cachedMonitorScale = Win32Desktop.GetMonitorScaleFactor(screen);
        _mouseForwarder.UpdateBounds(workArea);

        // First-run onboarding (no HTML imported yet): show a centered window so the user can drag a ZIP onto it.
        if (!HasConfiguredHtml)
        {
            _occlusionTimer.Stop();
            _mouseForwarder.SetEnabled(false);
            _occludedPaused = false;
            _isAttachedToDesktop = false;

            int w = Math.Min(680, Math.Max(520, (int)(workArea.Width * 0.45)));
            int h = Math.Min(620, Math.Max(480, (int)(workArea.Height * 0.65)));
            var onboardingBounds = new Rectangle(
                workArea.Left + (workArea.Width - w) / 2,
                workArea.Top + (workArea.Height - h) / 2,
                w,
                h);
            Text = "安乐果园 · 导入离线包";
            Win32Desktop.SetOnboardingWindowStyle(Handle, onboardingBounds);
            Activate();
            return;
        }

        // Keep BOTH wallpaper mode and interactive mode attached behind SHELLDLL_DefView so desktop shortcuts
        // always stay visible on top and no active user application is ever covered.
        // In interactive mode, HUD fades in and full CDP Input.dispatchMouseEvent forwarding enables native clicks,
        // hovers, dragging and mouse-wheel zoom right on the desktop layer.
        _isAttachedToDesktop = Win32Desktop.AttachToDesktop(
            Handle,
            workArea,
            keepHiddenUntilReveal: !_initialRevealed);

        bool isInteractive = _config.Mode == "interactive";
        bool enableHook = _isAttachedToDesktop && (isInteractive || _config.ForwardDesktopClicks);
        _mouseForwarder.SetEnabled(enableHook, allowDragAndWheel: isInteractive);
        if (enableHook) _mouseForwarder.ReinstallIfEnabled();
        _occlusionTimer.Start();
        EvaluateOcclusion();

        SyncUpstreamCadenceMode();
        PushConfigToBridge();
        SyncPauseAndAudio();
    }

    /// <summary>
    /// Coordinates upstream main.js mini flag so PixelBudget does not falsely downgrade resolution
    /// when wallpaper mode caps FPS to 24 or 30 FPS (cadence.js treats dt > 36ms as lag unless mini=true).
    /// </summary>
    private void SyncUpstreamCadenceMode()
    {
        if (!_webReady || _webView.CoreWebView2 is null) return;
        if (_config.Mode == "wallpaper")
        {
            _webView.CoreWebView2.PostWebMessageAsString(_config.TargetFps <= 30 ? "mini" : "normal");
        }
        else
        {
            _webView.CoreWebView2.PostWebMessageAsString("normal");
        }
    }

    public void PushConfigToBridge()
    {
        if (!_webReady) return;
        SyncUpstreamCadenceMode();
        SendJsonToBridge(new
        {
            type = "config",
            mode = _config.Mode,
            targetFps = _config.TargetFps,
            cameraMode = _config.WallpaperCameraMode,
            hideHud = _config.HideHudInWallpaper,
            muted = ShouldMuteAudio(),
            forwardClicks = _config.ForwardDesktopClicks,
            paused = ShouldPauseRendering()
        });
    }

    public void LoadConfiguredHtml()
    {
        if (!_webReady || _webView.CoreWebView2 is null) return;
        ResumeWebViewIfNeeded();
        var core = _webView.CoreWebView2;

        if (string.IsNullOrWhiteSpace(_config.HtmlPath) || !File.Exists(_config.HtmlPath))
        {
            _singleHtmlBytes = null;
            _webView.AllowExternalDrop = true;
            core.NavigateToString(BuildOnboardingHtml());
            return;
        }

        _webView.AllowExternalDrop = false;
        string fullPath = Path.GetFullPath(_config.HtmlPath);
        string dir = Path.GetDirectoryName(fullPath) ?? ".";
        string fileName = Path.GetFileName(fullPath);

        // Treat as folder build whenever an assets/ directory sits next to the HTML (covers dist/ and
        // anle-orchard.github.io where index.html is the sole root file alongside assets/) or when
        // index.html has sibling entries.
        bool hasAssetsDir = Directory.Exists(Path.Combine(dir, "assets"));
        bool isFolderBuild = hasAssetsDir ||
            (fileName.Equals("index.html", StringComparison.OrdinalIgnoreCase) &&
             Directory.EnumerateFileSystemEntries(dir).Count() > 1);

        if (isFolderBuild)
        {
            _singleHtmlBytes = null;
            core.SetVirtualHostNameToFolderMapping(
                VirtualHost,
                dir,
                CoreWebView2HostResourceAccessKind.Allow);
            core.Navigate($"https://{VirtualHost}/{Uri.EscapeDataString(fileName)}");
        }
        else
        {
            _singleHtmlBytes = File.ReadAllBytes(fullPath);
            try { core.ClearVirtualHostNameToFolderMapping(VirtualHost); } catch { }
            core.Navigate(SingleFileUrl);
        }
    }

    public void ReloadPage()
    {
        if (_webReady) LoadConfiguredHtml();
    }

    public void SetOnboardingStatus(string text, bool isError = false)
    {
        if (!_webReady || _webView.CoreWebView2 is null || _isSuspended) return;
        string msgJson = JsonSerializer.Serialize(text);
        string errFlag = isError ? "true" : "false";
        _ = _webView.CoreWebView2.ExecuteScriptAsync($"window.__setImportStatus?.({msgJson}, {errFlag});");
    }

    public void UpdateMouseForwarder()
    {
        Screen screen = GetTargetScreen();
        _cachedMonitorScale = Win32Desktop.GetMonitorScaleFactor(screen);
        _mouseForwarder.UpdateBounds(screen.WorkingArea);
        bool isInteractive = _config.Mode == "interactive";
        _mouseForwarder.SetEnabled(_isAttachedToDesktop && (isInteractive || _config.ForwardDesktopClicks), allowDragAndWheel: isInteractive);
        PushConfigToBridge();
    }

    /// <summary>
    /// Dispatches real trusted Chromium pointer/wheel input via WebView2 DevTools Protocol so all HUD buttons,
    /// hovers, dragging, file pickers and scroll-zoom work natively while staying behind desktop shortcuts.
    /// Uses single-flight coalescing for mouseMoved to prevent IPC queue buildup under load.
    /// </summary>
    private void DispatchDesktopPointerViaCdp(string kind, int localPxX, int localPxY, int buttons, int wheelDeltaY)
    {
        if (!_webReady || _webView.IsDisposed || _webView.CoreWebView2 is null || _isSuspended) return;

        if (kind == "move")
        {
            if (_cdpMoveInFlight)
            {
                _pendingCdpMove = (localPxX, localPxY, buttons);
                return;
            }
            _ = SendCoalescedMoveViaCdpAsync(localPxX, localPxY, buttons);
            return;
        }

        double scale = Math.Max(0.75, _cachedMonitorScale);
        double cssX = localPxX / scale;
        double cssY = localPxY / scale;

        string payload = kind switch
        {
            "down" => JsonSerializer.Serialize(new
            {
                type = "mousePressed",
                x = cssX,
                y = cssY,
                button = "left",
                buttons = 1,
                clickCount = 1,
                pointerType = "mouse"
            }),
            "up" => JsonSerializer.Serialize(new
            {
                type = "mouseReleased",
                x = cssX,
                y = cssY,
                button = "left",
                buttons = 0,
                clickCount = 1,
                pointerType = "mouse"
            }),
            "wheel" => JsonSerializer.Serialize(new
            {
                type = "mouseWheel",
                x = cssX,
                y = cssY,
                deltaX = 0,
                deltaY = wheelDeltaY,
                buttons,
                pointerType = "mouse"
            }),
            _ => string.Empty
        };

        if (!string.IsNullOrEmpty(payload))
        {
            _ = DispatchSingleCdpPayloadAsync(payload);
        }
    }

    private async Task SendCoalescedMoveViaCdpAsync(int localPxX, int localPxY, int buttons)
    {
        _cdpMoveInFlight = true;
        try
        {
            (int X, int Y, int Buttons)? next = (localPxX, localPxY, buttons);
            while (next is not null)
            {
                if (IsDisposed || !_webReady || _webView.IsDisposed || _webView.CoreWebView2 is null || _isSuspended)
                    break;

                double scale = Math.Max(0.75, _cachedMonitorScale);
                string payload = JsonSerializer.Serialize(new
                {
                    type = "mouseMoved",
                    x = next.Value.X / scale,
                    y = next.Value.Y / scale,
                    button = next.Value.Buttons != 0 ? "left" : "none",
                    buttons = next.Value.Buttons,
                    pointerType = "mouse"
                });

                await _webView.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", payload);
                next = _pendingCdpMove;
                _pendingCdpMove = null;
            }
        }
        catch
        {
            // Swallow transient COM/disposal exceptions during reload, suspend, or shutdown.
            _pendingCdpMove = null;
        }
        finally
        {
            _cdpMoveInFlight = false;
        }
    }

    private async Task DispatchSingleCdpPayloadAsync(string payload)
    {
        try
        {
            if (IsDisposed || !_webReady || _webView.IsDisposed || _webView.CoreWebView2 is null || _isSuspended)
                return;
            await _webView.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", payload);
        }
        catch
        {
            // Swallow transient COM/disposal exceptions during reload, suspend, or shutdown.
        }
    }

    private async Task InitializeWebViewAsync()
    {
        try
        {
            Directory.CreateDirectory(HostConfig.WebViewProfileDirectory);
            var env = await CoreWebView2Environment.CreateAsync(null, HostConfig.WebViewProfileDirectory);
            await _webView.EnsureCoreWebView2Async(env);
            if (IsDisposed) return;

            var core = _webView.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsBuiltInErrorPageEnabled = false;
            core.Settings.IsWebMessageEnabled = true;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;

            // Inject zero-intrusion compatibility bridge before any page script executes.
            string bridgeScript = ReadEmbeddedBridgeScript();
            await core.AddScriptToExecuteOnDocumentCreatedAsync(bridgeScript);

            core.AddWebResourceRequestedFilter($"https://{VirtualHost}/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) =>
            {
                if (_singleHtmlBytes is not null &&
                    (e.Request.Uri == SingleFileUrl || e.Request.Uri == VirtualOrigin))
                {
                    e.Response = env.CreateWebResourceResponse(
                        new MemoryStream(_singleHtmlBytes, writable: false),
                        200,
                        "OK",
                        "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
                }
            };

            // Keep the game strictly local/offline just like upstream PeachApp.cs.
            core.NavigationStarting += (_, e) =>
            {
                bool allowed =
                    e.Uri.StartsWith(VirtualOrigin, StringComparison.OrdinalIgnoreCase) ||
                    e.Uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ||
                    e.Uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
                    e.Uri.StartsWith("blob:", StringComparison.OrdinalIgnoreCase);
                if (!allowed) e.Cancel = true;
            };
            core.NewWindowRequested += (_, e) => e.Handled = true;

            // Grant Autoplay only for our local virtual origin; deny all other permissions.
            core.PermissionRequested += (_, e) =>
            {
                bool allowAudio = e.PermissionKind == CoreWebView2PermissionKind.Autoplay &&
                    e.Uri.StartsWith(VirtualOrigin, StringComparison.OrdinalIgnoreCase);
                e.State = allowAudio ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
            };
            try
            {
                await core.Profile.SetPermissionStateAsync(
                    CoreWebView2PermissionKind.Autoplay,
                    VirtualOrigin,
                    CoreWebView2PermissionState.Allow);
            }
            catch
            {
                // Older WebView2 runtimes fall back to user gesture activation.
            }

            core.DownloadStarting += OnDownloadStarting;
            core.ProcessFailed += OnProcessFailed;
            core.WebMessageReceived += (_, e) => HandleWebMessage(e);
            core.NavigationCompleted += (_, _) =>
            {
                SyncUpstreamCadenceMode();
                PushConfigToBridge();
                SyncPauseAndAudio();
                RevealAfterInitialLoad();
            };

            _webReady = true;
            ApplyModeAndPlacement();
            _revealFallbackTimer.Start();
            LoadConfiguredHtml();
        }
        catch (Exception ex)
        {
            RevealAfterInitialLoad();
            DialogResult choice = MessageBox.Show(
                $"初始化 WebView2 失败，请确认系统已安装 Microsoft Edge WebView2 Runtime。\n\n是否现在打开微软官方下载页面？\n\n错误详情：{ex.Message}",
                "安乐果园桌面壁纸",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Error);
            if (choice == DialogResult.Yes)
            {
                try
                {
                    Process.Start(new ProcessStartInfo { FileName = WebView2DownloadUrl, UseShellExecute = true });
                }
                catch { }
            }
        }
    }

    private async void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        if (IsDisposed || _allowExit) return;

        // Auto-recover from GPU driver resets / WebView2 renderer crashes (rate-limited to 3 retries / 60s).
        if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited
            or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive
            or CoreWebView2ProcessFailedKind.GpuProcessExited)
        {
            DateTime now = DateTime.UtcNow;
            while (_recentRecoveries.Count > 0 && (now - _recentRecoveries.Peek()).TotalSeconds > 60)
                _recentRecoveries.Dequeue();

            if (_recentRecoveries.Count >= 3) return;
            _recentRecoveries.Enqueue(now);

            try
            {
                _isSuspended = false;
                await Task.Delay(600);
                if (!IsDisposed && _webReady)
                {
                    LoadConfiguredHtml();
                }
            }
            catch
            {
                // Ignore recovery errors if shutting down.
            }
        }
    }

    private void RevealAfterInitialLoad()
    {
        if (_initialRevealed || IsDisposed || !IsHandleCreated) return;
        _initialRevealed = true;
        _revealFallbackTimer.Stop();

        if (_isAttachedToDesktop)
        {
            Win32Desktop.RevealAttachedWindow(Handle);
        }
    }

    /// <summary>
    /// Supports both album photo PNG exports and the new .orchard save archive exports added in upstream web builds.
    /// </summary>
    private async void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        var deferral = e.GetDeferral();
        e.Handled = true;
        try
        {
            await Task.Yield();
            var op = e.DownloadOperation;
            string uri = op.Uri ?? string.Empty;
            string suggestedName = Path.GetFileName(e.ResultFilePath);
            string ext = Path.GetExtension(suggestedName);

            bool fromLocalBlob = uri.StartsWith($"blob:https://{VirtualHost}", StringComparison.OrdinalIgnoreCase);
            bool isPng = ext.Equals(".png", StringComparison.OrdinalIgnoreCase);
            bool isSave = ext.Equals(".orchard", StringComparison.OrdinalIgnoreCase);

            if (!fromLocalBlob || (!isPng && !isSave))
            {
                e.Cancel = true;
                return;
            }

            using var dialog = new SaveFileDialog
            {
                FileName = suggestedName,
                DefaultExt = isSave ? "orchard" : "png",
                Filter = isSave ? "安乐果园存档 (*.orchard)|*.orchard" : "PNG 图片 (*.png)|*.png",
                Title = isSave ? "导出安乐果园存档" : "收藏安乐果园的照片",
                InitialDirectory = Environment.GetFolderPath(
                    isSave ? Environment.SpecialFolder.MyDocuments : Environment.SpecialFolder.MyPictures)
            };

            DialogResult result;
            using (SuspendMouseHookTemporarily())
            {
                result = _isAttachedToDesktop ? dialog.ShowDialog() : dialog.ShowDialog(this);
            }
            if (result != DialogResult.OK)
            {
                e.Cancel = true;
                return;
            }

            e.ResultFilePath = dialog.FileName;
            op.StateChanged += (_, _) =>
            {
                if (op.State == CoreWebView2DownloadState.Completed && !_webView.IsDisposed && isPng)
                {
                    _webView.CoreWebView2?.PostWebMessageAsString("saved");
                }
            };
        }
        catch
        {
            e.Cancel = true;
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void HandleWebMessage(CoreWebView2WebMessageReceivedEventArgs e)
    {
        string raw;
        try
        {
            raw = e.TryGetWebMessageAsString();
        }
        catch
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(raw)) return;
        if (raw == "pick-file")
        {
            PickFileRequested?.Invoke();
            return;
        }
        if (raw == "open-repo")
        {
            OpenRepoRequested?.Invoke();
            return;
        }
        if (raw == "drop-file")
        {
            foreach (object obj in e.AdditionalObjects)
            {
                if (obj is CoreWebView2File file && !string.IsNullOrWhiteSpace(file.Path))
                {
                    FileDropped?.Invoke(file.Path);
                    return;
                }
            }
            SetOnboardingStatus("未能读取拖入的文件路径，请点击下方按钮选择文件。", isError: true);
            return;
        }

        if (raw == "return-wallpaper")
        {
            ReturnToWallpaperRequested?.Invoke();
            return;
        }

        // Handle upstream PeachApp.cs native window mode messages when in desktop interactive mode.
        if (raw is "normal" or "fullscreen" or "mini")
        {
            if (_config.Mode == "interactive" && HasConfiguredHtml && raw == "mini")
            {
                ReturnToWallpaperRequested?.Invoke();
            }
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeProp)) return;
            string? type = typeProp.GetString();

            if (type == "ready")
            {
                SyncUpstreamCadenceMode();
                PushConfigToBridge();
                SyncPauseAndAudio();
            }
        }
        catch
        {
            // Ignore unrecognized page messages.
        }
    }

    private void EvaluateOcclusion()
    {
        if (!_isAttachedToDesktop) return;
        bool occluded = Win32Desktop.IsScreenOccluded(
            GetTargetScreen(),
            Handle,
            _config.PauseOnFullscreen,
            _config.PauseOnMaximized);

        if (occluded != _occludedPaused)
        {
            _occludedPaused = occluded;
            SyncPauseAndAudio();
        }
    }

    private bool ShouldPauseRendering()
    {
        if (_config.ManualPaused || _powerSuspended) return true;
        if (_isAttachedToDesktop)
        {
            if (_sessionLocked && _config.PauseOnLockScreen) return true;
            if (_occludedPaused) return true;
        }
        return false;
    }

    private bool ShouldMuteAudio()
    {
        return ShouldPauseRendering();
    }

    public void SyncPauseAndAudio()
    {
        if (!_webReady || _webView.CoreWebView2 is null) return;
        bool paused = ShouldPauseRendering();

        if (!paused)
        {
            CancelPendingSuspend();
            ResumeWebViewIfNeeded();
            _webView.CoreWebView2.IsMuted = ShouldMuteAudio();
            SendJsonToBridge(new { type = "pause", paused = false });
        }
        else
        {
            _webView.CoreWebView2.IsMuted = true;
            if (!_isSuspended)
            {
                SendJsonToBridge(new { type = "pause", paused = true });
                ScheduleWebViewSuspend();
            }
        }
    }

    private void CancelPendingSuspend()
    {
        if (_suspendCts is not null)
        {
            try { _suspendCts.Cancel(); } catch { }
            _suspendCts.Dispose();
            _suspendCts = null;
        }
    }

    private async void ScheduleWebViewSuspend()
    {
        CancelPendingSuspend();
        var cts = new CancellationTokenSource();
        _suspendCts = cts;
        try
        {
            // Give visibilitychange ~300ms to flush life.save() to localStorage before freezing renderer.
            await Task.Delay(300, cts.Token);
            if (cts.IsCancellationRequested || IsDisposed || !_webReady || _webView.CoreWebView2 is null) return;
            if (!ShouldPauseRendering() || _isSuspended) return;

            bool ok = await _webView.CoreWebView2.TrySuspendAsync();
            if (ok) _isSuspended = true;
        }
        catch (OperationCanceledException)
        {
            // Resumed before suspend kicked in.
        }
        catch
        {
            // Bridge rAF/visibility pause still keeps GPU idle if TrySuspendAsync is unsupported.
        }
    }

    private void ResumeWebViewIfNeeded()
    {
        if (_isSuspended && _webView.CoreWebView2 is not null)
        {
            try { _webView.CoreWebView2.Resume(); } catch { }
            _isSuspended = false;
        }
    }

    private void SendJsonToBridge(object payload)
    {
        if (!_webReady || _webView.CoreWebView2 is null || _isSuspended) return;
        string json = JsonSerializer.Serialize(payload);
        _webView.CoreWebView2.PostWebMessageAsString(json);
    }

    private static string ReadEmbeddedBridgeScript()
    {
        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream("AnleOrchardWallpaper.WallpaperBridge.js");
        if (stream is null) return string.Empty;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static string BuildOnboardingHtml() => """
        <!doctype html>
        <html lang="zh-Hans">
        <head>
          <meta charset="utf-8" />
          <style>
            * { box-sizing: border-box; }
            body {
              margin: 0; min-height: 100vh; display: grid; place-items: center; padding: 24px;
              font-family: "Microsoft YaHei UI", "Segoe UI", sans-serif;
              background: linear-gradient(155deg, #fffaf6, #f5ebe4); color: #2b2329;
            }
            .card {
              width: min(540px, 100%); padding: 28px 30px; background: #ffffffeb;
              border: 1px solid #eadad2; border-radius: 16px;
              box-shadow: 0 12px 32px rgba(66, 32, 42, 0.08);
            }
            h1 { margin: 0 0 8px; font-size: 20px; font-weight: 700; color: #30242c; }
            .sub { margin: 0 0 18px; font-size: 13.5px; line-height: 1.6; color: #675861; }
            .steps {
              margin: 0 0 18px; padding: 14px 16px; background: #fff7f3;
              border: 1px solid #f2dfd6; border-radius: 12px; font-size: 13px; line-height: 1.75;
            }
            .steps b { color: #9f2f50; }
            .dropzone {
              border: 2px dashed #d7b7bf; border-radius: 12px; padding: 24px 16px;
              text-align: center; background: #fffcfd; transition: .16s ease;
              cursor: pointer; margin-bottom: 16px;
            }
            .dropzone.active {
              border-color: #b83b5e; background: #fff0f4; transform: scale(1.01);
            }
            .dropzone strong { display: block; font-size: 15px; color: #3b2a33; margin-bottom: 6px; }
            .dropzone span { font-size: 12.5px; color: #75636d; }
            .actions { display: flex; gap: 10px; flex-wrap: wrap; }
            button {
              padding: 10px 16px; border: 0; border-radius: 10px; font-size: 13.5px;
              font-weight: 600; cursor: pointer; transition: .15s;
            }
            .primary { background: #b83b5e; color: #fff; flex: 1; min-width: 180px; }
            .primary:hover { background: #9f2f50; }
            .secondary { background: #f2e6ea; color: #543743; }
            .secondary:hover { background: #e8d6dc; }
            #status {
              margin-top: 14px; padding: 10px 12px; border-radius: 8px;
              font-size: 13px; line-height: 1.5; display: none; white-space: pre-wrap;
            }
            #status.info { display: block; background: #eef6ff; color: #1e4b7a; border: 1px solid #cde1f8; }
            #status.error { display: block; background: #fff1f2; color: #9f1239; border: 1px solid #fecdd3; }
            .foot { margin-top: 16px; font-size: 11.5px; color: #8c7b84; line-height: 1.5; }
            code { background: #f3e8ec; padding: 1px 5px; border-radius: 4px; font-family: Consolas, monospace; }
          </style>
        </head>
        <body>
          <div class="card">
            <h1>导入安乐果园离线包即可设为桌面壁纸</h1>
            <p class="sub">本壁纸外壳完全解耦，不含任何游戏角色、贴图或音频素材。按下面 3 步导入后即可自动启动：</p>
            <div class="steps">
              1. 打开官方成品网页仓库 <code>anle-orchard/anle-orchard.github.io</code><br />
              2. 点击绿色 <b>Code → Download ZIP</b> 下载压缩包（<b>无需手动解压</b>）<br />
              3. 将下载好的 <code>.zip</code> 直接拖进下方区域，或手动选择 <code>.zip</code> / <code>.html</code>
            </div>
            <div id="dropzone" class="dropzone" onclick="window.chrome?.webview?.postMessage('pick-file')">
              <strong>把下载好的 ZIP 压缩包拖到这里</strong>
              <span>支持 GitHub 官方网页版 ZIP、离线打包 ZIP，或已解压的 index.html / 蜜桃安.html</span>
            </div>
            <div class="actions">
              <button class="primary" onclick="window.chrome?.webview?.postMessage('pick-file')">选择 ZIP 或离线 HTML</button>
              <button class="secondary" onclick="window.chrome?.webview?.postMessage('open-repo')">打开官方网页仓库 (GitHub)</button>
            </div>
            <div id="status"></div>
            <div class="foot">提示：请勿导入纯程序源码仓库（<code>anle-orchard-source</code>）的 ZIP，它不含游戏素材。后续作者更新版本时，重新下载 ZIP 导入即可原地升级，本机存档与相册会自动保留。</div>
          </div>
          <script>
            const dz = document.getElementById('dropzone');
            const st = document.getElementById('status');
            window.__setImportStatus = (msg, isError) => {
              if (!msg) { st.style.display = 'none'; st.className = ''; st.textContent = ''; return; }
              st.className = isError ? 'error' : 'info';
              st.textContent = msg;
            };
            ['dragenter', 'dragover'].forEach(ev => {
              window.addEventListener(ev, e => { e.preventDefault(); dz.classList.add('active'); });
            });
            ['dragleave', 'drop'].forEach(ev => {
              window.addEventListener(ev, e => {
                e.preventDefault();
                if (ev === 'drop' || e.relatedTarget === null) dz.classList.remove('active');
              });
            });
            window.addEventListener('drop', e => {
              e.preventDefault();
              dz.classList.remove('active');
              const files = e.dataTransfer && e.dataTransfer.files;
              if (!files || files.length === 0) return;
              if (window.chrome?.webview?.postMessageWithAdditionalObjects) {
                window.__setImportStatus('正在读取拖入的文件…', false);
                window.chrome.webview.postMessageWithAdditionalObjects('drop-file', files);
              } else {
                window.__setImportStatus('当前运行环境不支持直接拖入，请点击下方按钮选择文件。', true);
              }
            });
          </script>
        </body>
        </html>
        """;

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        // On onboarding window (no HTML imported yet), closing exits cleanly.
        if (!_allowExit && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            if (!HasConfiguredHtml)
            {
                ExitRequested?.Invoke();
            }
            else
            {
                ReturnToWallpaperRequested?.Invoke();
            }
            return;
        }

        CancelPendingSuspend();
        _occlusionTimer.Stop();
        _reattachTimer.Stop();
        _revealFallbackTimer.Stop();
        _occlusionTimer.Dispose();
        _reattachTimer.Dispose();
        _revealFallbackTimer.Dispose();
        _mouseForwarder.Dispose();

        // Use pure Win32 SW_HIDE before detaching/disposing (never Form.Opacity=0 which throws Win32Exception 87
        // when WS_CHILD/WS_EX_LAYERED was mutated via Win32) to guarantee zero crash and zero white flash.
        if (_isAttachedToDesktop)
        {
            Win32Desktop.DetachSilentlyForExit(Handle);
            _isAttachedToDesktop = false;
        }
        else if (IsHandleCreated)
        {
            Win32Desktop.HideWindowSilently(Handle);
        }
        _webView.Dispose();
    }
}
