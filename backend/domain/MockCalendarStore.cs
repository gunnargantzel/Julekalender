using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Julekalender.DrawCore;

namespace Julekalender.Domain;

/// <summary>
/// In-memory store with RowVersion + unique-key semantics for concurrent draw safety.
/// </summary>
public sealed class MockCalendarStore : ICalendarStore
{
    private readonly object _gate = new();
    private readonly CalendarOptions _options;
    private readonly TimeZoneService _tz;
    private readonly IClock _clock;

    private CalendarState _calendar = null!;
    private readonly ConcurrentDictionary<Guid, Door> _doors = new();
    private readonly ConcurrentDictionary<string, Device> _devicesByHash = new();
    private readonly ConcurrentDictionary<Guid, Device> _devicesById = new();
    private readonly ConcurrentDictionary<Guid, DrawRecord> _drawsByRequest = new();
    private readonly List<DrawRecord> _draws = new();
    private readonly ConcurrentDictionary<Guid, PrizeWin> _winsByDoor = new();
    private readonly ConcurrentDictionary<Guid, PrizeWin> _winsById = new();
    private readonly ConcurrentDictionary<string, string> _claimCodesByWin = new();
    private readonly List<AuditLogEntry> _audit = new();
    private readonly ConcurrentDictionary<(Guid DoorId, Guid DeviceId), int> _attempts = new();

    public MockCalendarStore(CalendarOptions options, IClock clock)
    {
        _options = options;
        _clock = clock;
        _tz = new TimeZoneService(options.TimeZone);
        Seed();
    }

    public void Seed()
    {
        lock (_gate)
        {
            _doors.Clear();
            _devicesByHash.Clear();
            _devicesById.Clear();
            _drawsByRequest.Clear();
            _draws.Clear();
            _winsByDoor.Clear();
            _winsById.Clear();
            _claimCodesByWin.Clear();
            _audit.Clear();
            _attempts.Clear();

            var officialStart = _options.GetStartDate();
            var today = _tz.ToLocalDate(_clock.UtcNow);
            // Before the real season: open calendar from today and seed 2 smoke doors for local testing.
            var startDate = today < officialStart ? today : officialStart;

            _calendar = new CalendarState
            {
                Id = Guid.NewGuid(),
                Name = $"Julekalender {_options.CalendarYear}",
                Year = _options.CalendarYear,
                StartDate = startDate,
                LastDrawDate = _options.GetLastDrawDate(),
                EndDate = _options.GetEndDate(),
                TimeZone = _options.TimeZone,
                MaxDrawsPerDoor = _options.MaxDrawsPerPrize,
                MaxAttemptsPerDevice = _options.MaxAttemptsPerDevicePerPrize
            };

            foreach (var door in DoorSeeder.CreateDoors(_calendar, _options, _tz))
            {
                _doors[door.Id] = door;
            }

            if (today < officialStart)
            {
                foreach (var (slot, position) in new[] { ("A", 1), ("B", 2) })
                {
                    var id = Guid.NewGuid();
                    _doors[id] = new Door
                    {
                        Id = id,
                        CalendarId = _calendar.Id,
                        Date = today,
                        Slot = slot,
                        AvailableFrom = _tz.StartOfDay(today),
                        Status = DoorStatus.Available,
                        PrizeName = $"(Test) Nå {slot}",
                        PrizeDescription = "Testpremie for lokal utvikling.",
                        WinnerPosition = position,
                        DrawCount = 0,
                        RowVersion = 0
                    };
                }
            }
        }
    }

    public Task ResetMockAsync(CancellationToken ct = default)
    {
        Seed();
        return Task.CompletedTask;
    }

    public Task<ResetTestDataResult> ResetTestDataAsync(string actor, CancellationToken ct = default)
    {
        var draws = _draws.Count;
        var wins = _winsById.Count;
        Seed();
        Audit("test.reset", "calendar", _calendar.Id.ToString(), null, "reset", actor);
        return Task.FromResult(new ResetTestDataResult(_doors.Count, draws, wins));
    }

