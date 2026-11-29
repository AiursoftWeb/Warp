using Aiursoft.Warp.Configuration;
using Aiursoft.Warp.Entities;
using Aiursoft.Warp.Models.ApiModels;
using Aiursoft.Warp.Services;
using EFCoreSecondLevelCacheInterceptor;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Aiursoft.Warp.Controllers;

[Route("api")]
[ApiController]
public class ApiController(
    WarpDbContext dbContext,
    PasswordService passwordService,
    IOptions<AppSettings> appSettings) : ControllerBase
{
    private async Task<(User? user, bool isGlobal)> GetUserByApiKey()
    {
        if (!Request.Headers.TryGetValue("X-API-Key", out var apiKeyValues))
        {
            return (null, false);
        }

        var apiKeyStr = apiKeyValues.ToString();
        var globalKey = appSettings.Value.ApiKey;
        if (!string.IsNullOrEmpty(globalKey) && apiKeyStr == globalKey)
        {
            return (null, true);
        }

        var apiKey = await dbContext.WarpApiKeys
            .NotCacheable()
            .Include(k => k.User)
            .FirstOrDefaultAsync(k => k.ApiKey == apiKeyStr);

        if (apiKey == null)
        {
            return (null, false);
        }

        var now = DateTime.UtcNow;
        if (apiKey.ExpireAt.HasValue && apiKey.ExpireAt.Value <= now)
        {
            return (null, false);
        }

        await RecordApiKeyUsageAsync(apiKey, now);
        return (apiKey.User, false);
    }

    private async Task RecordApiKeyUsageAsync(WarpApiKey apiKey, DateTime now)
    {
        if (dbContext.Database.IsRelational())
        {
            await dbContext.WarpApiKeys
                .Where(k => k.Id == apiKey.Id)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(k => k.LastUsedAt, now)
                    .SetProperty(k => k.TotalUses, k => k.TotalUses + 1));
            return;
        }

        apiKey.LastUsedAt = now;
        apiKey.TotalUses += 1;
        await dbContext.SaveChangesAsync();
    }

    [HttpGet("links")]
    public async Task<IActionResult> ListLinks()
    {
        var (user, isGlobal) = await GetUserByApiKey();
        if (user == null && !isGlobal) return Unauthorized();

        var query = dbContext.ShorterLinks.AsQueryable();
        if (!isGlobal)
        {
            query = query.Where(l => l.UserId == user!.Id);
        }

        var links = await query
            .OrderByDescending(l => l.CreationTime)
            .ToListAsync();

        return Ok(links);
    }

    [HttpPost("links")]
    public async Task<IActionResult> CreateLink([FromBody] CreateLinkApiModel model)
    {
        var (user, isGlobal) = await GetUserByApiKey();
        if (user == null && !isGlobal) return Unauthorized();

        if (!ModelState.IsValid) return BadRequest(ModelState);

        var code = model.CustomCode;
        if (string.IsNullOrEmpty(code))
        {
            code = Guid.NewGuid().ToString().Substring(0, 6);
        }

        // Check if custom code already exists
        if (await dbContext.ShorterLinks.AnyAsync(l => l.RedirectTo == code))
        {
            return Conflict(new { message = "This custom code is already in use." });
        }

        string? userId = user?.Id;
        if (isGlobal && !string.IsNullOrEmpty(model.Email))
        {
            var userByEmail = await dbContext.Users.FirstOrDefaultAsync(u => u.Email == model.Email);
            userId = userByEmail?.Id;
        }

        var shorterLink = new ShorterLink
        {
            Title = model.Title,
            TargetUrl = model.TargetUrl,
            RedirectTo = code,
            ExpireAt = model.ExpireAt,
            IsCustom = !string.IsNullOrEmpty(model.CustomCode),
            IsPrivate = model.IsPrivate,
            MaxClicks = model.MaxClicks,
            UserId = userId
        };

        if (model.IsPrivate && !string.IsNullOrEmpty(model.Password))
        {
            shorterLink.Password = passwordService.HashPassword(model.Password);
        }

        dbContext.ShorterLinks.Add(shorterLink);
        await dbContext.SaveChangesAsync();

        return CreatedAtAction(nameof(GetLink), new { id = shorterLink.Id }, shorterLink);
    }

    [HttpGet("links/{id:guid}")]
    public async Task<IActionResult> GetLink(Guid id)
    {
        var (user, isGlobal) = await GetUserByApiKey();
        if (user == null && !isGlobal) return Unauthorized();

        var query = dbContext.ShorterLinks.AsQueryable();
        if (!isGlobal)
        {
            query = query.Where(l => l.UserId == user!.Id);
        }

        var link = await query.FirstOrDefaultAsync(l => l.Id == id);
        if (link == null) return NotFound();

        return Ok(link);
    }

    [HttpPatch("links/{id:guid}")]
    public async Task<IActionResult> UpdateLink(Guid id, [FromBody] UpdateLinkApiModel model)
    {
        var (user, isGlobal) = await GetUserByApiKey();
        if (user == null && !isGlobal) return Unauthorized();

        var query = dbContext.ShorterLinks.AsQueryable();
        if (!isGlobal)
        {
            query = query.Where(l => l.UserId == user!.Id);
        }

        var link = await query.FirstOrDefaultAsync(l => l.Id == id);
        if (link == null) return NotFound();

        if (model.Title != null) link.Title = model.Title;
        if (model.TargetUrl != null) link.TargetUrl = model.TargetUrl;
        if (model.ExpireAt != null) link.ExpireAt = model.ExpireAt;
        if (model.MaxClicks != null) link.MaxClicks = model.MaxClicks;

        if (model.IsPrivate.HasValue)
        {
            link.IsPrivate = model.IsPrivate.Value;
            if (link.IsPrivate && !string.IsNullOrEmpty(model.Password))
            {
                link.Password = passwordService.HashPassword(model.Password);
            }
            else if (!link.IsPrivate)
            {
                link.Password = null;
            }
        }

        if (!string.IsNullOrEmpty(model.CustomCode) && model.CustomCode != link.RedirectTo)
        {
            if (await dbContext.ShorterLinks.AnyAsync(l => l.RedirectTo == model.CustomCode))
            {
                return Conflict(new { message = "This custom code is already in use." });
            }
            link.RedirectTo = model.CustomCode;
            link.IsCustom = true;
        }

        dbContext.ShorterLinks.Update(link);
        await dbContext.SaveChangesAsync();

        return Ok(link);
    }

    [HttpDelete("links/{id:guid}")]
    public async Task<IActionResult> DeleteLink(Guid id)
    {
        var (user, isGlobal) = await GetUserByApiKey();
        if (user == null && !isGlobal) return Unauthorized();

        var query = dbContext.ShorterLinks.AsQueryable();
        if (!isGlobal)
        {
            query = query.Where(l => l.UserId == user!.Id);
        }

        var link = await query.FirstOrDefaultAsync(l => l.Id == id);
        if (link != null)
        {
            dbContext.ShorterLinks.Remove(link);
            await dbContext.SaveChangesAsync();
        }

        return NoContent();
    }
}
