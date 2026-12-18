using System.Runtime.Versioning;
using WiredScreen.Core.Abstractions;
using WiredScreen.Core.Models;

namespace WiredScreen.Display;

/// <summary>
/// Tổng hợp danh sách nguồn hình ảnh từ TestPatternProvider, ExistingDisplayProvider và VirtualDisplayProvider.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DisplaySourceCatalog
{
    private readonly IReadOnlyList<IDisplayProvider> _providers;

    public VirtualDisplayProvider VirtualProvider { get; }

    public DisplaySourceCatalog()
    {
        VirtualProvider = new VirtualDisplayProvider();
        _providers =
        [
            new TestPatternProvider(),
            new ExistingDisplayProvider(),
            VirtualProvider
        ];
    }

    public IReadOnlyList<DisplaySourceDescriptor> RefreshSources()
    {
        var all = new List<DisplaySourceDescriptor>();
        foreach (IDisplayProvider provider in _providers)
        {
            all.AddRange(provider.GetSources());
        }

        return all;
    }
}