    public Task<IReadOnlyList<WinningDto>> GetWallOfFameAsync(CancellationToken ct = default)
    {
        var list = _winsById.Values
            .Where(w => !string.IsNullOrEmpty(w.SelfieDataUrl))
            .OrderBy(w => w.WonAt)
            .Select(ToWinningDto)
            .ToList();
        return Task.FromResult<IReadOnlyList<WinningDto>>(list);
    }

    public Task<(byte[] Bytes, string ContentType)?> GetSelfieContentAsync(Guid winningId, CancellationToken ct = default)
    {
        if (!_winsById.TryGetValue(winningId, out var win) || string.IsNullOrEmpty(win.SelfieDataUrl))
        {
            return Task.FromResult<(byte[] Bytes, string ContentType)?>(null);
        }

        try
        {
            var dataUrl = win.SelfieDataUrl;
            var comma = dataUrl.IndexOf(',');
            if (comma < 0 || !dataUrl.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult<(byte[] Bytes, string ContentType)?>(null);
            }

            var meta = dataUrl[..comma];
            var payload = dataUrl[(comma + 1)..];
            var contentType = "image/jpeg";
            var semi = meta.IndexOf(';');
            if (semi > 5)
            {
                contentType = meta[5..semi];
            }

            var bytes = Convert.FromBase64String(payload);
            return Task.FromResult<(byte[] Bytes, string ContentType)?>((bytes, contentType));
        }
        catch
        {
            return Task.FromResult<(byte[] Bytes, string ContentType)?>(null);
        }
    }

    public Task<Device> RegisterOrGetDeviceAsync(string tokenHash, CancellationToken ct = default)
    {
        var now = _clock.UtcNow;
        var device = _devicesByHash.GetOrAdd(tokenHash, hash =>
        {
            var created = new Device
            {
                Id = Guid.NewGuid(),
                TokenHash = hash,
                CreatedAt = now,
                LastSeenAt = now
            };
            _devicesById[created.Id] = created;
            return created;
        });

        device.LastSeenAt = now;
        return Task.FromResult(device);
    }

    public Task TouchDeviceAsync(Guid deviceId, CancellationToken ct = default)
    {
        if (_devicesById.TryGetValue(deviceId, out var device))
        {
            device.LastSeenAt = _clock.UtcNow;
        }

        return Task.CompletedTask;
    }

    public Task<CalendarResponseDto> GetCalendarAsync(Guid? deviceId, CancellationToken ct = default)
    {
        var now = _clock.UtcNow;
        var local = _tz.ToZone(now);
        var drawOpen = _tz.IsDrawOpen(now, _calendar.StartDate, _calendar.LastDrawDate);

        var doors = _doors.Values
            .OrderBy(d => d.Date)
            .ThenBy(d => d.Slot)
            .Select(d => ToPublic(d, now, drawOpen))
            .ToList();

        return Task.FromResult(new CalendarResponseDto(
            _calendar.Year,
            _calendar.TimeZone,
            local.ToString("yyyy-MM-dd"),
            drawOpen,
            _tz.EndOfDay(_calendar.LastDrawDate),
            doors));
    }

    public Task<AvailableResponseDto> GetAvailableAsync(Guid deviceId, CancellationToken ct = default)
    {
        var now = _clock.UtcNow;
        var localDate = _tz.ToLocalDate(now).ToString("yyyy-MM-dd");
        if (_tz.IsAfterDrawSeason(now, _calendar.LastDrawDate))
        {
            return Task.FromResult(new AvailableResponseDto(
                0, 0, false, localDate, "Trekningen er stengt for i år."));
        }

        if (_tz.IsBeforeDrawSeason(now, _calendar.StartDate))
        {
            return Task.FromResult(new AvailableResponseDto(
                0, 0, false, localDate, "Det er ingen trekking i dag."));
        }

        var eligible = GetEligible(deviceId, now);
        var attempts = eligible.Sum(d => Math.Max(0, _options.MaxAttemptsPerDevicePerPrize - GetAttempts(d.Id, deviceId)));

        string message;
        if (eligible.Count > 0)
        {
            message = $"{eligible.Count} premier og {attempts} forsøk tilgjengelig.";
        }
        else
        {
            var openDoors = _doors.Values.Count(d =>
                d.Status == DoorStatus.Available
                && d.AvailableFrom <= now
                && d.DrawCount < _options.MaxDrawsPerPrize);
            message = openDoors > 0
                ? "Du har brukt alle forsøk på dagens åpne luker. Kom tilbake når nye luker åpner."
                : "Dagens premier er allerede vunnet. Kom tilbake i morgen — da åpner nye luker.";
        }

        return Task.FromResult(new AvailableResponseDto(
            eligible.Count,
            attempts,
            true,
            localDate,
            message));
    }

