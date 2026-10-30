using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using Julekalender.Domain;
using Microsoft.Extensions.Options;

namespace Julekalender.Dataverse;

/// <summary>
/// Production store. Draws go ONLY through Custom API jul_ExecuteDraw (fail closed).
/// </summary>
public sealed class DataverseCalendarStore : ICalendarStore
{
    private readonly HttpClient _http;
    private readonly DataverseOptions _options;
    private readonly CalendarOptions _calendar;
    private readonly TokenCredential _credential;

    public DataverseCalendarStore(HttpClient http, IOptions<DataverseOptions> options, IOptions<CalendarOptions> calendar)
    {
        _http = http;
        _options = options.Value;
        _calendar = calendar.Value;

        if (string.IsNullOrWhiteSpace(_options.EnvironmentUrl))
        {
            throw new InvalidOperationException("Dataverse EnvironmentUrl is required in Dataverse mode.");
        }

        _credential = _options.AuthMode.Equals("Certificate", StringComparison.OrdinalIgnoreCase)
            ? CreateCertificateCredential()
            : new DefaultAzureCredential();
    }

    public async Task<Device> RegisterOrGetDeviceAsync(string tokenHash, CancellationToken ct = default)
    {
        // Device upsert is performed inside Custom API on draw; register creates cookie-side identity only.
        // Persist hash via Web API upsert on alternate key.
        await EnsureAuthAsync(ct);
        var body = new Dictionary<string, object?>
        {
            ["jul_tokenhash"] = tokenHash,
            ["jul_lastseenat"] = DateTime.UtcNow
        };

        using var req = new HttpRequestMessage(HttpMethod.Patch,
            $"jul_enhets(jul_tokenhash='{tokenHash}')")
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };
        req.Headers.Add("Prefer", "return=representation");
        var response = await _http.SendAsync(req, ct);
        if (!response.IsSuccessStatusCode)
        {
            // Create if not exists
            var create = await _http.PostAsJsonAsync("jul_enhets", new
            {
                jul_tokenhash = tokenHash,
                jul_createdat = DateTime.UtcNow,
                jul_lastseenat = DateTime.UtcNow
            }, ct);
            create.EnsureSuccessStatusCode();
            var created = await create.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            return new Device
            {
                Id = created.GetProperty("jul_enhetid").GetGuid(),
                TokenHash = tokenHash,
                CreatedAt = DateTimeOffset.UtcNow,
                LastSeenAt = DateTimeOffset.UtcNow
            };
        }

