using System.Net;
using System.Text.Json;
using Julekalender.Dataverse;
using Julekalender.Domain;
using Julekalender.Functions.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Julekalender.Functions.Functions;

public sealed class ParticipantFunctions
{
    private readonly ICalendarStore _store;
    private readonly RateLimiter _rateLimiter;
    private readonly IClock _clock;
    private readonly CalendarOptions _options;
    private readonly ILogger<ParticipantFunctions> _logger;
    private readonly DataverseCalendarStore? _dataverse;

    public ParticipantFunctions(
        ICalendarStore store,
        RateLimiter rateLimiter,
        IClock clock,
        IOptions<CalendarOptions> options,
        ILogger<ParticipantFunctions> logger,
        IServiceProvider services)
    {
        _store = store;
        _rateLimiter = rateLimiter;
        _clock = clock;
        _options = options.Value;
        _logger = logger;
        _dataverse = services.GetService(typeof(DataverseCalendarStore)) as DataverseCalendarStore;
    }

    [Function("RegisterDevice")]
    public async Task<IActionResult> RegisterDevice(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "devices/register")] HttpRequest req)
    {
        ApplyMockNow(req);
        string token;
        if (DeviceCookie.TryGetDeviceToken(req, out var existing))
        {
            token = existing;
        }
        else
        {
            token = TokenService.CreateDeviceToken();
        }

        var hash = TokenService.HashToken(token);
        // Never log device token — only short hash prefix for correlation.
        _logger.LogInformation("Register device hashPrefix={Prefix}", hash[..8]);

        var device = await _store.RegisterOrGetDeviceAsync(hash);
        var secure = req.IsHttps || string.Equals(Environment.GetEnvironmentVariable("AZURE_FUNCTIONS_ENVIRONMENT"), "Production", StringComparison.OrdinalIgnoreCase);
        DeviceCookie.SetDeviceCookies(req.HttpContext.Response, token, secure);
        return new OkObjectResult(new { deviceId = device.Id, registered = true });
    }

    [Function("GetCalendar")]
    public async Task<IActionResult> GetCalendar(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "calendar")] HttpRequest req)
    {
        ApplyMockNow(req);
        Guid? deviceId = null;
        if (DeviceCookie.TryGetDeviceToken(req, out var token))
        {
            var device = await _store.RegisterOrGetDeviceAsync(TokenService.HashToken(token));
            deviceId = device.Id;
        }

        return new OkObjectResult(await _store.GetCalendarAsync(deviceId));
    }

    [Function("GetAvailable")]
    public async Task<IActionResult> GetAvailable(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "calendar/available")] HttpRequest req)
    {
        ApplyMockNow(req);
        if (!DeviceCookie.TryGetDeviceToken(req, out var token))
        {
            return new UnauthorizedObjectResult(new { error = "Registrer enheten først." });
        }

        var device = await _store.RegisterOrGetDeviceAsync(TokenService.HashToken(token));
        return new OkObjectResult(await _store.GetAvailableAsync(device.Id));
    }

    [Function("Draw")]
    public async Task<IActionResult> Draw(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "draw")] HttpRequest req)
    {
        ApplyMockNow(req);
        if (!DeviceCookie.ValidateCsrf(req))
        {
            return new ObjectResult(new { error = "CSRF-validering feilet." }) { StatusCode = (int)HttpStatusCode.Forbidden };
        }

        if (!DeviceCookie.TryGetDeviceToken(req, out var token))
        {
            return new UnauthorizedObjectResult(new { error = "Registrer enheten først." });
        }

        var hash = TokenService.HashToken(token);
        if (!_rateLimiter.Allow($"draw:{hash[..16]}", _clock.UtcNow))
        {
            return new ObjectResult(new { error = "For mange forespørsler. Prøv igjen snart." })
            {
                StatusCode = (int)HttpStatusCode.TooManyRequests
            };
        }

        DrawRequestDto? body;
        try
        {
            body = await JsonSerializer.DeserializeAsync<DrawRequestDto>(req.Body, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
        }
        catch
        {
            return new BadRequestObjectResult(new { error = "Ugyldig JSON." });
        }

        if (body is null || body.RequestId == Guid.Empty)
        {
            return new BadRequestObjectResult(new { error = "requestId (uuid) er påkrevd." });
        }

        var device = await _store.RegisterOrGetDeviceAsync(hash);
        _logger.LogInformation("Draw requestId={RequestId} deviceHashPrefix={Prefix}", body.RequestId, hash[..8]);

        DrawResponseDto result;
        if (_dataverse is not null)
        {
            result = await _dataverse.DrawWithTokenHashAsync(hash, body.RequestId);
        }
        else
        {
            result = await _store.DrawAsync(device.Id, body.RequestId);
        }

        return new OkObjectResult(result);
    }

    [Function("GetWinnings")]
    public async Task<IActionResult> GetWinnings(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "winnings")] HttpRequest req)
    {
        ApplyMockNow(req);
        if (!DeviceCookie.TryGetDeviceToken(req, out var token))
        {
            return new UnauthorizedObjectResult(new { error = "Registrer enheten først." });
        }

        var device = await _store.RegisterOrGetDeviceAsync(TokenService.HashToken(token));
        return new OkObjectResult(await _store.GetWinningsAsync(device.Id));
    }

    [Function("SaveSelfie")]
    public async Task<IActionResult> SaveSelfie(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "winnings/{id:guid}/selfie")] HttpRequest req,
        Guid id)
    {
        ApplyMockNow(req);
        if (!DeviceCookie.ValidateCsrf(req))
        {
            return new ObjectResult(new { error = "CSRF-validering feilet." }) { StatusCode = (int)HttpStatusCode.Forbidden };
        }

        if (!DeviceCookie.TryGetDeviceToken(req, out var token))
        {
            return new UnauthorizedObjectResult(new { error = "Registrer enheten først." });
        }

        SaveSelfieDto? body;
        try
        {
            body = await JsonSerializer.DeserializeAsync<SaveSelfieDto>(req.Body, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
        }
        catch
        {
            return new BadRequestObjectResult(new { error = "Ugyldig JSON." });
        }

        if (body is null || string.IsNullOrWhiteSpace(body.ImageDataUrl))
        {
            return new BadRequestObjectResult(new { error = "imageDataUrl er påkrevd." });
        }

        var device = await _store.RegisterOrGetDeviceAsync(TokenService.HashToken(token));
        try
        {
            var updated = await _store.SaveSelfieAsync(device.Id, id, body.ImageDataUrl);
            return new OkObjectResult(updated);
        }
        catch (InvalidOperationException ex)
        {
            return new BadRequestObjectResult(new { error = ex.Message });
        }
    }

    [Function("ResetMock")]
    public async Task<IActionResult> ResetMock(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "dev/reset")] HttpRequest req)
    {
        if (!_options.Mode.Equals("Mock", StringComparison.OrdinalIgnoreCase) || !_options.AllowMock)
        {
            return new NotFoundResult();
        }

        await _store.ResetMockAsync();
        return new OkObjectResult(new { reset = true });
    }

    [Function("SimulateWin")]
    public async Task<IActionResult> SimulateWin(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "dev/simulate-win")] HttpRequest req)
    {
        if (!_options.Mode.Equals("Mock", StringComparison.OrdinalIgnoreCase) || !_options.AllowMock)
        {
            return new NotFoundResult();
        }

        ApplyMockNow(req);
        if (!DeviceCookie.ValidateCsrf(req))
        {
            return new ObjectResult(new { error = "CSRF-validering feilet." }) { StatusCode = (int)HttpStatusCode.Forbidden };
        }

        if (!DeviceCookie.TryGetDeviceToken(req, out var token))
        {
            return new UnauthorizedObjectResult(new { error = "Registrer enheten først." });
        }

        var device = await _store.RegisterOrGetDeviceAsync(TokenService.HashToken(token));
        var result = await _store.SimulateWinAsync(device.Id);
        return new OkObjectResult(result);
    }

    private void ApplyMockNow(HttpRequest req)
    {
        if (!_options.Mode.Equals("Mock", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (_clock is MutableClock mutable
            && req.Headers.TryGetValue("X-Mock-Now", out var value)
            && DateTimeOffset.TryParse(value.ToString(), out var parsed))
        {
            mutable.UtcNow = parsed.ToUniversalTime();
        }
    }
}
