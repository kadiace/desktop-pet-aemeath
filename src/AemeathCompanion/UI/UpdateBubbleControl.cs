using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace AemeathCompanion.UI;

/// <summary>
/// Compact pixel-art speech bubble notifying the user that a newer version of Aemeath is available.
/// Styled with PixelPalette to match MusicBubbleControl and PlatformMiniPlayerControl.
/// </summary>
public sealed class UpdateBubbleControl : FrameworkElement
{
    public const double BodyWidth = 224.0;
    public const double BodyHeight = 56.0;
    public const double TailHeight = 10.0;
    public const double SideMargin = 10.0;
    public const double CanvasWidth = BodyWidth + SideMargin * 2.0;
    public const double TotalHeight = BodyHeight + TailHeight;

    private string _latestTag = "NEW";
    private double _tailCenterX = CanvasWidth * 0.5;
    private double _animTime;

    public UpdateBubbleControl()
    {
        Width = CanvasWidth;
        Height = TotalHeight;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        IsHitTestVisible = true;
    }

    public string LatestTag => _latestTag;

    public void SetVersionTag(string? latestTag)
    {
        string normalized = string.IsNullOrWhiteSpace(latestTag) ? "NEW" : latestTag.Trim();
        if (!string.Equals(_latestTag, normalized, StringComparison.Ordinal))
        {
            _latestTag = normalized;
            InvalidateVisual();
        }
    }

