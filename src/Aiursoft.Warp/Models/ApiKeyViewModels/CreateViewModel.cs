using System.ComponentModel.DataAnnotations;
using Aiursoft.UiStack.Layout;

namespace Aiursoft.Warp.Models.ApiKeyViewModels;

public class CreateViewModel : UiStackLayoutViewModel
{
    public const int DefaultExpirationDays = 365;
    public const int MaxExpirationDays = 36500;

    public CreateViewModel()
    {
        PageTitle = "Create API Key";
    }

    [Required(ErrorMessage = "The {0} is required.")]
    [MaxLength(100, ErrorMessage = "The {0} cannot exceed {1} characters.")]
    [Display(Name = "Friendly Name")]
    public string Name { get; set; } = string.Empty;

    [Range(1, MaxExpirationDays, ErrorMessage = "Expiration must be between {1} day and 100 years ({2} days).")]
    [Display(Name = "Expiration")]
    public int ExpirationDays { get; set; } = DefaultExpirationDays;
}
