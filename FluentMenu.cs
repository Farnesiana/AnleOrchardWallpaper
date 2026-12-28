using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AnleOrchardWallpaper;

internal readonly record struct FluentPalette(
    bool IsDark,
    Color Surface,
    Color Border,
    Color Text,
    Color MutedText,
    Color HoverFill,
    Color DangerHoverFill,
    Color DangerText,
    Color PinkDot,
    Color Separator,
    Color StatusActive,
    Color StatusPaused)
{
    public static FluentPalette Current()
    {
        bool isDark = IsSystemDarkTheme();
        return isDark
            ? new FluentPalette(
                IsDark: true,
                Surface: Color.FromArgb(44, 44, 44),
                Border: Color.FromArgb(68, 68, 68),
                Text: Color.FromArgb(245, 245, 245),
                MutedText: Color.FromArgb(166, 166, 166),
                HoverFill: Color.FromArgb(22, 255, 255, 255),
                DangerHoverFill: Color.FromArgb(48, 232, 17, 35),
                DangerText: Color.FromArgb(255, 153, 164),
                PinkDot: Color.FromArgb(244, 127, 155),
                Separator: Color.FromArgb(24, 255, 255, 255),
                StatusActive: Color.FromArgb(74, 222, 128),
                StatusPaused: Color.FromArgb(251, 191, 36))
            : new FluentPalette(
                IsDark: false,
                Surface: Color.FromArgb(249, 249, 249),
                Border: Color.FromArgb(224, 224, 224),
                Text: Color.FromArgb(28, 28, 30),
                MutedText: Color.FromArgb(116, 116, 122),
                HoverFill: Color.FromArgb(13, 0, 0, 0),
                DangerHoverFill: Color.FromArgb(22, 196, 43, 28),
                DangerText: Color.FromArgb(196, 43, 28),
                PinkDot: Color.FromArgb(234, 102, 132),
                Separator: Color.FromArgb(20, 0, 0, 0),
                StatusActive: Color.FromArgb(16, 158, 92),
                StatusPaused: Color.FromArgb(217, 119, 6));
    }

    private static bool IsSystemDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            object? value = key?.GetValue("SystemUsesLightTheme") ?? key?.GetValue("AppsUseLightTheme");
            if (value is int intVal) return intVal == 0;
        }
        catch
        {
            // Fall back to light theme.
        }
        return false;
    }
}

internal static class FluentDwm
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWCP_ROUND = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static void ApplyMenuWindowStyle(IntPtr hwnd, FluentPalette palette)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            int dark = palette.IsDark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

            int corner = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

            int borderColorRef = palette.Border.R | (palette.Border.G << 8) | (palette.Border.B << 16);
            DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderColorRef, sizeof(int));
        }
        catch
        {
            // Older Windows 10 builds without DWMWA_WINDOW_CORNER_PREFERENCE ignore safely.
        }
    }
}

internal enum FluentItemKind
{
    Default,
    Selectable,
    StatusActive,
    StatusPaused,
    Danger
}

internal sealed class FluentMenuTag
{
    public FluentItemKind Kind { get; set; } = FluentItemKind.Default;
    public object? Value { get; set; }
}

/// <summary>
/// Uniformly sized menu item (32px @ 96 DPI) with consistent left column alignment and exact vertical centering.
/// </summary>
internal sealed class FluentMenuItem : ToolStripMenuItem
{
    private readonly int _minWidthDip;
    private readonly int _rowHeightDip;

    public FluentMenuItem(string text, int rowHeightDip = 26, int minWidthDip = 196)
        : base(text)
    {
        _rowHeightDip = rowHeightDip;
        _minWidthDip = minWidthDip;
        Margin = new Padding(0);
    }

    public override Size GetPreferredSize(Size constrainingSize)
    {
        float scale = (Owner?.DeviceDpi ?? 96) / 96f;
        Font font = Font ?? Owner?.Font ?? SystemFonts.MenuFont!;
        Size textSize = TextRenderer.MeasureText(
            Text ?? string.Empty,
            font,
            new Size(int.MaxValue, int.MaxValue),
            TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

        int leftGutter = (int)Math.Round(28 * scale);
        int rightPad = (int)Math.Round((HasDropDownItems ? 28 : 16) * scale);
        int width = Math.Max(leftGutter + textSize.Width + rightPad, (int)Math.Round(_minWidthDip * scale));
        int height = Math.Max(textSize.Height + (int)Math.Round(7 * scale), (int)Math.Round(_rowHeightDip * scale));
        return new Size(width, height);
    }
}

/// <summary>
/// Compact horizontal divider matching Win11 Fluent flyout rhythm.
/// </summary>
internal sealed class FluentSeparator : ToolStripSeparator
{
    public override Size GetPreferredSize(Size constrainingSize)
    {
        float scale = (Owner?.DeviceDpi ?? 96) / 96f;
        return new Size(base.GetPreferredSize(constrainingSize).Width, (int)Math.Round(7 * scale));
    }
}

internal sealed class FluentContextMenuStrip : ContextMenuStrip
{
    private readonly Font _menuFont;
    private FluentPalette _palette;

