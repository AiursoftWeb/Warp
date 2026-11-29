using System.Security.Claims;
using System.Security.Cryptography;
using Aiursoft.UiStack.Navigation;
using Aiursoft.Warp.Authorization;
using Aiursoft.Warp.Configuration;
using Aiursoft.Warp.Entities;
using Aiursoft.Warp.Models.ApiKeyViewModels;
using Aiursoft.Warp.Services;
using EFCoreSecondLevelCacheInterceptor;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;

namespace Aiursoft.Warp.Controllers;

[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class ApiKeyController(
    WarpDbContext dbContext,
    IOptions<AppSettings> appSettings,
    IStringLocalizer<ApiKeyController> localizer) : Controller
{
    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    private static string GetDisplayPrefix(string apiKey) =>
        apiKey.Length > 12 ? apiKey[..12] : apiKey;

    private Task<WarpApiKey?> FindKeyAsync(Guid id) =>
        dbContext.WarpApiKeys
            .NotCacheable()
            .SingleOrDefaultAsync(k => k.Id == id && k.UserId == UserId);

    [HttpGet]
    [RenderInNavBar(
        NavGroupName = "Settings",
        NavGroupOrder = 9998,
        CascadedLinksGroupName = "Personal",
        CascadedLinksIcon = "user-circle",
        CascadedLinksOrder = 1,
        LinkText = "API Keys",
        LinkOrder = 4)]
    public async Task<IActionResult> Index()
    {
        var keys = await dbContext.WarpApiKeys
            .AsNoTracking()
            .NotCacheable()
            .Where(k => k.UserId == UserId)
            .OrderByDescending(k => k.CreationTime)
            .ToListAsync();

        var model = new IndexViewModel
        {
            ApiKeys = keys
        };
        return this.StackView(model);
    }

    [HttpGet]
    [Authorize(Policy = AppPermissionNames.CanViewApiKey)]
    [RenderInNavBar(
        NavGroupName = "Administration",
        NavGroupOrder = 9999,
        CascadedLinksGroupName = "System",
        CascadedLinksIcon = "settings",
        CascadedLinksOrder = 9999,
        LinkText = "Global API Key",
        LinkOrder = 2)]
    public IActionResult Global()
    {
        var apiKey = appSettings.Value.ApiKey;
        if (string.IsNullOrEmpty(apiKey))
        {
            return NotFound("Global API key is not configured in appsettings.json.");
        }

        var model = new GlobalApiKeyViewModel
        {
            ApiKey = apiKey,
            ApiUrl = $"{Request.Scheme}://{Request.Host}/api/links"
        };
        return this.StackView(model);
    }

    [HttpGet]
    public async Task<IActionResult> Usage(Guid id)
    {
        var key = await FindKeyAsync(id);
        if (key == null) return NotFound();

        return this.StackView(new UsageViewModel
        {
            Key = key,
            RawKey = TempData[$"WarpNewApiKey:{id:D}"] as string,
            BaseUrl = $"{Request.Scheme}://{Request.Host}"
        });
    }

    [HttpGet]
    public IActionResult Create()
    {
        return this.StackView(new CreateViewModel());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(CreateViewModel model)
    {
        if (!ModelState.IsValid)
        {
            return this.StackView(model);
        }

        var now = DateTime.UtcNow;
        var rawKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var apiKey = new WarpApiKey
        {
            Name = model.Name.Trim(),
            ApiKey = rawKey,
            ExpireAt = now.AddDays(model.ExpirationDays),
            CreationTime = now,
            UserId = UserId
        };

        dbContext.WarpApiKeys.Add(apiKey);
        await dbContext.SaveChangesAsync();

        TempData[$"WarpNewApiKey:{apiKey.Id:D}"] = rawKey;
        return RedirectToAction(nameof(Usage), new { id = apiKey.Id });
    }

    [HttpGet]
    public async Task<IActionResult> Edit(Guid id)
    {
        var key = await FindKeyAsync(id);
        if (key == null) return NotFound();

        return this.StackView(new EditViewModel
        {
            Id = key.Id,
            Prefix = GetDisplayPrefix(key.ApiKey),
            CreationTime = key.CreationTime,
            LastUsedAt = key.LastUsedAt,
            TotalUses = key.TotalUses,
            HadNoExpiration = !key.ExpireAt.HasValue,
            Name = key.Name ?? string.Empty,
            ExpirationTime = key.ExpireAt ?? DateTime.UtcNow.AddDays(CreateViewModel.DefaultExpirationDays)
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(Guid? id, EditViewModel model)
    {
        var targetId = id ?? model.Id;
        var key = await FindKeyAsync(targetId);
        if (key == null) return NotFound();

        DateTime utcExpiration = default;
        if (model.ExpirationTime.HasValue)
        {
            utcExpiration = model.ExpirationTime.Value.Kind switch
            {
                DateTimeKind.Utc => model.ExpirationTime.Value,
                DateTimeKind.Local => model.ExpirationTime.Value.ToUniversalTime(),
                _ => DateTime.SpecifyKind(model.ExpirationTime.Value, DateTimeKind.Utc)
            };

            if (utcExpiration > DateTime.UtcNow.AddDays(CreateViewModel.MaxExpirationDays).AddMinutes(5))
            {
                ModelState.AddModelError(nameof(model.ExpirationTime),
                    localizer["Expiration cannot be more than 100 years from now."]);
            }
        }

        if (!ModelState.IsValid)
        {
            model.Id = key.Id;
            model.Prefix = GetDisplayPrefix(key.ApiKey);
            model.CreationTime = key.CreationTime;
            model.LastUsedAt = key.LastUsedAt;
            model.TotalUses = key.TotalUses;
            model.HadNoExpiration = !key.ExpireAt.HasValue;
            return this.StackView(model);
        }

        key.Name = model.Name.Trim();
        key.ExpireAt = utcExpiration;
        try
        {
            await dbContext.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            return NotFound();
        }

        TempData["SuccessMessage"] = "API key updated.";
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Delete(Guid id)
    {
        var key = await FindKeyAsync(id);
        if (key == null) return NotFound();

        return this.StackView(new DeleteViewModel
        {
            Key = key
        });
    }

    [HttpPost, ActionName(nameof(Delete))]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteConfirmed(Guid id)
    {
        var key = await FindKeyAsync(id);
        if (key == null) return NotFound();

        dbContext.WarpApiKeys.Remove(key);
        await dbContext.SaveChangesAsync();

        TempData["SuccessMessage"] = "API key revoked.";
        return RedirectToAction(nameof(Index));
    }
}
