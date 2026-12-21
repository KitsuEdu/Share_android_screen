using System.Xml;
using System.Xml.Linq;

namespace WiredScreen.Display.Smart;

public sealed record MttVddModePlan(byte[] Candidate, IReadOnlyList<DisplayModeInfo> Added);

public static class MttVddModeConfiguration
{
    public static MttVddModePlan Append60HzModes(byte[] original, IEnumerable<DisplayModeInfo> requested)
    {
        if (original.Length > 256 * 1024) throw new InvalidDataException("XML vượt giới hạn đọc.");
        using var input = new MemoryStream(original, writable: false);
        using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        var root = document.Root;
        if (root?.Name != "vdd_settings" || root.Elements("resolutions").Count() != 1 ||
            root.Elements("monitors").Count() != 1 || root.Element("monitors")!.Elements("count").Count() != 1 ||
            (int?)root.Element("monitors")!.Element("count") != 1)
            throw new InvalidDataException("Cần XML MttVDD tương thích, chỉ quản lý một màn hình ảo.");

        var list = root.Element("resolutions")!;
        var existing = new HashSet<(int Width, int Height, int Hz)>();
        foreach (var entry in list.Elements())
        {
            if (entry.Name != "resolution" || entry.Elements().Count() != 3 ||
                entry.Elements("width").Count() != 1 || entry.Elements("height").Count() != 1 || entry.Elements("refresh_rate").Count() != 1 ||
                !int.TryParse(entry.Element("width")!.Value, out int w) || w <= 0 ||
                !int.TryParse(entry.Element("height")!.Value, out int h) || h <= 0 ||
                !int.TryParse(entry.Element("refresh_rate")!.Value, out int hz) || hz <= 0)
                throw new InvalidDataException("Schema resolution của XML chưa được hỗ trợ.");
            existing.Add((w, h, hz));
        }

        bool global60 = root.Element("global")?.Elements("g_refresh_rate").Any(r => r.Value.Trim() == "60") == true;
        var added = new List<DisplayModeInfo>();
        foreach (var mode in requested.Distinct())
        {
            if (mode.Width is < 320 or > 3840 || mode.Height is < 240 or > 2160 ||
                mode.Width % 2 != 0 || mode.Height % 2 != 0 || mode.RefreshRateHz != 60)
                throw new ArgumentException("Chỉ nhận kích thước chẵn, tối đa 3840 × 2160 @ 60 Hz.");
            if (existing.Contains((mode.Width, mode.Height, 60)) ||
                (global60 && existing.Any(m => m.Width == mode.Width && m.Height == mode.Height)))
                continue;
            existing.Add((mode.Width, mode.Height, 60));
            added.Add(mode);
            list.Add(new XText("\n        "), new XElement("resolution",
                new XElement("width", mode.Width), new XElement("height", mode.Height), new XElement("refresh_rate", 60)));
        }

        if (added.Count == 0) return new(original, added);
        using var output = new MemoryStream();
        document.Save(output, SaveOptions.DisableFormatting);
        return new(output.ToArray(), added);
    }
}