    public void UpdateFrame(double dt, double tailCenterX)
    {
        _animTime += dt;
        _tailCenterX = Math.Clamp(tailCenterX, SideMargin + 26.0, SideMargin + BodyWidth - 26.0);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double bx = SideMargin;
        double by = 0.0;
        double bw = BodyWidth;
        double bh = BodyHeight;

        // 1. Pixel-art notched body frame (2px dark outline + plum panel + inner highlight)
        DrawPixelRoundedBox(dc, bx, by, bw, bh, PixelPalette.OutlineDarkBrush, PixelPalette.PanelPlumBrush);

        // Top inner highlight stripe
        dc.DrawRectangle(PixelPalette.PlumBorderBrush, null, new Rect(bx + 4, by + 2, bw - 8, 2));
        // Subtle bottom inner shadow
        dc.DrawRectangle(PixelPalette.BasePlumBrush, null, new Rect(bx + 4, by + bh - 4, bw - 8, 2));

        // Subtle scanlines
        for (double y = by + 6; y < by + bh - 4; y += 4)
        {
            dc.DrawRectangle(PixelPalette.ScanlineBrush, null, new Rect(bx + 4, y, bw - 8, 1));
        }

        // 2. Downward pixel tail pointing to Aemeath's head
        double tx = Math.Round(_tailCenterX / 2.0) * 2.0;
        double tailTop = by + bh - 2;
        // Connect interior seamlessly
        dc.DrawRectangle(PixelPalette.PanelPlumBrush, null, new Rect(tx - 6, tailTop, 12, 2));
        // Row 1
        dc.DrawRectangle(PixelPalette.OutlineDarkBrush, null, new Rect(tx - 8, tailTop, 2, 2));
        dc.DrawRectangle(PixelPalette.OutlineDarkBrush, null, new Rect(tx + 6, tailTop, 2, 2));
        // Row 2
        dc.DrawRectangle(PixelPalette.OutlineDarkBrush, null, new Rect(tx - 6, tailTop + 2, 2, 2));
        dc.DrawRectangle(PixelPalette.PanelPlumBrush, null, new Rect(tx - 4, tailTop + 2, 8, 2));
        dc.DrawRectangle(PixelPalette.OutlineDarkBrush, null, new Rect(tx + 4, tailTop + 2, 2, 2));
        // Row 3
        dc.DrawRectangle(PixelPalette.OutlineDarkBrush, null, new Rect(tx - 4, tailTop + 4, 2, 2));
        dc.DrawRectangle(PixelPalette.PanelPlumBrush, null, new Rect(tx - 2, tailTop + 4, 4, 2));
        dc.DrawRectangle(PixelPalette.OutlineDarkBrush, null, new Rect(tx + 2, tailTop + 4, 2, 2));
        // Tip
        dc.DrawRectangle(PixelPalette.OutlineDarkBrush, null, new Rect(tx - 2, tailTop + 6, 4, 2));

        // 3. Left pixel update badge (animated cyan/pink arrow-up icon)
        double iconX = bx + 12;
        double iconY = by + 13;
        double pulse = 0.5 + 0.5 * Math.Sin(_animTime * 4.2);
        var badgeBorderBrush = pulse > 0.5 ? PixelPalette.GhostCyanBrush : PixelPalette.SakuraPinkBrush;

        dc.DrawRectangle(PixelPalette.OutlineDarkBrush, null, new Rect(iconX, iconY, 30, 30));
        dc.DrawRectangle(badgeBorderBrush, null, new Rect(iconX + 2, iconY + 2, 26, 26));
        dc.DrawRectangle(PixelPalette.BasePlumBrush, null, new Rect(iconX + 4, iconY + 4, 22, 22));

        // Pixel up-arrow inside badge (bobbing 1px)
        double arrowBob = pulse > 0.55 ? -1.0 : 0.0;
        double ax = iconX + 14;
        double ay = iconY + 10 + arrowBob;
        var arrowBrush = PixelPalette.CyanGlintBrush;
        dc.DrawRectangle(arrowBrush, null, new Rect(ax, ay, 2, 2));
        dc.DrawRectangle(arrowBrush, null, new Rect(ax - 2, ay + 2, 6, 2));
        dc.DrawRectangle(arrowBrush, null, new Rect(ax - 4, ay + 4, 10, 2));
        dc.DrawRectangle(PixelPalette.GhostCyanBrush, null, new Rect(ax - 1, ay + 6, 4, 6));

        // 4. Title + Version pill
        double textX = iconX + 38;
        var titleFt = new FormattedText(
            "새 업데이트가 있어요!",
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(PixelPalette.PretendardFamily, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            12.0,
            PixelPalette.CreamWhiteBrush,
            dpi);
        dc.DrawText(titleFt, new Point(textX, by + 11));

        // Version tag pill on top-right
        var verFt = new FormattedText(
            _latestTag,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(PixelPalette.PretendardFamily, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            9.5,
            PixelPalette.BasePlumBrush,
            dpi);
        double pillW = Math.Min(56.0, verFt.Width + 10.0);
        double pillH = 15.0;
        double pillX = bx + bw - pillW - 10.0;
        double pillY = by + 11.0;
        if (pillX > textX + titleFt.Width + 4.0)
        {
            dc.DrawRectangle(PixelPalette.OutlineDarkBrush, null, new Rect(pillX - 1, pillY - 1, pillW + 2, pillH + 2));
            dc.DrawRectangle(PixelPalette.GhostCyanBrush, null, new Rect(pillX, pillY, pillW, pillH));
            dc.DrawText(verFt, new Point(pillX + (pillW - verFt.Width) * 0.5, pillY + (pillH - verFt.Height) * 0.5));
        }

        // 5. Subtitle hint
        var subFt = new FormattedText(
            "우클릭 메뉴에서 업데이트 · 클릭 시 닫기",
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(PixelPalette.PretendardFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            10.0,
            PixelPalette.BlushLightBrush,
            dpi);
        dc.DrawText(subFt, new Point(textX, by + 31));
    }

    private static void DrawPixelRoundedBox(
        DrawingContext dc,
        double x,
        double y,
        double w,
        double h,
        Brush border,
        Brush fill)
    {
        // Outer dark silhouette with 2px pixel-notched corners
        dc.DrawRectangle(border, null, new Rect(x + 2, y, w - 4, h));
        dc.DrawRectangle(border, null, new Rect(x, y + 2, w, h - 4));
        // Inner fill
        dc.DrawRectangle(fill, null, new Rect(x + 4, y + 2, w - 8, h - 4));
        dc.DrawRectangle(fill, null, new Rect(x + 2, y + 4, w - 4, h - 8));
    }
}
