using System.Globalization;
using System.Net;
using Aiursoft.Warp.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Warp.Tests.IntegrationTests;

[TestClass]
public class WarpApiKeysTests : FunctionalTestBase
{
    [TestMethod]
    public async Task Create_100YearCapAndOneTimeUsageReveal_WorksAndRejectsOver100Years()
    {
        await RegisterAndLoginAsync();

        var createToken = await GetAntiCsrfToken("/ApiKey/Create");
        var overCapResp = await Http.PostAsync("/ApiKey/Create", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            { "Name", "Too Long Key" },
            { "ExpirationDays", "36501" },
            { "__RequestVerificationToken", createToken }
        }));
        Assert.AreEqual(HttpStatusCode.OK, overCapResp.StatusCode);

        var zeroCapResp = await Http.PostAsync("/ApiKey/Create", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            { "Name", "Zero Day Key" },
            { "ExpirationDays", "0" },
            { "__RequestVerificationToken", createToken }
        }));
        Assert.AreEqual(HttpStatusCode.OK, zeroCapResp.StatusCode);

        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WarpDbContext>();
            Assert.IsFalse(await db.WarpApiKeys.AnyAsync(k => k.Name == "Too Long Key" || k.Name == "Zero Day Key"));
        }

        // Valid 100-year key (36500 days)
        createToken = await GetAntiCsrfToken("/ApiKey/Create");
        var validResp = await Http.PostAsync("/ApiKey/Create", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            { "Name", "Century Warp Key" },
            { "ExpirationDays", "36500" },
            { "__RequestVerificationToken", createToken }
        }));
        Assert.AreEqual(HttpStatusCode.Found, validResp.StatusCode);
        var redirectLocation = validResp.Headers.Location?.ToString() ?? string.Empty;
        Assert.Contains("/ApiKey/Usage/", redirectLocation);

        Guid keyId;
        string rawKey;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WarpDbContext>();
            var key = await db.WarpApiKeys.SingleAsync(k => k.Name == "Century Warp Key");
            keyId = key.Id;
            rawKey = key.ApiKey;
            Assert.IsNotNull(key.ExpireAt);
            Assert.IsGreaterThan(DateTime.UtcNow.AddDays(36499), key.ExpireAt.Value);
            Assert.AreEqual(0L, key.TotalUses);
            Assert.IsNull(key.LastUsedAt);
        }

        // First visit to Usage reveals the raw key once
        var firstUsageResp = await Http.GetAsync(redirectLocation);
        Assert.AreEqual(HttpStatusCode.OK, firstUsageResp.StatusCode);
        var firstUsageHtml = await firstUsageResp.Content.ReadAsStringAsync();
        Assert.Contains(rawKey, firstUsageHtml);
        Assert.Contains("id=\"new-api-key\"", firstUsageHtml);

        // Reloading Usage hides the raw key and shows only prefix
        var secondUsageHtml = await Http.GetStringAsync($"/ApiKey/Usage/{keyId}");
        Assert.DoesNotContain(rawKey, secondUsageHtml);
        Assert.Contains(rawKey[..12], secondUsageHtml);

        // Index never exposes raw key and includes KPI + filter + sort + pagination hooks
        var indexHtml = await Http.GetStringAsync("/ApiKey");
        Assert.DoesNotContain(rawKey, indexHtml);
        Assert.Contains(rawKey[..12], indexHtml);
        Assert.Contains("api-keys-table", indexHtml);
        Assert.Contains("data-page-size=\"50\"", indexHtml);
        Assert.Contains("api-keys.js", indexHtml);
    }

    [TestMethod]
    public async Task ApiAuthentication_RecordsUsageTelemetry_AndSupportsNonRotatingEditAndDelete()
    {
        await RegisterAndLoginAsync();

        var createToken = await GetAntiCsrfToken("/ApiKey/Create");
        var createResp = await Http.PostAsync("/ApiKey/Create", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            { "Name", "Telemetry Key" },
            { "ExpirationDays", "30" },
            { "__RequestVerificationToken", createToken }
        }));
        Assert.AreEqual(HttpStatusCode.Found, createResp.StatusCode);

        Guid keyId;
        string rawKey;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WarpDbContext>();
            var key = await db.WarpApiKeys.SingleAsync(k => k.Name == "Telemetry Key");
            keyId = key.Id;
            rawKey = key.ApiKey;
        }

        // Real API calls increment TotalUses and update LastUsedAt
        for (var i = 0; i < 2; i++)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, "/api/links");
            req.Headers.Add("X-API-Key", rawKey);
            var res = await Http.SendAsync(req);
            Assert.AreEqual(HttpStatusCode.OK, res.StatusCode);
        }

        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WarpDbContext>();
            var key = await db.WarpApiKeys.SingleAsync(k => k.Id == keyId);
            Assert.AreEqual(2L, key.TotalUses);
            Assert.IsNotNull(key.LastUsedAt);
        }

        // Reject Edit beyond 100 years
        var editToken = await GetAntiCsrfToken($"/ApiKey/Edit/{keyId}");
        var overCapDate = DateTime.UtcNow.AddDays(36505).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        var invalidEditResp = await Http.PostAsync($"/ApiKey/Edit/{keyId}", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            { "Id", keyId.ToString() },
            { "Name", "Should Reject" },
            { "ExpirationTime", overCapDate },
            { "__RequestVerificationToken", editToken }
        }));
        Assert.AreEqual(HttpStatusCode.OK, invalidEditResp.StatusCode);

        // Valid non-rotating Edit
        editToken = await GetAntiCsrfToken($"/ApiKey/Edit/{keyId}");
        var validExpiry = DateTime.UtcNow.AddDays(3650).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        var validEditResp = await Http.PostAsync($"/ApiKey/Edit/{keyId}", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            { "Id", keyId.ToString() },
            { "Name", "Renamed Telemetry Key" },
            { "ExpirationTime", validExpiry },
            { "__RequestVerificationToken", editToken }
        }));
        Assert.AreEqual(HttpStatusCode.Found, validEditResp.StatusCode);

        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WarpDbContext>();
            var key = await db.WarpApiKeys.SingleAsync(k => k.Id == keyId);
            Assert.AreEqual("Renamed Telemetry Key", key.Name);
            Assert.AreEqual(rawKey, key.ApiKey);
        }

        // Key still authenticates without rotation
        var afterEditReq = new HttpRequestMessage(HttpMethod.Get, "/api/links");
        afterEditReq.Headers.Add("X-API-Key", rawKey);
        var afterEditRes = await Http.SendAsync(afterEditReq);
        Assert.AreEqual(HttpStatusCode.OK, afterEditRes.StatusCode);

        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WarpDbContext>();
            var key = await db.WarpApiKeys.SingleAsync(k => k.Id == keyId);
            Assert.AreEqual(3L, key.TotalUses);
        }

        // Dedicated Delete GET + POST revokes key immediately
        var deleteGetHtml = await Http.GetStringAsync($"/ApiKey/Delete/{keyId}");
        Assert.Contains("Renamed Telemetry Key", deleteGetHtml);
        Assert.Contains(rawKey[..12], deleteGetHtml);

        var deleteToken = await GetAntiCsrfToken($"/ApiKey/Delete/{keyId}");
        var deleteResp = await Http.PostAsync($"/ApiKey/Delete/{keyId}", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            { "__RequestVerificationToken", deleteToken }
        }));
        Assert.AreEqual(HttpStatusCode.Found, deleteResp.StatusCode);

        var revokedReq = new HttpRequestMessage(HttpMethod.Get, "/api/links");
        revokedReq.Headers.Add("X-API-Key", rawKey);
        var revokedRes = await Http.SendAsync(revokedReq);
        Assert.AreEqual(HttpStatusCode.Unauthorized, revokedRes.StatusCode);
    }

    [TestMethod]
    public async Task LegacyKey_WithNullExpireAtAndNullName_RendersAndAuthenticatesCleanly()
    {
        var (email, _) = await RegisterAndLoginAsync();

        Guid legacyId;
        const string legacySecret = "legacywarpapikey0123456789abcdef0123456789abcdef0123456789abcdef";
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WarpDbContext>();
            var user = await db.Users.SingleAsync(u => u.Email == email);
            var legacyKey = new WarpApiKey
            {
                Name = null,
                ApiKey = legacySecret,
                ExpireAt = null,
                UserId = user.Id
            };
            db.WarpApiKeys.Add(legacyKey);
            await db.SaveChangesAsync();
            legacyId = legacyKey.Id;
        }

        var indexHtml = await Http.GetStringAsync("/ApiKey");
        Assert.Contains("Unnamed", indexHtml);
        Assert.Contains("Never", indexHtml);
        Assert.DoesNotContain(legacySecret, indexHtml);

        var usageResp = await Http.GetAsync($"/ApiKey/Usage/{legacyId}");
        Assert.AreEqual(HttpStatusCode.OK, usageResp.StatusCode);

        var editResp = await Http.GetAsync($"/ApiKey/Edit/{legacyId}");
        Assert.AreEqual(HttpStatusCode.OK, editResp.StatusCode);

        var deleteResp = await Http.GetAsync($"/ApiKey/Delete/{legacyId}");
        Assert.AreEqual(HttpStatusCode.OK, deleteResp.StatusCode);

        // Legacy never-expiring key still authenticates and increments usage
        var apiReq = new HttpRequestMessage(HttpMethod.Get, "/api/links");
        apiReq.Headers.Add("X-API-Key", legacySecret);
        var apiResp = await Http.SendAsync(apiReq);
        Assert.AreEqual(HttpStatusCode.OK, apiResp.StatusCode);

        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WarpDbContext>();
            var key = await db.WarpApiKeys.SingleAsync(k => k.Id == legacyId);
            Assert.AreEqual(1L, key.TotalUses);
            Assert.IsNotNull(key.LastUsedAt);
        }
    }

    [TestMethod]
    public async Task CrossUserIsolation_ReturnsNotFoundForOtherUsersKeys()
    {
        await RegisterAndLoginAsync();
        var createToken = await GetAntiCsrfToken("/ApiKey/Create");
        var createResp = await Http.PostAsync("/ApiKey/Create", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            { "Name", "User A Secret" },
            { "ExpirationDays", "30" },
            { "__RequestVerificationToken", createToken }
        }));
        Assert.AreEqual(HttpStatusCode.Found, createResp.StatusCode);

        Guid keyId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WarpDbContext>();
            keyId = (await db.WarpApiKeys.SingleAsync(k => k.Name == "User A Secret")).Id;
        }

        // Switch session to a second user by registering and signing in as User B
        await RegisterAndLoginAsync();

        Assert.AreEqual(HttpStatusCode.NotFound, (await Http.GetAsync($"/ApiKey/Usage/{keyId}")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await Http.GetAsync($"/ApiKey/Edit/{keyId}")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await Http.GetAsync($"/ApiKey/Delete/{keyId}")).StatusCode);

        var csrf = await GetAntiCsrfToken("/ApiKey/Create");
        var editPostResp = await Http.PostAsync($"/ApiKey/Edit/{keyId}", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            { "Id", keyId.ToString() },
            { "Name", "Hijack" },
            { "ExpirationTime", DateTime.UtcNow.AddDays(30).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) },
            { "__RequestVerificationToken", csrf }
        }));
        Assert.AreEqual(HttpStatusCode.NotFound, editPostResp.StatusCode);

        var deletePostResp = await Http.PostAsync($"/ApiKey/Delete/{keyId}", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            { "__RequestVerificationToken", csrf }
        }));
        Assert.AreEqual(HttpStatusCode.NotFound, deletePostResp.StatusCode);
    }

    [TestMethod]
    public async Task SqliteMigration_AppliesUsageTelemetryColumnsAndAtomicIncrement()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"warp-telemetry-{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<SqliteContext>()
                .UseSqlite($"DataSource={dbPath}")
                .Options;

            await using var context = new SqliteContext(options);
            await context.Database.MigrateAsync();

            var user = new User
            {
                Id = Guid.NewGuid().ToString(),
                UserName = "sqlite-test-user",
                DisplayName = "SQLite Test User",
                Email = "sqlite@aiursoft.com"
            };
            context.Users.Add(user);

            var key = new WarpApiKey
            {
                Name = "SQLite Key",
                ApiKey = "sqlitewarpkey0123456789abcdef0123456789abcdef0123456789abcdef012",
                ExpireAt = DateTime.UtcNow.AddDays(30),
                UserId = user.Id
            };
            context.WarpApiKeys.Add(key);
            await context.SaveChangesAsync();

            var now = DateTime.UtcNow;
            var affected = await context.WarpApiKeys
                .Where(k => k.Id == key.Id)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(k => k.LastUsedAt, now)
                    .SetProperty(k => k.TotalUses, k => k.TotalUses + 1));

            Assert.AreEqual(1, affected);

            var reloaded = await context.WarpApiKeys.AsNoTracking().SingleAsync(k => k.Id == key.Id);
            Assert.AreEqual(1L, reloaded.TotalUses);
            Assert.IsNotNull(reloaded.LastUsedAt);
        }
        finally
        {
            if (File.Exists(dbPath))
            {
                File.Delete(dbPath);
            }
        }
    }
}
