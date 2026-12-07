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
    private readonly SemaphoreSlim _authLock = new(1, 1);
    private string? _cachedToken;
    private DateTimeOffset _tokenExpiresOn;

    public DataverseCalendarStore(HttpClient http, IOptions<DataverseOptions> options, IOptions<CalendarOptions> calendar)
    {
        _http = http;
        _options = options.Value;
        _calendar = calendar.Value;

        if (string.IsNullOrWhiteSpace(_options.EnvironmentUrl))
        {
            throw new InvalidOperationException("Dataverse EnvironmentUrl is required in Dataverse mode.");
        }

        _http.BaseAddress ??= new Uri($"{_options.EnvironmentUrl.TrimEnd('/')}/api/data/v9.2/");
        if (!_http.DefaultRequestHeaders.Contains("OData-MaxVersion"))
        {
            _http.DefaultRequestHeaders.Add("OData-MaxVersion", "4.0");
            _http.DefaultRequestHeaders.Add("OData-Version", "4.0");
            _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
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

    public async Task TouchDeviceAsync(Guid deviceId, CancellationToken ct = default)
    {
        await EnsureAuthAsync(ct);
        var body = new Dictionary<string, object?> { ["jul_lastseenat"] = DateTime.UtcNow };
        using var req = new HttpRequestMessage(HttpMethod.Patch, $"jul_enhets({deviceId})")
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };
        await _http.SendAsync(req, ct);
    }

    public async Task<CalendarResponseDto> GetCalendarAsync(Guid? deviceId, CancellationToken ct = default)
    {
        await EnsureAuthAsync(ct);
        var doors = await FetchDoorsAsync(ct);
        var tz = new TimeZoneService(_calendar.TimeZone);
        var now = DateTimeOffset.UtcNow;
        var drawOpen = tz.IsDrawOpen(now, _calendar.GetStartDate(), _calendar.GetLastDrawDate());
        var publicDoors = doors
            .Select(d => ToPublic(d, now, drawOpen))
            .ToList();

        return new CalendarResponseDto(
            _calendar.CalendarYear,
            _calendar.TimeZone,
            tz.ToLocalDate(now).ToString("yyyy-MM-dd"),
            drawOpen,
            tz.EndOfDay(_calendar.GetLastDrawDate()),
            publicDoors);
    }

    public async Task<AvailableResponseDto> GetAvailableAsync(Guid deviceId, CancellationToken ct = default)
    {
        var tz = new TimeZoneService(_calendar.TimeZone);
        var now = DateTimeOffset.UtcNow;
        var localDate = tz.ToLocalDate(now).ToString("yyyy-MM-dd");
        if (tz.IsAfterDrawSeason(now, _calendar.GetLastDrawDate()))
        {
            return new AvailableResponseDto(0, 0, false, localDate, "Trekningen er stengt for i år.");
        }

        if (tz.IsBeforeDrawSeason(now, _calendar.GetStartDate()))
        {
            return new AvailableResponseDto(0, 0, false, localDate, "Det er ingen trekking i dag.");
        }

        await EnsureAuthAsync(ct);
        var doors = await FetchDoorsAsync(ct);
        var attemptCounts = await FetchAttemptCountsAsync(deviceId, ct);
        var maxAttempts = _calendar.MaxAttemptsPerDevicePerPrize;
        var maxDraws = _calendar.MaxDrawsPerPrize;

        var eligible = doors.Where(d =>
            d.Status == 1
            && d.AvailableFrom <= now
            && d.DrawCount < maxDraws
            && attemptCounts.GetValueOrDefault(d.Id, 0) < maxAttempts).ToList();

        var attemptsRemaining = eligible.Sum(d =>
            Math.Max(0, maxAttempts - attemptCounts.GetValueOrDefault(d.Id, 0)));

        string message;
        if (eligible.Count > 0)
        {
            message = $"{eligible.Count} premier og {attemptsRemaining} forsøk tilgjengelig.";
        }
        else
        {
            // Distinguish "you used your attempts on open doors" from "no open prizes left".
            var openDoors = doors.Count(d =>
                d.Status == 1 && d.AvailableFrom <= now && d.DrawCount < maxDraws);
            message = openDoors > 0
                ? "Du har brukt alle forsøk på dagens åpne luker. Kom tilbake når nye luker åpner."
                : "Dagens premier er allerede vunnet. Kom tilbake i morgen — da åpner nye luker.";
        }

        return new AvailableResponseDto(
            eligible.Count,
            attemptsRemaining,
            true,
            localDate,
            message);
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
        Guid? winningId = null;
        if (json.TryGetProperty("jul_winningid", out var wid) && wid.ValueKind == JsonValueKind.String
            && Guid.TryParse(wid.GetString(), out var parsedWin) && parsedWin != Guid.Empty)
        {
            winningId = parsedWin;
        }

        return new DrawResponseDto(
            result,
            json.TryGetProperty("jul_message", out var m) ? m.GetString() ?? "" : "",
            json.TryGetProperty("jul_door", out var d) ? d.GetString() : null,
            json.TryGetProperty("jul_attemptsremaining", out var a) ? a.GetInt32() : null,
            result == "WIN"
                ? new PrizeDto(json.TryGetProperty("jul_prizename", out var p) ? p.GetString() ?? "Premie" : "Premie")
                : null,
            null,
            winningId,
            RequiresSelfie: result == "WIN");
    }

    public async Task<IReadOnlyList<WinningDto>> GetWinningsAsync(Guid deviceId, CancellationToken ct = default)
    {
        await EnsureAuthAsync(ct);
        var doors = await FetchDoorsAsync(ct);
        var doorMap = doors.ToDictionary(d => d.Id);
        var response = await _http.GetAsync(
            $"jul_gevinsts?$select=jul_gevinstid,_jul_lukeid_value,jul_claim_code,jul_status,jul_wonat,jul_claimedat,jul_has_selfie&$filter=_jul_enhetid_value eq {deviceId}&$orderby=jul_wonat desc&$top=100",
            ct);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        var list = new List<WinningDto>();
        if (!json.TryGetProperty("value", out var values))
        {
            return list;
        }

        foreach (var row in values.EnumerateArray())
        {
            list.Add(await MapWinningAsync(row, doorMap, includeSelfieBytes: true, ct));
        }

        return list;
    }

    public async Task<WinningDto> SaveSelfieAsync(Guid deviceId, Guid winningId, string imageDataUrl, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(imageDataUrl)
            || !imageDataUrl.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Ugyldig selfibilde.");
        }

        if (imageDataUrl.Length > 1_500_000)
        {
            throw new InvalidOperationException("Selfien er for stor. Ta et nytt bilde.");
        }

        await EnsureAuthAsync(ct);
        var winResponse = await _http.GetAsync(
            $"jul_gevinsts({winningId})?$select=jul_gevinstid,_jul_enhetid_value,_jul_lukeid_value,jul_claim_code,jul_status,jul_wonat,jul_claimedat,jul_has_selfie",
            ct);
        if (!winResponse.IsSuccessStatusCode)
        {
            throw new InvalidOperationException("Gevinst ikke funnet.");
        }

        var winJson = await winResponse.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        if (!winJson.TryGetProperty("_jul_enhetid_value", out var owner)
            || !Guid.TryParse(owner.GetString(), out var ownerId)
            || ownerId != deviceId)
        {
            throw new InvalidOperationException("Gevinst ikke funnet for denne enheten.");
        }

        // Dataverse file columns require Content-Type: application/octet-stream (not image/jpeg).
        // MIME type is inferred from x-ms-file-name; image/* yields 415 Unsupported Media Type.
        // Overwrite (retake) needs If-Match: *; first upload uses If-None-Match: null.
        var (bytes, _, fileName) = ParseDataUrl(imageDataUrl);
        var alreadyHasSelfie = winJson.TryGetProperty("jul_has_selfie", out var hasSelfieProp)
            && ((hasSelfieProp.ValueKind == JsonValueKind.True)
                || (hasSelfieProp.ValueKind == JsonValueKind.Number && hasSelfieProp.GetInt32() != 0)
                || (hasSelfieProp.ValueKind == JsonValueKind.String
                    && bool.TryParse(hasSelfieProp.GetString(), out var flag) && flag));

        async Task<HttpResponseMessage> UploadAsync(bool overwrite)
        {
            using var put = new HttpRequestMessage(HttpMethod.Patch, $"jul_gevinsts({winningId})/jul_selfie")
            {
                Content = new ByteArrayContent(bytes)
            };
            put.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            put.Headers.TryAddWithoutValidation("x-ms-file-name", fileName);
            if (overwrite)
            {
                put.Headers.TryAddWithoutValidation("If-Match", "*");
            }
            else
            {
                put.Headers.TryAddWithoutValidation("If-None-Match", "null");
            }

            return await _http.SendAsync(put, ct);
        }

        var upload = await UploadAsync(overwrite: alreadyHasSelfie);
        // 412 = file already present / empty mismatch — retry the opposite concurrency mode.
        if ((int)upload.StatusCode == 412)
        {
            upload.Dispose();
            upload = await UploadAsync(overwrite: !alreadyHasSelfie);
        }

        if (!upload.IsSuccessStatusCode)
        {
            var body = await upload.Content.ReadAsStringAsync(ct);
            upload.Dispose();
            throw new InvalidOperationException($"Kunne ikke lagre selfie ({(int)upload.StatusCode}). {body}");
        }

        upload.Dispose();

        var flagBody = new Dictionary<string, object?> { ["jul_has_selfie"] = true };
        using var patch = new HttpRequestMessage(HttpMethod.Patch, $"jul_gevinsts({winningId})")
        {
            Content = new StringContent(JsonSerializer.Serialize(flagBody), Encoding.UTF8, "application/json")
        };
        var flagResponse = await _http.SendAsync(patch, ct);
        flagResponse.EnsureSuccessStatusCode();

        await WriteAuditAsync("selfie.save", "jul_gevinst", winningId.ToString(), null, "selfie", $"device:{deviceId}", ct);

        var doors = (await FetchDoorsAsync(ct)).ToDictionary(d => d.Id);
        winJson = await (await _http.GetAsync(
            $"jul_gevinsts({winningId})?$select=jul_gevinstid,_jul_lukeid_value,jul_claim_code,jul_status,jul_wonat,jul_claimedat,jul_has_selfie",
            ct)).Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        return await MapWinningAsync(winJson, doors, includeSelfieBytes: true, ct);
    }

    public async Task<AdminDashboardDto> GetAdminDashboardAsync(CancellationToken ct = default)
    {
        await EnsureAuthAsync(ct);
        var doors = await FetchDoorsAsync(ct);
        var maxDraws = _calendar.MaxDrawsPerPrize;
        var winners = await FetchAllWinningsAsync(includeSelfieBytes: true, ct);
        var draws = await CountEntityAsync("jul_treknings", ct);
        var devices = await CountEntityAsync("jul_enhets", ct);

        return new AdminDashboardDto(
            doors.Count,
            winners.Count,
            doors.Count(d => d.Status == 1 && d.DrawCount < maxDraws),
            draws,
            devices,
            winners.Count(w => string.Equals(w.Status, "Unclaimed", StringComparison.OrdinalIgnoreCase)),
            doors.Count(d => d.Status != 2),
            winners);
    }

    public async Task<IReadOnlyList<AdminDoorDto>> GetAdminDoorsAsync(CancellationToken ct = default)
    {
        await EnsureAuthAsync(ct);
        var doors = await FetchDoorsAsync(ct);
        var drawCounts = await CountDrawsByDoorAsync(ct);
        return doors
            .OrderBy(d => d.Date)
            .ThenBy(d => d.Slot)
            .Select(d =>
            {
                var label = DoorLabel(d);
                return new AdminDoorDto(
                    d.Id,
                    label,
                    DateOnly.FromDateTime(d.Date.UtcDateTime),
                    d.Slot,
                    StatusName(d.Status),
                    d.PrizeName ?? "",
                    d.PrizeDescription ?? "",
                    d.PrizeImageUrl,
                    d.DrawCount,
                    _calendar.MaxDrawsPerPrize,
                    d.AvailableFrom,
                    d.WonAt,
                    d.Status == 2,
                    drawCounts.GetValueOrDefault(d.Id, d.DrawCount));
            })
            .ToList();
    }

    public async Task UpsertPrizeAsync(UpsertPrizeDto dto, string actor, CancellationToken ct = default)
    {
        if (!dto.DoorId.HasValue)
        {
            throw new InvalidOperationException("Luke ikke funnet.");
        }

        await EnsureAuthAsync(ct);
        var body = new Dictionary<string, object?>
        {
            ["jul_prizename"] = dto.PrizeName
        };
        if (dto.PrizeDescription != null)
        {
            body["jul_prizedescription"] = dto.PrizeDescription;
        }

        if (dto.PrizeImageUrl != null)
        {
            body["jul_prizeimage"] = dto.PrizeImageUrl;
        }

        using var req = new HttpRequestMessage(HttpMethod.Patch, $"jul_lukes({dto.DoorId.Value})")
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };
        var response = await _http.SendAsync(req, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException("Luke ikke funnet.");
        }

        await WriteAuditAsync("prize.upsert", "jul_luke", dto.DoorId.Value.ToString(), null, dto.PrizeName, actor, ct);
    }

    public async Task PatchDoorAsync(Guid doorId, PatchDoorDto dto, string actor, CancellationToken ct = default)
    {
        await EnsureAuthAsync(ct);
        var body = new Dictionary<string, object?>();
        string? oldStatus = null;
        if (!string.IsNullOrWhiteSpace(dto.Status))
        {
            body["jul_status"] = ParseDoorStatus(dto.Status);
            oldStatus = dto.Status;
        }

        if (!string.IsNullOrWhiteSpace(dto.PrizeName))
        {
            body["jul_prizename"] = dto.PrizeName;
        }

        if (dto.PrizeDescription != null)
        {
            body["jul_prizedescription"] = dto.PrizeDescription;
        }

        if (dto.PrizeImageUrl != null)
        {
            body["jul_prizeimage"] = dto.PrizeImageUrl;
        }

        if (body.Count == 0)
        {
            return;
        }

        using var req = new HttpRequestMessage(HttpMethod.Patch, $"jul_lukes({doorId})")
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };
        var response = await _http.SendAsync(req, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException("Luke ikke funnet.");
        }

        await WriteAuditAsync("door.patch", "jul_luke", doorId.ToString(), oldStatus, dto.Status, actor, ct);
    }

    public async Task ClaimWinnerAsync(Guid winId, string actor, CancellationToken ct = default)
    {
        await EnsureAuthAsync(ct);
        var body = new Dictionary<string, object?>
        {
            ["jul_status"] = 1,
            ["jul_claimedat"] = DateTime.UtcNow.Date
        };
        using var req = new HttpRequestMessage(HttpMethod.Patch, $"jul_gevinsts({winId})")
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };
        var response = await _http.SendAsync(req, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException("Gevinst ikke funnet.");
        }

        await WriteAuditAsync("winner.claim", "jul_gevinst", winId.ToString(), "Unclaimed", "Claimed", actor, ct);
    }

    public async Task<WinningDto?> FindWinnerByClaimCodeAsync(string claimCode, CancellationToken ct = default)
    {
        await EnsureAuthAsync(ct);
        var hash = TokenService.HashClaimCode(claimCode);
        var response = await _http.GetAsync(
            $"jul_gevinsts?$select=jul_gevinstid,_jul_lukeid_value,jul_claim_code,jul_status,jul_wonat,jul_claimedat,jul_has_selfie&$filter=jul_claimcodehash eq '{hash}'&$top=1",
            ct);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        if (!json.TryGetProperty("value", out var values) || values.GetArrayLength() == 0)
        {
            return null;
        }

        var doors = (await FetchDoorsAsync(ct)).ToDictionary(d => d.Id);
        return await MapWinningAsync(values[0], doors, includeSelfieBytes: true, ct);
    }

    public async Task<string> ExportStatsCsvAsync(CancellationToken ct = default)
    {
        await EnsureAuthAsync(ct);
        var doors = await FetchDoorsAsync(ct);
        var sb = new StringBuilder();
        sb.AppendLine("door,date,slot,status,prize,drawCount,wonAt");
        foreach (var d in doors.OrderBy(x => x.Date).ThenBy(x => x.Slot))
        {
            var label = DoorLabel(d);
            sb.AppendLine($"{label},{d.Date:yyyy-MM-dd},{d.Slot},{StatusName(d.Status)},{EscapeCsv(d.PrizeName)},{d.DrawCount},{d.WonAt:o}");
        }

        return sb.ToString();
    }

    public async Task<int> FinalDistributeAsync(string actor, CancellationToken ct = default)
    {
        await EnsureAuthAsync(ct);
        var tz = new TimeZoneService(_calendar.TimeZone);
        var now = DateTimeOffset.UtcNow;
        if (!tz.IsAfterDrawSeason(now, _calendar.GetLastDrawDate()))
        {
            throw new InvalidOperationException("Sluttfordeling kan først kjøres etter at trekningen er stengt.");
        }

        var doors = await FetchDoorsAsync(ct);
        var count = 0;
        foreach (var door in doors.Where(d => d.Status == 1))
        {
            var body = new Dictionary<string, object?> { ["jul_status"] = 3 };
            using var req = new HttpRequestMessage(HttpMethod.Patch, $"jul_lukes({door.Id})")
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
            };
            var response = await _http.SendAsync(req, ct);
            response.EnsureSuccessStatusCode();
            await WriteAuditAsync("final.distribute", "jul_luke", door.Id.ToString(), "Available", "Closed", actor, ct);
            count++;
        }

        return count;
    }

    public Task ResetMockAsync(CancellationToken ct = default) =>
        throw new InvalidOperationException("Reset is only available in Mock mode.");

    public async Task<ResetTestDataResult> ResetTestDataAsync(string actor, CancellationToken ct = default)
    {
        await EnsureAuthAsync(ct);

        // Attempt counters are derived from trekning rows — deleting them clears all device attempts.
        var drawsDeleted = await DeleteAllAsync("jul_treknings", "jul_trekningid", ct);
        var winsDeleted = await DeleteAllAsync("jul_gevinsts", "jul_gevinstid", ct);
        // Devices themselves are harmless; trekning wipe already resets forsøk.

        var doors = await FetchDoorsAsync(ct);
        var lastDraw = _calendar.GetLastDrawDate();
        var doorsReset = 0;
        var rng = Random.Shared;
        var tz = new TimeZoneService(_calendar.TimeZone);

        foreach (var door in doors)
        {
            DateOnly localDay;
            try
            {
                localDay = tz.ToLocalDate(door.Date);
            }
            catch
            {
                localDay = DateOnly.FromDateTime(door.Date.UtcDateTime);
            }

            var isDecemberDoor = localDay.Month == 12 && localDay.Day is >= 1 and <= 24;
            await ClearDoorWinnerRefAsync(door.Id, ct);

            // Keep only December 1–24 as draw doors; close any leftover smoke/test doors.
            if (!isDecemberDoor)
            {
                var closeBody = new Dictionary<string, object?>
                {
                    ["jul_status"] = 3,
                    ["jul_drawcount"] = 0
                };
                using var closeReq = new HttpRequestMessage(HttpMethod.Patch, $"jul_lukes({door.Id})")
                {
                    Content = new StringContent(JsonSerializer.Serialize(closeBody), Encoding.UTF8, "application/json")
                };
                var closeResponse = await _http.SendAsync(closeReq, ct);
                closeResponse.EnsureSuccessStatusCode();
                continue;
            }

            var avail = localDay > lastDraw ? lastDraw : localDay;
            var body = new Dictionary<string, object?>
            {
                ["jul_status"] = 1,
                ["jul_drawcount"] = 0,
                ["jul_winnerposition"] = rng.Next(1, _calendar.MaxDrawsPerPrize + 1),
                ["jul_availablefrom"] = avail.ToString("yyyy-MM-dd"),
                ["jul_date"] = localDay.ToString("yyyy-MM-dd")
            };
            using var req = new HttpRequestMessage(HttpMethod.Patch, $"jul_lukes({door.Id})")
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
            };
            var response = await _http.SendAsync(req, ct);
            response.EnsureSuccessStatusCode();
            doorsReset++;
        }

        await WriteAuditAsync(
            "test.reset",
            "jul_kalender",
            "all",
            null,
            $"doors={doorsReset};draws={drawsDeleted};wins={winsDeleted}",
            actor,
            ct);
        return new ResetTestDataResult(doorsReset, drawsDeleted, winsDeleted);
    }

    public async Task<IReadOnlyList<WinningDto>> GetWallOfFameAsync(CancellationToken ct = default)
    {
        await EnsureAuthAsync(ct);
        var all = await FetchAllWinningsAsync(includeSelfieBytes: false, ct);
        return all.Where(w => w.HasSelfie).OrderBy(w => w.WonAt).ToList();
    }

    public async Task<(byte[] Bytes, string ContentType)?> GetSelfieContentAsync(Guid winningId, CancellationToken ct = default)
    {
        await EnsureAuthAsync(ct);
        try
        {
            var response = await _http.GetAsync($"jul_gevinsts({winningId})/jul_selfie/$value", ct);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length == 0)
            {
                return null;
            }

            var contentType = response.Content.Headers.ContentType?.MediaType ?? "image/jpeg";
            return (bytes, contentType);
        }
        catch
        {
            return null;
        }
    }

    private async Task ClearDoorWinnerRefAsync(Guid doorId, CancellationToken ct)
    {
        try
        {
            // Lookup fields cannot be cleared with JSON null — DELETE the $ref instead.
            await _http.DeleteAsync($"jul_lukes({doorId})/jul_WinnerDeviceId/$ref", ct);
        }
        catch
        {
            // Already empty or navigation name differs — ignore.
        }
    }

    private async Task<int> DeleteAllAsync(string collection, string idField, CancellationToken ct)
    {
        var deleted = 0;
        while (true)
        {
            var response = await _http.GetAsync($"{collection}?$select={idField}&$top=100", ct);
            if (!response.IsSuccessStatusCode)
            {
                break;
            }

            var json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            if (!json.TryGetProperty("value", out var values) || values.GetArrayLength() == 0)
            {
                break;
            }

            foreach (var row in values.EnumerateArray())
            {
                if (!row.TryGetProperty(idField, out var idNode))
                {
                    continue;
                }

                var id = idNode.ValueKind switch
                {
                    JsonValueKind.String => idNode.GetString(),
                    JsonValueKind.Null => null,
                    _ => idNode.GetRawText().Trim('"')
                };
                if (string.IsNullOrWhiteSpace(id) || !Guid.TryParse(id, out _))
                {
                    continue;
                }

                var del = await _http.DeleteAsync($"{collection}({id})", ct);
                if (del.IsSuccessStatusCode || (int)del.StatusCode == 204)
                {
                    deleted++;
                }
                else
                {
                    var err = await del.Content.ReadAsStringAsync(ct);
                    throw new InvalidOperationException(
                        $"Kunne ikke slette {collection}({id}): {(int)del.StatusCode} {err}");
                }
            }
        }

        return deleted;
    }

    private sealed record DoorRow(
        Guid Id,
        DateTimeOffset Date,
        string Slot,
        DateTimeOffset AvailableFrom,
        int Status,
        string? PrizeName,
        string? PrizeDescription,
        string? PrizeImageUrl,
        int DrawCount,
        DateTimeOffset? WonAt);

    private async Task<List<DoorRow>> FetchDoorsAsync(CancellationToken ct)
    {
        var response = await _http.GetAsync(
            "jul_lukes?$select=jul_lukeid,jul_date,jul_slot,jul_availablefrom,jul_status,jul_prizename,jul_prizedescription,jul_prizeimage,jul_drawcount,jul_wonat&$orderby=jul_date,jul_slot&$top=200",
            ct);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        var list = new List<DoorRow>();
        if (!json.TryGetProperty("value", out var values))
        {
            return list;
        }

        foreach (var row in values.EnumerateArray())
        {
            var id = row.GetProperty("jul_lukeid").GetGuid();
            var date = ReadDate(row, "jul_date");
            var available = ReadDate(row, "jul_availablefrom");
            var status = row.TryGetProperty("jul_status", out var st) && st.ValueKind == JsonValueKind.Number
                ? st.GetInt32()
                : 0;
            var drawCount = row.TryGetProperty("jul_drawcount", out var dc) && dc.ValueKind == JsonValueKind.Number
                ? dc.GetInt32()
                : 0;
            DateTimeOffset? wonAt = null;
            if (row.TryGetProperty("jul_wonat", out var wa) && wa.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(wa.GetString(), out var parsedWon))
            {
                wonAt = parsedWon;
            }

            list.Add(new DoorRow(
                id,
                date,
                row.TryGetProperty("jul_slot", out var slot) ? slot.GetString() ?? "A" : "A",
                available,
                status,
                row.TryGetProperty("jul_prizename", out var pn) ? pn.GetString() : null,
                row.TryGetProperty("jul_prizedescription", out var pd) ? pd.GetString() : null,
                row.TryGetProperty("jul_prizeimage", out var pi) ? pi.GetString() : null,
                drawCount,
                wonAt));
        }

        return list;
    }

    private async Task<List<WinningDto>> FetchAllWinningsAsync(bool includeSelfieBytes, CancellationToken ct)
    {
        var doors = (await FetchDoorsAsync(ct)).ToDictionary(d => d.Id);
        var response = await _http.GetAsync(
            "jul_gevinsts?$select=jul_gevinstid,_jul_lukeid_value,jul_claim_code,jul_status,jul_wonat,jul_claimedat,jul_has_selfie&$orderby=jul_wonat desc&$top=500",
            ct);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        var list = new List<WinningDto>();
        if (!json.TryGetProperty("value", out var values))
        {
            return list;
        }

        foreach (var row in values.EnumerateArray())
        {
            list.Add(await MapWinningAsync(row, doors, includeSelfieBytes, ct));
        }

        return list;
    }

    private async Task<WinningDto> MapWinningAsync(
        JsonElement row,
        IReadOnlyDictionary<Guid, DoorRow> doors,
        bool includeSelfieBytes,
        CancellationToken ct)
    {
        var id = row.GetProperty("jul_gevinstid").GetGuid();
        Guid lukeId = Guid.Empty;
        if (row.TryGetProperty("_jul_lukeid_value", out var lukeRaw) && lukeRaw.ValueKind == JsonValueKind.String)
        {
            Guid.TryParse(lukeRaw.GetString(), out lukeId);
        }

        doors.TryGetValue(lukeId, out var door);
        var label = door is null ? "?" : DoorLabel(door);
        var status = ClaimStatusName(
            row.TryGetProperty("jul_status", out var st) && st.ValueKind == JsonValueKind.Number ? st.GetInt32() : 0);
        var wonAt = row.TryGetProperty("jul_wonat", out var wa) && wa.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(wa.GetString(), out var w)
            ? w
            : DateTimeOffset.MinValue;
        DateTimeOffset? claimedAt = null;
        if (row.TryGetProperty("jul_claimedat", out var ca) && ca.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(ca.GetString(), out var claimed))
        {
            claimedAt = claimed;
        }

        var hasSelfie = row.TryGetProperty("jul_has_selfie", out var hs)
            && hs.ValueKind is JsonValueKind.True or JsonValueKind.False
            && hs.GetBoolean();
        string? selfieDataUrl = null;
        if (hasSelfie && includeSelfieBytes)
        {
            selfieDataUrl = await TryDownloadSelfieDataUrlAsync(id, ct);
        }

        return new WinningDto(
            id,
            label,
            door?.PrizeName ?? "Premie",
            door?.PrizeImageUrl,
            row.TryGetProperty("jul_claim_code", out var code) ? code.GetString() ?? "" : "",
            status,
            wonAt,
            claimedAt,
            selfieDataUrl,
            hasSelfie);
    }

    private async Task<string?> TryDownloadSelfieDataUrlAsync(Guid winningId, CancellationToken ct)
    {
        try
        {
            var response = await _http.GetAsync($"jul_gevinsts({winningId})/jul_selfie/$value", ct);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            var contentType = response.Content.Headers.ContentType?.MediaType ?? "image/jpeg";
            return $"data:{contentType};base64,{Convert.ToBase64String(bytes)}";
        }
        catch
        {
            return null;
        }
    }

    private async Task<int> CountEntityAsync(string collection, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{collection}?$count=true&$top=1");
        req.Headers.TryAddWithoutValidation("Prefer", "odata.include-annotations=\"*\"");
        var response = await _http.SendAsync(req, ct);
        if (!response.IsSuccessStatusCode)
        {
            return 0;
        }

        var json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        if (json.TryGetProperty("@odata.count", out var count) && count.ValueKind == JsonValueKind.Number)
        {
            return count.GetInt32();
        }

        return json.TryGetProperty("value", out var values) ? values.GetArrayLength() : 0;
    }

    private async Task<Dictionary<Guid, int>> CountDrawsByDoorAsync(CancellationToken ct)
    {
        var counts = new Dictionary<Guid, int>();
        var response = await _http.GetAsync("jul_treknings?$select=_jul_lukeid_value&$top=5000", ct);
        if (!response.IsSuccessStatusCode)
        {
            return counts;
        }

        var json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        if (!json.TryGetProperty("value", out var values))
        {
            return counts;
        }

        foreach (var row in values.EnumerateArray())
        {
            if (!row.TryGetProperty("_jul_lukeid_value", out var raw) || raw.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            if (!Guid.TryParse(raw.GetString(), out var doorId))
            {
                continue;
            }

            counts[doorId] = counts.GetValueOrDefault(doorId, 0) + 1;
        }

        return counts;
    }

    private async Task WriteAuditAsync(
        string action,
        string entity,
        string entityId,
        string? oldValue,
        string? newValue,
        string actor,
        CancellationToken ct)
    {
        try
        {
            await _http.PostAsJsonAsync("jul_auditlogs", new
            {
                jul_action = action,
                jul_entityname = entity,
                jul_entityid = entityId,
                jul_oldvalue = oldValue,
                jul_newvalue = newValue,
                jul_actor = actor,
                jul_createdat = DateTime.UtcNow
            }, ct);
        }
        catch
        {
            // Audit must not break primary writes.
        }
    }

    private static (byte[] Bytes, string ContentType, string FileName) ParseDataUrl(string dataUrl)
    {
        var comma = dataUrl.IndexOf(',');
        if (comma < 0)
        {
            throw new InvalidOperationException("Ugyldig selfibilde.");
        }

        var meta = dataUrl[..comma];
        var payload = dataUrl[(comma + 1)..];
        var contentType = "image/jpeg";
        var mimeEnd = meta.IndexOf(';');
        if (meta.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            contentType = mimeEnd > 5 ? meta[5..mimeEnd] : meta[5..];
        }

        var ext = contentType.Contains("png", StringComparison.OrdinalIgnoreCase) ? "png"
            : contentType.Contains("webp", StringComparison.OrdinalIgnoreCase) ? "webp"
            : "jpg";
        return (Convert.FromBase64String(payload), contentType, $"selfie.{ext}");
    }

    private static string DoorLabel(DoorRow d)
    {
        try
        {
            return $"{DateOnly.FromDateTime(d.Date.DateTime).Day}{d.Slot}";
        }
        catch
        {
            return $"{d.Date.Day}{d.Slot}";
        }
    }

    private static string StatusName(int status) => status switch
    {
        1 => "Available",
        2 => "Won",
        3 => "Closed",
        _ => "Locked"
    };

    private static string ClaimStatusName(int status) => status switch
    {
        1 => "Claimed",
        2 => "FinalDistributed",
        _ => "Unclaimed"
    };

    private static int ParseDoorStatus(string status) =>
        status.Trim().ToLowerInvariant() switch
        {
            "available" => 1,
            "won" => 2,
            "closed" => 3,
            _ => throw new InvalidOperationException($"Ukjent lukestatus: {status}")
        };

    private static string EscapeCsv(string? value) =>
        "\"" + (value ?? string.Empty).Replace("\"", "\"\"") + "\"";

    private async Task<Dictionary<Guid, int>> FetchAttemptCountsAsync(Guid deviceId, CancellationToken ct)
    {
        var counts = new Dictionary<Guid, int>();
        var response = await _http.GetAsync(
            $"jul_treknings?$select=_jul_lukeid_value&$filter=_jul_enhetid_value eq {deviceId}&$top=500",
            ct);
        if (!response.IsSuccessStatusCode)
        {
            // Don't fail available-count if trekning query is unavailable — treat as 0 attempts.
            return counts;
        }

        var json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        if (!json.TryGetProperty("value", out var values))
        {
            return counts;
        }

        foreach (var row in values.EnumerateArray())
        {
            if (!row.TryGetProperty("_jul_lukeid_value", out var raw) || raw.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            if (!Guid.TryParse(raw.GetString(), out var doorId))
            {
                continue;
            }

            counts[doorId] = counts.GetValueOrDefault(doorId, 0) + 1;
        }

        return counts;
    }

    private static DateTimeOffset ReadDate(JsonElement row, string name)
    {
        if (!row.TryGetProperty(name, out var node) || node.ValueKind != JsonValueKind.String)
        {
            return DateTimeOffset.MinValue;
        }

        return DateTimeOffset.Parse(node.GetString()!);
    }

    private DoorPublicDto ToPublic(DoorRow d, DateTimeOffset now, bool drawOpen)
    {
        string status;
        if (d.Status == 2)
        {
            status = "won";
        }
        else if (d.Status == 3 || !drawOpen)
        {
            status = d.AvailableFrom > now ? "locked" : "closed";
        }
        else if (d.AvailableFrom > now)
        {
            status = "locked";
        }
        else if (d.DrawCount >= _calendar.MaxDrawsPerPrize)
        {
            status = "closed";
        }
        else
        {
            status = "available";
        }

        var localDate = DateOnly.FromDateTime(d.Date.UtcDateTime);
        // Prefer Oslo calendar day from availablefrom when present
        try
        {
            var tz = new TimeZoneService(_calendar.TimeZone);
            localDate = tz.ToLocalDate(d.Date);
        }
        catch
        {
            /* keep UTC-based */
        }

        var label = $"{localDate.Day}{d.Slot}";
        return new DoorPublicDto(
            d.Id,
            label,
            localDate.Day,
            d.Slot,
            status,
            localDate,
            d.AvailableFrom,
            status is "available" or "won" ? d.PrizeName : null,
            status is "available" or "won" ? d.PrizeImageUrl : null);
    }

    private async Task EnsureAuthAsync(CancellationToken ct)
    {
        if (_cachedToken is not null && _tokenExpiresOn > DateTimeOffset.UtcNow.AddMinutes(2))
        {
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _cachedToken);
            return;
        }

        await _authLock.WaitAsync(ct);
        try
        {
            if (_cachedToken is not null && _tokenExpiresOn > DateTimeOffset.UtcNow.AddMinutes(2))
            {
                _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _cachedToken);
                return;
            }

            var scope = $"{_options.EnvironmentUrl!.TrimEnd('/')}/.default";
            var token = await _credential.GetTokenAsync(new TokenRequestContext(new[] { scope }), ct);
            _cachedToken = token.Token;
            _tokenExpiresOn = token.ExpiresOn;
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _cachedToken);
        }
        finally
        {
            _authLock.Release();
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
