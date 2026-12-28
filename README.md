# 安乐果园 · 独立 Windows 桌面壁纸宿主（解耦兼容版）

这是一个面向 [anle-orchard/anle-orchard-source](https://github.com/anle-orchard/anle-orchard-source) 的**零侵入独立 Windows 桌面壁纸程序**（.NET 8 WinForms + Microsoft Edge WebView2），已适配最新「新日常」及 `.orchard` 存档导出/导入版本。

## 版权与素材边界
- 本程序**不包含、不打包、不分发**任何安乐果园的美术贴图、音频、角色轮廓或成品网页，严格遵循上游 `NOTICE.md`。
- 使用时只需前往官方成品网页仓库 [anle-orchard/anle-orchard.github.io](https://github.com/anle-orchard/anle-orchard.github.io) 点击 **Code → Download ZIP**，把下载的 `.zip` 直接拖进程序窗口（或在托盘菜单选择 `.zip` / 本地离线 `.html`）即可自动解压并启动。

## 为什么采用解耦架构？
1. **无缝兼容上游后续更新**：不修改原仓库的任何 `src/*.js` 游戏核心代码。未来原作者发布新版本时，只需在托盘里选择新版的离线 HTML 文件即可获得全部新功能，原有 WebView2 存档（保存在 `%LOCALAPPDATA%\AnleOrchardWallpaper\WebViewProfile`）也会自动保留。
2. **混合协议支持**：内嵌的 `WallpaperBridge.js` 通过无侵入脚本协调帧率、可见性存盘、HUD 显隐，并配合上游 `cadence.js` 避免壁纸限帧时误触发低分辨率降级；如果上游后续接受了 Issue 中建议的官方控制钩子（`window.__anleWallpaperHook`），本宿主会自动优先使用官方协议。

## 核心特性
- **一键导入 GitHub Download ZIP（支持拖拽）**：直接拖入或选择 `anle-orchard.github.io-main.zip`（或离线打包 ZIP / 本地 `.html`），自动剥离 GitHub 外层目录、防 Zip Slip 安全校验并解压到独立版本目录；误导入纯源码包（`anle-orchard-source`）时自动给出明确引导提示；后续覆盖升级不丢旧存档与相册。
- **Win10 / Win11 24H2–26H2 兼容的桌面挂接**：显式区分 Windows 11 24H2+（Raised Desktop：`Progman` 下 `SHELLDLL_DefView` 后方的合成层）与经典 Windows 10 / Win11 23H2 兄弟 `WorkerW` 层级，并监听 `TaskbarCreated` 在资源管理器重启后自动恢复壁纸。
- **桌面快捷方式始终可见的「互动模式」**：壁纸模式与互动模式均常驻在桌面快捷方式层（`SHELLDLL_DefView`）后方且位于任务栏上方，永远不遮挡桌面快捷方式、不覆盖当前打开的任何应用、不在任务栏产生多余图标；切入互动模式后自动淡入游戏 HUD 并通过 WebView2 DevTools Protocol（`Input.dispatchMouseEvent`）透传真实鼠标点击、悬停、拖拽与滚轮缩放。每次启动默认进入壁纸模式。
- **Win11 Fluent 风格系统托盘菜单**：自动适配 Windows 11 浅色/深色系统主题，启用原生 DWM 圆角与柔和描边、圆角胶囊悬停高亮、矢量单选点/勾选图标与实时运行状态灯。
- **完整兼容最新版功能**：支持相册照片 `.png` 与新版 `.orchard` 存档导出弹窗（`DownloadStarting`）、`.orchard` 存档导入、音频自动播放授权、以及游戏内原生全屏/陪伴小窗消息响应。
- **深度遮挡休眠（接近 0% GPU/CPU）**：检测全屏应用、最大化窗口与系统锁屏，暂停时先通过标准 `visibilitychange` 触发游戏 `life.save()` 存盘，再调用 `CoreWebView2.TrySuspendAsync()` 挂起渲染进程。
- **独立系统托盘**：支持多显示器切换、限帧（24/30/45/60 FPS，仅在壁纸模式生效，互动窗口保持原生流畅）、**壁纸视角模式切换（「保持当前视角 · 纯隐藏界面」与「联动游戏原生安静观察」实时切换）**、自动静音、隐藏 HUD、可选实验性桌面点击互动（默认关闭）、开机自启。

## 在 Windows 上构建与运行

### 环境要求
- Windows 10 / Windows 11 (x64)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)（仅编译时需要）
- Microsoft Edge WebView2 Runtime（Windows 11 默认自带）

### 一键构建
```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

构建完成后，运行 `publish\AnleOrchardWallpaper.exe`，把从官方网页仓库下载的 `.zip` 直接拖进引导窗口（或在右下角托盘菜单选择 `.zip` / `蜜桃安.html` / `dist\index.html`）即可开始作为桌面壁纸运行。