    public FluentContextMenuStrip()
    {
        _palette = FluentPalette.Current();
        _menuFont = new Font("Microsoft YaHei UI", 9f, FontStyle.Regular, GraphicsUnit.Point);
        DropShadowEnabled = false;
        ShowImageMargin = false;
        ShowCheckMargin = false;
        Padding = new Padding(4, 4, 4, 4);
        Font = _menuFont;
        Renderer = new FluentToolStripRenderer(() => _palette);
        BackColor = _palette.Surface;
        ForeColor = _palette.Text;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _menuFont.Dispose();
        }
        base.Dispose(disposing);
    }

    public void StyleSubMenu(ToolStripMenuItem parentItem)
    {
        if (parentItem.DropDown is ToolStripDropDownMenu dd)
        {
            dd.DropShadowEnabled = false;
            dd.ShowImageMargin = false;
            dd.ShowCheckMargin = false;
            dd.Padding = new Padding(4, 4, 4, 4);
            dd.Font = Font;
            dd.Renderer = Renderer;
            dd.Opening += (_, _) =>
            {
                _palette = FluentPalette.Current();
                dd.BackColor = _palette.Surface;
                dd.ForeColor = _palette.Text;
                if (dd.IsHandleCreated) FluentDwm.ApplyMenuWindowStyle(dd.Handle, _palette);
            };
            dd.Opened += (_, _) =>
            {
                SnapSubMenuFlushToParent(parentItem, dd);
                if (dd.IsHandleCreated)
                {
                    dd.BeginInvoke(() =>
                    {
                        if (!dd.IsDisposed && dd.Visible) SnapSubMenuFlushToParent(parentItem, dd);
                    });
                }
            };
            dd.HandleCreated += (_, _) => FluentDwm.ApplyMenuWindowStyle(dd.Handle, _palette);
        }
    }

    private static void SnapSubMenuFlushToParent(ToolStripMenuItem parentItem, ToolStripDropDownMenu subMenu)
    {
        if (parentItem.Owner is null || !parentItem.Owner.IsHandleCreated || !subMenu.IsHandleCreated) return;
        if (!Win32Desktop.TryGetWindowBounds(parentItem.Owner.Handle, out Rectangle parentBounds)) return;
        if (!Win32Desktop.TryGetWindowBounds(subMenu.Handle, out Rectangle subBounds)) return;

        Rectangle workArea = Screen.FromPoint(parentBounds.Location).WorkingArea;

        // Use Win32 GetWindowRect + SetWindowPos directly because WinForms ignores managed .Location changes on popups.
        bool openedOnLeft = subBounds.Left < parentBounds.Left;
        int targetLeft = openedOnLeft
            ? parentBounds.Left - subBounds.Width + 1
            : parentBounds.Right - 1;

        if (targetLeft + subBounds.Width > workArea.Right)
            targetLeft = parentBounds.Left - subBounds.Width + 1;
        if (targetLeft < workArea.Left)
            targetLeft = parentBounds.Right - 1;

        Point itemScreen = parentItem.Owner.PointToScreen(parentItem.Bounds.Location);
        int targetTop = itemScreen.Y - subMenu.Padding.Top;
        if (targetTop + subBounds.Height > workArea.Bottom)
            targetTop = workArea.Bottom - subBounds.Height;
        if (targetTop < workArea.Top)
            targetTop = workArea.Top;

        Win32Desktop.MovePopupWindow(subMenu.Handle, targetLeft, targetTop);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        FluentDwm.ApplyMenuWindowStyle(Handle, _palette);
    }

    protected override void OnOpening(System.ComponentModel.CancelEventArgs e)
    {
        _palette = FluentPalette.Current();
        BackColor = _palette.Surface;
        ForeColor = _palette.Text;
        if (IsHandleCreated)
        {
            FluentDwm.ApplyMenuWindowStyle(Handle, _palette);
        }
        base.OnOpening(e);
    }
}

internal sealed class FluentToolStripRenderer : ToolStripRenderer
{
    private readonly Func<FluentPalette> _getPalette;

