namespace WiredScreen.Display.Smart;

public static class VirtualDisplayModeSelector
{
    public static DisplayModeInfo? Select(IEnumerable<DisplayModeInfo> advertised, int width, int height,
        double preferredHz, bool automatic, int maximumWidth = 3840, int maximumHeight = 2160)
    {
        if (width <= 0 || height <= 0) return null;
        var usable = advertised.Where(m => m.Width > 0 && m.Height > 0 &&
            m.Width <= maximumWidth && m.Height <= maximumHeight &&
            double.IsFinite(m.RefreshRateHz) && m.RefreshRateHz > 0 && m.RefreshRateHz <= uint.MaxValue &&
            m.RefreshRateHz == Math.Truncate(m.RefreshRateHz)).ToArray();
        var exact = NearestRefresh(usable.Where(m => m.Width == width && m.Height == height));
        if (exact is not null || !automatic) return exact;

        var withinTablet = usable.Where(m => m.Width <= width && m.Height <= height).ToArray();
        var compatible = Largest(withinTablet);
        if (compatible is null) return null;

        // Matching aspect ratio is worth preferring among modes of comparable image quality.
        // A small same-aspect mode must not beat a substantially sharper compatible mode.
        long compatiblePixels = Pixels(compatible);
        return Largest(withinTablet.Where(m =>
            (long)m.Width * height == (long)m.Height * width && Pixels(m) >= compatiblePixels / 10 * 9))
            ?? compatible;

        DisplayModeInfo? NearestRefresh(IEnumerable<DisplayModeInfo> modes) =>
            modes.OrderBy(m => Math.Abs(m.RefreshRateHz - preferredHz)).ThenBy(m => m.RefreshRateHz).FirstOrDefault();
        DisplayModeInfo? Largest(IEnumerable<DisplayModeInfo> modes) =>
            modes.OrderByDescending(Pixels).ThenBy(m => Math.Abs(m.RefreshRateHz - preferredHz))
                .ThenBy(m => m.RefreshRateHz).FirstOrDefault();
        static long Pixels(DisplayModeInfo mode) => (long)mode.Width * mode.Height;
    }
}
