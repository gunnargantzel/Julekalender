using System.Net;
using System.Text;
using System.Text.Json;
using Julekalender.Domain;
using Julekalender.Functions.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace Julekalender.Functions.Functions;

public sealed class AdminFunctions
{
    private readonly ICalendarStore _store;
    private readonly AdminAuth _auth;
    private readonly RateLimiter _rateLimiter;
    private readonly IClock _clock;
    private readonly ILogger<AdminFunctions> _logger;

    public AdminFunctions(
        ICalendarStore store,
        AdminAuth auth,
        RateLimiter rateLimiter,
        IClock clock,
        ILogger<AdminFunctions> logger)
    {
        _store = store;
        _auth = auth;
        _rateLimiter = rateLimiter;
        _clock = clock;
        _logger = logger;
    }

    // Note: Azure Functions reserves host routes under /admin — use /api/manage/* for admin REST.
    [Function("AdminDashboard")]
    public async Task<IActionResult> Dashboard(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "manage/dashboard")] HttpRequest req)
    {
        var (ok, _, error) = await _auth.ValidateAsync(req);
        if (!ok)
        {
            return new UnauthorizedObjectResult(new { error });
        }

        return new OkObjectResult(await _store.GetAdminDashboardAsync());
    }

    [Function("AdminDoors")]
    public async Task<IActionResult> Doors(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "manage/doors")] HttpRequest req)
    {
        var (ok, _, error) = await _auth.ValidateAsync(req);
        if (!ok)
        {
            return new UnauthorizedObjectResult(new { error });
        }

        return new OkObjectResult(await _store.GetAdminDoorsAsync());
    }

    [Function("AdminPrizes")]
    public async Task<IActionResult> UpsertPrize(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "manage/prizes")] HttpRequest req)
    {
        var (ok, actor, error) = await _auth.ValidateAsync(req);
        if (!ok)
        {
            return new UnauthorizedObjectResult(new { error });
        }

        var dto = await JsonSerializer.DeserializeAsync<UpsertPrizeDto>(req.Body, CaseInsensitive());
        if (dto is null || string.IsNullOrWhiteSpace(dto.PrizeName))
        {
            return new BadRequestObjectResult(new { error = "prizeName er påkrevd." });
        }

        await _store.UpsertPrizeAsync(dto, actor);
        return new OkObjectResult(new { saved = true });
    }

    [Function("AdminPatchDoor")]
    public async Task<IActionResult> PatchDoor(
        [HttpTrigger(AuthorizationLevel.Anonymous, "patch", Route = "manage/doors/{id:guid}")] HttpRequest req,
        Guid id)
    {
        var (ok, actor, error) = await _auth.ValidateAsync(req);
        if (!ok)
        {
            return new UnauthorizedObjectResult(new { error });
        }

        var dto = await JsonSerializer.DeserializeAsync<PatchDoorDto>(req.Body, CaseInsensitive());
        if (dto is null)
        {
            return new BadRequestObjectResult(new { error = "Ugyldig body." });
        }

        await _store.PatchDoorAsync(id, dto, actor);
        return new OkObjectResult(new { saved = true });
    }

    [Function("AdminClaimWinner")]
    public async Task<IActionResult> ClaimWinner(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "manage/winners/{id:guid}/claim")] HttpRequest req,
        Guid id)
    {
        var (ok, actor, error) = await _auth.ValidateAsync(req);
        if (!ok)
        {
            return new UnauthorizedObjectResult(new { error });
        }

        await _store.ClaimWinnerAsync(id, actor);
        return new OkObjectResult(new { claimed = true });
    }

    [Function("AdminSearchClaim")]
    public async Task<IActionResult> SearchClaim(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "manage/claim-search")] HttpRequest req)
    {
        var (ok, _, error) = await _auth.ValidateAsync(req);
        if (!ok)
        {
            return new UnauthorizedObjectResult(new { error });
        }

        if (!_rateLimiter.Allow("admin-claim-search", _clock.UtcNow))
        {
            return new ObjectResult(new { error = "Rate limit" }) { StatusCode = (int)HttpStatusCode.TooManyRequests };
        }

        var code = req.Query["code"].ToString();
        if (string.IsNullOrWhiteSpace(code))
        {
            return new BadRequestObjectResult(new { error = "code er påkrevd." });
        }

        var win = await _store.FindWinnerByClaimCodeAsync(code);
        return win is null
            ? new NotFoundObjectResult(new { error = "Ingen treff." })
            : new OkObjectResult(win);
    }

    [Function("AdminExport")]
    public async Task<IActionResult> Export(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "manage/export")] HttpRequest req)
    {
        var (ok, _, error) = await _auth.ValidateAsync(req);
        if (!ok)
        {
            return new UnauthorizedObjectResult(new { error });
        }

        var csv = await _store.ExportStatsCsvAsync();
        return new FileContentResult(Encoding.UTF8.GetBytes(csv), "text/csv")
        {
            FileDownloadName = "julekalender-stats.csv"
        };
    }

    [Function("AdminFinalDistribute")]
    public async Task<IActionResult> FinalDistribute(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "manage/final-distribution")] HttpRequest req)
    {
        var (ok, actor, error) = await _auth.ValidateAsync(req);
        if (!ok)
        {
            return new UnauthorizedObjectResult(new { error });
        }

        _logger.LogInformation("Final distribution by {Actor}", actor);
        var count = await _store.FinalDistributeAsync(actor);
        return new OkObjectResult(new { closedDoors = count });
    }

    [Function("AdminResetTest")]
    public async Task<IActionResult> ResetTest(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "manage/reset-test")] HttpRequest req)
    {
        var (ok, actor, error) = await _auth.ValidateAsync(req);
        if (!ok)
        {
            return new UnauthorizedObjectResult(new { error });
        }

        _logger.LogWarning("Test data reset by {Actor}", actor);
        try
        {
            var result = await _store.ResetTestDataAsync(actor);
            return new OkObjectResult(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Test reset failed");
            return new ObjectResult(new { error = "Nullstilling feilet.", detail = ex.Message })
            {
                StatusCode = (int)HttpStatusCode.BadGateway
            };
        }
    }

    private static JsonSerializerOptions CaseInsensitive() => new() { PropertyNameCaseInsensitive = true };
}