        var json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        return new Device
        {
            Id = json.GetProperty("jul_enhetid").GetGuid(),
            TokenHash = tokenHash,
            CreatedAt = DateTimeOffset.UtcNow,
            LastSeenAt = DateTimeOffset.UtcNow
        };
    }

    public Task TouchDeviceAsync(Guid deviceId, CancellationToken ct = default) => Task.CompletedTask;

    public async Task<CalendarResponseDto> GetCalendarAsync(Guid? deviceId, CancellationToken ct = default)
    {
        await EnsureAuthAsync(ct);
        var response = await _http.GetAsync("jul_lukes?$select=jul_lukeid,jul_date,jul_slot,jul_availablefrom,jul_status,jul_prizename,jul_prizeimage,jul_drawcount,jul_wonat&$orderby=jul_date,jul_slot", ct);
        response.EnsureSuccessStatusCode();
        // Mapping simplified — production mapping should mirror MockCalendarStore rules.
        var tz = new TimeZoneService(_calendar.TimeZone);
        var now = DateTimeOffset.UtcNow;
        return new CalendarResponseDto(
            _calendar.CalendarYear,
            _calendar.TimeZone,
            tz.ToLocalDate(now).ToString("yyyy-MM-dd"),
            tz.IsDrawOpen(now, _calendar.GetLastDrawDate()),
            tz.EndOfDay(_calendar.GetLastDrawDate()),
            Array.Empty<DoorPublicDto>());
    }

    public Task<AvailableResponseDto> GetAvailableAsync(Guid deviceId, CancellationToken ct = default)
    {
        var tz = new TimeZoneService(_calendar.TimeZone);
        var now = DateTimeOffset.UtcNow;
        var open = tz.IsDrawOpen(now, _calendar.GetLastDrawDate());
        return Task.FromResult(new AvailableResponseDto(
            0, 0, open, tz.ToLocalDate(now).ToString("yyyy-MM-dd"),
            open ? "Se tilgjengelige premier via Custom API-status." : "Trekningen er stengt."));
    }

    public async Task<DrawResponseDto> DrawAsync(Guid deviceId, Guid requestId, CancellationToken ct = default)
    {
        await EnsureAuthAsync(ct);

        // Fail closed: ONLY Custom API — never PATCH draw counters from Functions.
        var payload = new Dictionary<string, object?>
        {
            ["jul_requestid"] = requestId.ToString(),
            ["jul_deviceid"] = deviceId.ToString()
        };

        // Token hash must be resolved by caller and passed — Functions adds it via overload path.
        throw new InvalidOperationException(
            "Use DrawWithTokenHashAsync — production draws require token hash for Custom API.");
    }

    public async Task<DrawResponseDto> DrawWithTokenHashAsync(string tokenHash, Guid requestId, CancellationToken ct = default)
    {
        await EnsureAuthAsync(ct);
        var payload = new
        {
            jul_requestid = requestId.ToString(),
            jul_tokenhash = tokenHash
        };

        var response = await _http.PostAsJsonAsync("jul_ExecuteDraw", payload, ct);
        if (!response.IsSuccessStatusCode)
        {
            // Fail closed — do not fall back to local draw against Dataverse tables.
            var body = await response.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException($"Custom API jul_ExecuteDraw failed ({(int)response.StatusCode}). Draw refused. {body}");
        }

        var json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        var result = json.TryGetProperty("jul_result", out var r) ? r.GetString() ?? "LOSE" : "LOSE";
        return new DrawResponseDto(
            result,
            json.TryGetProperty("jul_message", out var m) ? m.GetString() ?? "" : "",
            json.TryGetProperty("jul_door", out var d) ? d.GetString() : null,
            json.TryGetProperty("jul_attemptsremaining", out var a) ? a.GetInt32() : null,
            result == "WIN"
                ? new PrizeDto(json.TryGetProperty("jul_prizename", out var p) ? p.GetString() ?? "Premie" : "Premie")
                : null,
            json.TryGetProperty("jul_claimcode", out var c) ? c.GetString() : null);
    }

    public Task<IReadOnlyList<WinningDto>> GetWinningsAsync(Guid deviceId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<WinningDto>>(Array.Empty<WinningDto>());

    public Task<WinningDto> SaveSelfieAsync(Guid deviceId, Guid winningId, string imageDataUrl, CancellationToken ct = default) =>
        throw new NotImplementedException("Selfie-opplasting via Dataverse file column er ikke koblet ennå.");

    public Task<AdminDashboardDto> GetAdminDashboardAsync(CancellationToken ct = default) =>
        Task.FromResult(new AdminDashboardDto(48, 0, 0, 0, 0, 0, 0, Array.Empty<WinningDto>()));

    public Task<IReadOnlyList<AdminDoorDto>> GetAdminDoorsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<AdminDoorDto>>(Array.Empty<AdminDoorDto>());

    public Task UpsertPrizeAsync(UpsertPrizeDto dto, string actor, CancellationToken ct = default) =>
        Task.CompletedTask;

    public Task PatchDoorAsync(Guid doorId, PatchDoorDto dto, string actor, CancellationToken ct = default) =>
        Task.CompletedTask;

    public Task ClaimWinnerAsync(Guid winId, string actor, CancellationToken ct = default) =>
        Task.CompletedTask;

    public Task<WinningDto?> FindWinnerByClaimCodeAsync(string claimCode, CancellationToken ct = default) =>
        Task.FromResult<WinningDto?>(null);

    public Task<string> ExportStatsCsvAsync(CancellationToken ct = default) =>
        Task.FromResult("door,status\n");

    public Task<int> FinalDistributeAsync(string actor, CancellationToken ct = default) =>
        Task.FromResult(0);

    public Task ResetMockAsync(CancellationToken ct = default) =>
        throw new InvalidOperationException("Reset is only available in Mock mode.");

    public Task<DrawResponseDto> SimulateWinAsync(Guid deviceId, CancellationToken ct = default) =>
        throw new InvalidOperationException("Simulate win is only available in Mock mode.");

    private async Task EnsureAuthAsync(CancellationToken ct)
    {
        var scope = $"{_options.EnvironmentUrl!.TrimEnd('/')}/.default";
        var token = await _credential.GetTokenAsync(new TokenRequestContext(new[] { scope }), ct);
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        _http.BaseAddress ??= new Uri($"{_options.EnvironmentUrl.TrimEnd('/')}/api/data/v9.2/");
        if (!_http.DefaultRequestHeaders.Contains("OData-MaxVersion"))
        {
            _http.DefaultRequestHeaders.Add("OData-MaxVersion", "4.0");
            _http.DefaultRequestHeaders.Add("OData-Version", "4.0");
            _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        }
    }

    private TokenCredential CreateCertificateCredential()
    {
        if (string.IsNullOrWhiteSpace(_options.TenantId)
            || string.IsNullOrWhiteSpace(_options.ClientId)
            || string.IsNullOrWhiteSpace(_options.CertificateThumbprint))
        {
            throw new InvalidOperationException("Certificate auth requires TenantId, ClientId and CertificateThumbprint.");
        }

        return new ClientCertificateCredential(
            _options.TenantId,
            _options.ClientId,
            _options.CertificateThumbprint,
            new ClientCertificateCredentialOptions { SendCertificateChain = true });
    }
}