    public Task<DrawResponseDto> DrawAsync(Guid deviceId, Guid requestId, CancellationToken ct = default)
    {
        const int maxRetries = 8;
        for (var attempt = 0; attempt < maxRetries; attempt++)
        {
            try
            {
                return Task.FromResult(DrawOnce(deviceId, requestId));
            }
            catch (ConcurrencyConflictException) when (attempt < maxRetries - 1)
            {
                // Retry with fresh read — mirrors Dataverse RowVersion conflict handling.
            }
        }

        throw new InvalidOperationException("Kunne ikke fullføre trekning pga. samtidighetskonflikt.");
    }

    private DrawResponseDto DrawOnce(Guid deviceId, Guid requestId)
    {
        lock (_gate)
        {
            if (_drawsByRequest.TryGetValue(requestId, out var existing))
            {
                return ToDrawResponse(existing);
            }

            var now = _clock.UtcNow;
            if (_tz.IsAfterDrawSeason(now, _calendar.LastDrawDate))
            {
                return new DrawResponseDto("CLOSED", "Trekningen er stengt for i år.", null, 0);
            }

            if (_tz.IsBeforeDrawSeason(now, _calendar.StartDate) || !_tz.IsDrawOpen(now, _calendar.StartDate, _calendar.LastDrawDate))
            {
                return new DrawResponseDto("NONE", "Det er ingen trekking i dag.", null, 0);
            }

            if (!_devicesById.ContainsKey(deviceId))
            {
                throw new InvalidOperationException("Ukjent enhet.");
            }

            var eligible = GetEligible(deviceId, now);
            var candidates = eligible.Select(d => new DoorSelection.Candidate
            {
                DoorId = d.Id,
                Label = d.Label,
                DrawCount = d.DrawCount,
                MaxDraws = _options.MaxDrawsPerPrize,
                DeviceAttempts = GetAttempts(d.Id, deviceId),
                MaxAttemptsPerDevice = _options.MaxAttemptsPerDevicePerPrize,
                IsWon = d.Status == DoorStatus.Won || d.WinnerDeviceId.HasValue,
                Status = d.Status.ToString().ToLowerInvariant(),
                AvailableFrom = d.AvailableFrom,
                WinnerPosition = d.WinnerPosition,
                PrizeName = d.PrizeName,
                PrizeImageUrl = d.PrizeImageUrl
            }).ToList();

            var selected = DoorSelection.SelectDoor(candidates, n => RandomNumberGenerator.GetInt32(n));
            var plan = DrawPlanner.Plan(selected!, n => RandomNumberGenerator.GetInt32(n));

            if (plan.Outcome == DrawOutcome.NoEligibleDoors)
            {
                return new DrawResponseDto("NONE", plan.Message, null, 0);
            }

            var door = _doors[plan.DoorId];
            var expectedVersion = door.RowVersion;

            // Unique key: (door, drawNumber)
            if (_draws.Any(d => d.DoorId == door.Id && d.DrawNumber == plan.DrawNumber))
            {
                throw new ConcurrencyConflictException();
            }

            if (door.RowVersion != expectedVersion
                || door.Status != DoorStatus.Available
                || door.DrawCount + 1 != plan.DrawNumber)
            {
                throw new ConcurrencyConflictException();
            }

            door.DrawCount = plan.DrawNumber;
            door.RowVersion++;

            Guid? winningId = null;
            if (plan.Outcome == DrawOutcome.Win)
            {
                if (_winsByDoor.ContainsKey(door.Id))
                {
                    throw new ConcurrencyConflictException();
                }

                door.Status = DoorStatus.Won;
                door.WinnerDeviceId = deviceId;
                door.WonAt = now;

                var win = new PrizeWin
                {
                    Id = Guid.NewGuid(),
                    DoorId = door.Id,
                    DeviceId = deviceId,
                    WonAt = now,
                    ClaimCodeHash = "-",
                    ClaimCodePlaintext = null,
                    Status = PrizeClaimStatus.Unclaimed,
                    DoorLabel = door.Label,
                    PrizeName = door.PrizeName,
                    PrizeImageUrl = door.PrizeImageUrl
                };

                if (!_winsByDoor.TryAdd(door.Id, win))
                {
                    throw new ConcurrencyConflictException();
                }

                _winsById[win.Id] = win;
                winningId = win.Id;
            }

            var key = (door.Id, deviceId);
            _attempts.AddOrUpdate(key, 1, (_, c) => c + 1);

            var record = new DrawRecord
            {
                Id = Guid.NewGuid(),
                DoorId = door.Id,
                DeviceId = deviceId,
                DrawNumber = plan.DrawNumber,
                Result = plan.Outcome == DrawOutcome.Win ? DrawResultType.Win : DrawResultType.Lose,
                RequestId = requestId,
                CreatedAt = now,
                Message = plan.Message,
                ClaimCodePlaintext = null,
                WinningId = winningId,
                DoorLabel = door.Label,
                PrizeName = door.PrizeName,
                PrizeImageUrl = door.PrizeImageUrl,
                AttemptsRemainingForDoor = plan.AttemptsRemainingForDoor
            };

            if (!_drawsByRequest.TryAdd(requestId, record))
            {
                return ToDrawResponse(_drawsByRequest[requestId]);
            }

            _draws.Add(record);
            _audit.Add(new AuditLogEntry
            {
                Id = Guid.NewGuid(),
                Action = "draw",
                EntityName = "jul_trekning",
                EntityId = record.Id.ToString(),
                NewValue = record.Result.ToString(),
                Actor = $"device:{deviceId}",
                CreatedAt = now
            });

            return ToDrawResponse(record);
        }
    }

