using System.ComponentModel.DataAnnotations;
using Aiursoft.UiStack.Layout;

namespace Aiursoft.Warp.Models.ApiKeyViewModels;

public class EditViewModel : UiStackLayoutViewModel
{
    public EditViewModel()
    {
        PageTitle = "Edit API Key";
    }

    public Guid Id { get; set; }

    public string Prefix { get; set; } = string.Empty;

    public DateTime CreationTime { get; set; }

    public DateTime? LastUsedAt { get; set; }

    public long TotalUses { get; set; }

    public bool HadNoExpiration { get; set; }

    [Required(ErrorMessage = "The {0} is required.")]
    [MaxLength(100, ErrorMessage = "The {0} cannot exceed {1} characters.")]
    [Display(Name = "Friendly Name")]
    public string Name { get; set; } = string.Empty;

    [Required(ErrorMessage = "The {0} is required.")]
    [Display(Name = "Expiration Time")]
    public DateTime? ExpirationTime { get; set; }
}
