using WiredScreen.Core.Models;
using WiredScreen.Core.Protocol;

namespace WiredScreen.Display.Smart;

public enum TabletPreset { Balanced, Sharp, Economy }

public sealed record TabletRecommendation(TabletPreset Preset, int Width, int Height, int Fps, int BitrateBps);

public static class TabletRecommendations
{
    public static IReadOnlyList<TabletRecommendation> Create(
        int nativeWidth, int nativeHeight, double refreshHz, IEnumerable<DecoderVideoMode> decoderModes,
        IEnumerable<DisplayModeInfo> sourceModes, bool requireExactSourceMode = false)
    {
        if (nativeWidth < 2 || nativeHeight < 2 || !double.IsFinite(refreshHz) || refreshHz < 14.5)
            return [];

        var sources = sourceModes.ToArray();
        double aspect = (double)nativeWidth / nativeHeight;
        var candidates = decoderModes.Where(m => m.Width is >= 2 and <= 3840 && m.Height is >= 2 and <= 2160
            && m.Width <= nativeWidth && m.Height <= nativeHeight && m.Width % 2 == 0 && m.Height % 2 == 0
            && m.Fps is 15 or 30 or 60 && m.Fps <= refreshHz + 0.5
            && Math.Abs((double)m.Width / m.Height / aspect - 1) <= 0.015
            && sources.Any(s => s.Width >= m.Width && s.Height >= m.Height && s.RefreshRateHz + 0.5 >= m.Fps
                && (!requireExactSourceMode || (s.Width == m.Width && s.Height == m.Height))
                && Math.Abs((double)s.Width / s.Height / aspect - 1) <= 0.015)).ToArray();

        var balanced = candidates.OrderByDescending(m => m.Fps)
            .ThenBy(m => m.Width * m.Height > 2_304_000).ThenByDescending(m => m.Width * m.Height).FirstOrDefault();
        var sharp = candidates.OrderByDescending(m => m.Width * m.Height).ThenByDescending(m => m.Fps).FirstOrDefault();
        var economy = candidates.Where(m => m.Fps <= 30).OrderBy(m => m.Width * m.Height)
            .ThenByDescending(m => m.Fps).FirstOrDefault();

        var result = new List<TabletRecommendation>();
        Add(TabletPreset.Balanced, balanced);
        Add(TabletPreset.Sharp, sharp);
        Add(TabletPreset.Economy, economy);
        return result;

        void Add(TabletPreset preset, DecoderVideoMode? mode)
        {
            if (mode is null || result.Any(r => (r.Width, r.Height, r.Fps) == (mode.Width, mode.Height, mode.Fps))) return;
            int bitrate = Math.Clamp((int)Math.Round(mode.Width * mode.Height * mode.Fps * 0.16 / 5_000_000) * 5, 5, 25);
            result.Add(new(preset, mode.Width, mode.Height, mode.Fps, bitrate * 1_000_000));
        }
    }
}

