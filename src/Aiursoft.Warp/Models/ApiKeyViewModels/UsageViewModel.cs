using Aiursoft.UiStack.Layout;
using Aiursoft.Warp.Entities;

namespace Aiursoft.Warp.Models.ApiKeyViewModels;

public class UsageViewModel : UiStackLayoutViewModel
{
    public UsageViewModel()
    {
        PageTitle = "API Key Usage";
    }

    public required WarpApiKey Key { get; set; }

    public string? RawKey { get; set; }

    public string BaseUrl { get; set; } = string.Empty;
}