    public Task<IReadOnlyList<WinningDto>> GetWinningsAsync(Guid deviceId, CancellationToken ct = default)
    {
        var list = _winsById.Values
            .Where(w => w.DeviceId == deviceId)
            .OrderByDescending(w => w.WonAt)
            .Select(ToWinningDto)
            .ToList();
        return Task.FromResult<IReadOnlyList<WinningDto>>(list);
    }

    public Task<WinningDto> SaveSelfieAsync(Guid deviceId, Guid winningId, string imageDataUrl, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(imageDataUrl)
            || !imageDataUrl.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Ugyldig selfibilde.");
        }

        // Cap ~1.5 MB data URL to avoid runaway payloads in mock mode.
        if (imageDataUrl.Length > 1_500_000)
        {
            throw new InvalidOperationException("Selfien er for stor. Ta et nytt bilde.");
        }

        lock (_gate)
        {
            if (!_winsById.TryGetValue(winningId, out var win) || win.DeviceId != deviceId)
            {
                throw new InvalidOperationException("Gevinst ikke funnet for denne enheten.");
            }

            win.SelfieDataUrl = imageDataUrl;
            Audit("selfie.save", "jul_gevinst", win.Id.ToString(), null, "selfie", $"device:{deviceId}");
            return Task.FromResult(ToWinningDto(win));
        }
    }

    public Task<AdminDashboardDto> GetAdminDashboardAsync(CancellationToken ct = default)
    {
        var doors = _doors.Values.ToList();
        var winners = _winsById.Values.OrderByDescending(w => w.WonAt).Select(ToWinningDto).ToList();
        return Task.FromResult(new AdminDashboardDto(
            doors.Count,
            winners.Count,
            doors.Count(d => d.Status == DoorStatus.Available && d.DrawCount < _options.MaxDrawsPerPrize),
            _draws.Count,
            _devicesById.Count,
            winners.Count(w => w.Status == "Unclaimed"),
            doors.Count(d => d.Status != DoorStatus.Won),
            winners));
    }

    public Task<IReadOnlyList<AdminDoorDto>> GetAdminDoorsAsync(CancellationToken ct = default)
    {
        var list = _doors.Values
            .OrderBy(d => d.Date)
            .ThenBy(d => d.Slot)
            .Select(d => new AdminDoorDto(
                d.Id,
                d.Label,
                d.Date,
                d.Slot,
                d.Status.ToString(),
                d.PrizeName,
                d.PrizeDescription,
                d.PrizeImageUrl,
                d.DrawCount,
                _options.MaxDrawsPerPrize,
                d.AvailableFrom,
                d.WonAt,
                d.WinnerDeviceId.HasValue,
                _draws.Count(x => x.DoorId == d.Id)))
            .ToList();
        return Task.FromResult<IReadOnlyList<AdminDoorDto>>(list);
    }

    public Task UpsertPrizeAsync(UpsertPrizeDto dto, string actor, CancellationToken ct = default)
    {
        lock (_gate)
        {
            Door door;
            if (dto.DoorId.HasValue && _doors.TryGetValue(dto.DoorId.Value, out var existing))
            {
                door = existing;
            }
            else
            {
                throw new InvalidOperationException("Luke ikke funnet.");
            }

            var old = door.PrizeName;
            door.PrizeName = dto.PrizeName;
            door.PrizeDescription = dto.PrizeDescription ?? door.PrizeDescription;
            door.PrizeImageUrl = dto.PrizeImageUrl ?? door.PrizeImageUrl;
            door.RowVersion++;
            Audit("prize.upsert", "jul_luke", door.Id.ToString(), old, door.PrizeName, actor);
        }

        return Task.CompletedTask;
    }

    public Task PatchDoorAsync(Guid doorId, PatchDoorDto dto, string actor, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (!_doors.TryGetValue(doorId, out var door))
            {
                throw new InvalidOperationException("Luke ikke funnet.");
            }

            var old = door.Status.ToString();
            if (!string.IsNullOrWhiteSpace(dto.Status)
                && Enum.TryParse<DoorStatus>(dto.Status, true, out var status))
            {
                door.Status = status;
            }

            if (!string.IsNullOrWhiteSpace(dto.PrizeName))
            {
                door.PrizeName = dto.PrizeName;
            }

            if (dto.PrizeDescription != null)
            {
                door.PrizeDescription = dto.PrizeDescription;
            }

            if (dto.PrizeImageUrl != null)
            {
                door.PrizeImageUrl = dto.PrizeImageUrl;
            }

            door.RowVersion++;
            Audit("door.patch", "jul_luke", door.Id.ToString(), old, door.Status.ToString(), actor);
        }

        return Task.CompletedTask;
    }

    public Task ClaimWinnerAsync(Guid winId, string actor, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (!_winsById.TryGetValue(winId, out var win))
            {
                throw new InvalidOperationException("Gevinst ikke funnet.");
            }

            win.Status = PrizeClaimStatus.Claimed;
            win.ClaimedAt = _clock.UtcNow;
            Audit("winner.claim", "jul_gevinst", win.Id.ToString(), "Unclaimed", "Claimed", actor);
        }

        return Task.CompletedTask;
    }

    public Task<WinningDto?> FindWinnerByClaimCodeAsync(string claimCode, CancellationToken ct = default)
    {
        var hash = TokenService.HashClaimCode(claimCode);
        var win = _winsById.Values.FirstOrDefault(w => w.ClaimCodeHash == hash);
        return Task.FromResult(win is null ? null : ToWinningDto(win));
    }

    public Task<string> ExportStatsCsvAsync(CancellationToken ct = default)
    {
        var sb = new StringBuilder();
        sb.AppendLine("door,date,slot,status,prize,drawCount,wonAt");
        foreach (var d in _doors.Values.OrderBy(x => x.Date).ThenBy(x => x.Slot))
        {
            sb.AppendLine($"{d.Label},{d.Date:yyyy-MM-dd},{d.Slot},{d.Status},{Escape(d.PrizeName)},{d.DrawCount},{d.WonAt:o}");
        }

        return Task.FromResult(sb.ToString());
    }

    public Task<int> FinalDistributeAsync(string actor, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var now = _clock.UtcNow;
            if (!_tz.IsAfterDrawSeason(now, _calendar.LastDrawDate))
            {
                throw new InvalidOperationException("Sluttfordeling kan først kjøres etter at trekningen er stengt.");
            }

            var count = 0;
            foreach (var door in _doors.Values.Where(d => d.Status == DoorStatus.Available))
            {
                door.Status = DoorStatus.Closed;
                door.RowVersion++;
                count++;
                Audit("final.distribute", "jul_luke", door.Id.ToString(), "Available", "Closed", actor);
            }

            return Task.FromResult(count);
        }
    }

    private List<Door> GetEligible(Guid deviceId, DateTimeOffset now) =>
        _doors.Values
            .Where(d =>
                d.Status == DoorStatus.Available
                && !d.WinnerDeviceId.HasValue
                && d.AvailableFrom <= now
                && d.DrawCount < _options.MaxDrawsPerPrize
                && GetAttempts(d.Id, deviceId) < _options.MaxAttemptsPerDevicePerPrize)
            .ToList();

    private int GetAttempts(Guid doorId, Guid deviceId) =>
        _attempts.TryGetValue((doorId, deviceId), out var c) ? c : 0;

    private DoorPublicDto ToPublic(Door d, DateTimeOffset now, bool drawOpen)
    {
        string status;
        if (d.Status == DoorStatus.Won || d.WinnerDeviceId.HasValue)
        {
            status = "won";
        }
        else if (d.Status == DoorStatus.Closed || !drawOpen)
        {
            status = d.AvailableFrom > now ? "locked" : "closed";
        }
        else if (d.AvailableFrom > now)
        {
            status = "locked";
        }
        else if (d.DrawCount >= _options.MaxDrawsPerPrize)
        {
            status = "closed";
        }
        else
        {
            status = "available";
        }

        var revealPrize = status is "won" or "available";
        return new DoorPublicDto(
            d.Id,
            d.Label,
            d.Date.Day,
            d.Slot,
            status,
            d.Date,
            d.AvailableFrom,
            revealPrize ? d.PrizeName : null,
            revealPrize ? d.PrizeImageUrl : null);
    }

    private static DrawResponseDto ToDrawResponse(DrawRecord record) =>
        record.Result == DrawResultType.Win
            ? new DrawResponseDto(
                "WIN",
                record.Message,
                record.DoorLabel,
                record.AttemptsRemainingForDoor,
                new PrizeDto(record.PrizeName ?? "Premie", record.PrizeImageUrl),
                record.ClaimCodePlaintext,
                record.WinningId,
                RequiresSelfie: true)
            : new DrawResponseDto(
                "LOSE",
                record.Message,
                record.DoorLabel,
                record.AttemptsRemainingForDoor);

    private WinningDto ToWinningDto(PrizeWin w) =>
        new(
            w.Id,
            w.DoorLabel,
            w.PrizeName,
            w.PrizeImageUrl,
            w.ClaimCodePlaintext ?? "",
            w.Status.ToString(),
            w.WonAt,
            w.ClaimedAt,
            w.SelfieDataUrl,
            !string.IsNullOrEmpty(w.SelfieDataUrl));

    private void Audit(string action, string entity, string id, string? oldValue, string? newValue, string actor)
    {
        _audit.Add(new AuditLogEntry
        {
            Id = Guid.NewGuid(),
            Action = action,
            EntityName = entity,
            EntityId = id,
            OldValue = oldValue,
            NewValue = newValue,
            Actor = actor,
            CreatedAt = _clock.UtcNow
        });
    }

    private static string Escape(string value) =>
        "\"" + value.Replace("\"", "\"\"") + "\"";

    /// <summary>Exposes winner positions only for tests — never via API.</summary>
    public IReadOnlyDictionary<Guid, int> GetWinnerPositionsForTests() =>
        _doors.ToDictionary(kv => kv.Key, kv => kv.Value.WinnerPosition);

    public IReadOnlyList<Door> GetDoorsForTests() => _doors.Values.ToList();
}

public sealed class ConcurrencyConflictException : Exception
{
    public ConcurrencyConflictException() : base("Row version conflict")
    {
    }
}