    public FluentToolStripRenderer(Func<FluentPalette> getPalette)
    {
        _getPalette = getPalette;
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        var p = _getPalette();
        using var brush = new SolidBrush(p.Surface);
        e.Graphics.FillRectangle(brush, e.AffectedBounds);
    }

    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
    {
        // Unified flat Fluent surface.
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        // On Windows 11 (Build 22000+), DWM draws the native rounded border via DWMWA_BORDER_COLOR.
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        var p = _getPalette();
        using var pen = new Pen(p.Border, 1f);
        var r = new Rectangle(0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
        e.Graphics.DrawRectangle(pen, r);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        var p = _getPalette();
        float s = (e.ToolStrip?.DeviceDpi ?? 96) / 96f;
        int inset = (int)Math.Round(10 * s);
        int y = e.Item.Height / 2;
        using var pen = new Pen(p.Separator, 1f);
        e.Graphics.DrawLine(pen, inset, y, e.Item.Width - inset, y);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        var p = _getPalette();
        if (!e.Item.Enabled || (!e.Item.Selected && !e.Item.Pressed)) return;

        bool isDanger = e.Item.Tag is FluentMenuTag tag && tag.Kind == FluentItemKind.Danger;
        Color fill = isDanger ? p.DangerHoverFill : p.HoverFill;

        float s = (e.ToolStrip?.DeviceDpi ?? 96) / 96f;
        int hx = (int)Math.Round(3 * s);
        int vy = (int)Math.Round(1 * s);
        int radius = Math.Max(4, (int)Math.Round(4 * s));

        var rect = new Rectangle(hx, vy, e.Item.Width - hx * 2, e.Item.Height - vy * 2);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = CreateRoundedRect(rect, radius);
        using var brush = new SolidBrush(fill);
        e.Graphics.FillPath(brush, path);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        var p = _getPalette();
        var tag = e.Item.Tag as FluentMenuTag;
        float s = (e.ToolStrip?.DeviceDpi ?? 96) / 96f;

        // Shared horizontal column for all indicator dots and all labels, centered optically on row midline.
        float dotCenterX = 16f * s;
        float midY = e.Item.Height / 2f;

        Color textColor;
        if (!e.Item.Enabled)
        {
            textColor = p.MutedText;
        }
        else if (tag?.Kind == FluentItemKind.Danger && (e.Item.Selected || e.Item.Pressed))
        {
            textColor = p.DangerText;
        }
        else
        {
            textColor = p.Text;
        }

        // 1. Live status dot on header row.
        if (tag is not null && tag.Kind is FluentItemKind.StatusActive or FluentItemKind.StatusPaused)
        {
            Color dotColor = tag.Kind == FluentItemKind.StatusActive ? p.StatusActive : p.StatusPaused;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float r = 3.5f * s;
            using var dotBrush = new SolidBrush(dotColor);
            e.Graphics.FillEllipse(dotBrush, dotCenterX - r, midY - r, r * 2f, r * 2f);
        }
        // 2. Unified pink dot indicator for all checked/active items (no checkmarks).
        else if (e.Item is ToolStripMenuItem mi && mi.Checked)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float r = 3.1f * s;
            using var dotBrush = new SolidBrush(p.PinkDot);
            e.Graphics.FillEllipse(dotBrush, dotCenterX - r, midY - r, r * 2f, r * 2f);
        }

        // 3. Draw label with exact optical vertical centering (compensates CJK top internal leading in YaHei UI).
        bool hasSubMenu = e.Item is ToolStripMenuItem smi && smi.HasDropDownItems;
        int textLeft = (int)Math.Round(28 * s);
        int rightReserve = (int)Math.Round((hasSubMenu ? 24 : 12) * s);
        int opticalOffsetY = -(int)Math.Round(1f * s);
        var textRect = new Rectangle(
            textLeft,
            opticalOffsetY,
            Math.Max(10, e.Item.Width - textLeft - rightReserve),
            e.Item.Height);

        TextRenderer.DrawText(
            e.Graphics,
            e.Text ?? string.Empty,
            e.TextFont ?? e.Item.Font,
            textRect,
            textColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        // Handled uniformly with pink dots in OnRenderItemText.
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        var p = _getPalette();
        float s = (e.Item?.Owner?.DeviceDpi ?? 96) / 96f;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        float cx = e.Item is not null ? e.Item.Width - 15f * s : e.ArrowRectangle.Left + e.ArrowRectangle.Width / 2f;
        float cy = e.Item is not null ? e.Item.Height / 2f : e.ArrowRectangle.Top + e.ArrowRectangle.Height / 2f;
        using var pen = new Pen(e.Item?.Enabled == true ? p.MutedText : p.Separator, 1.35f * s)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        PointF[] chevron =
        {
            new(cx - 2f * s, cy - 3.8f * s),
            new(cx + 2f * s, cy),
            new(cx - 2f * s, cy + 3.8f * s)
        };
        e.Graphics.DrawLines(pen, chevron);
    }

    private static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
