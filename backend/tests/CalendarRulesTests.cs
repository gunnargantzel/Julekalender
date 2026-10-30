using Julekalender.Domain;

namespace Julekalender.Tests;

public class CalendarRulesTests
{
    private static (MockCalendarStore Store, MutableClock Clock, CalendarOptions Options) Create(
        string? nowLocal = "2026-12-07T10:00:00+01:00")
    {
        var options = new CalendarOptions();
        var clock = new MutableClock
        {
            UtcNow = DateTimeOffset.Parse(nowLocal ?? "2026-12-07T10:00:00+01:00").ToUniversalTime()
        };
        var store = new MockCalendarStore(options, clock);
        return (store, clock, options);
    }

    private static async Task<(Guid DeviceId, string Token)> RegisterAsync(MockCalendarStore store)
    {
        var token = TokenService.CreateDeviceToken();
        var device = await store.RegisterOrGetDeviceAsync(TokenService.HashToken(token));
        return (device.Id, token);
    }

    [Fact]
    public async Task Door_can_be_won_only_once()
    {
        var (store, _, options) = Create("2026-12-01T12:00:00+01:00");
        var positions = store.GetWinnerPositionsForTests();
        var door = store.GetDoorsForTests().OrderBy(d => d.Date).ThenBy(d => d.Slot).First();
        Assert.Equal(positions[door.Id], door.WinnerPosition);

        // Force win on first draw by resetting store with known position via many draws
        var wins = 0;
        for (var i = 0; i < options.MaxDrawsPerPrize * 2; i++)
        {
            var (deviceId, _) = await RegisterAsync(store);
            var result = await store.DrawAsync(deviceId, Guid.NewGuid());
            if (result.Result == "WIN" && result.Door == door.Label)
            {
                wins++;
            }
        }

        Assert.Equal(1, store.GetDoorsForTests().Count(d => d.Id == door.Id && d.Status == DoorStatus.Won));
        Assert.True(wins <= 1);
    }

    [Fact]
    public async Task Max_30_draws_per_door()
    {
        var (store, _, options) = Create("2026-12-01T12:00:00+01:00");
        var door = store.GetDoorsForTests().First(d => d.Date.Day == 1 && d.Slot == "A");

        // Exhaust by using many devices (3 attempts each)
        for (var i = 0; i < 40; i++)
        {
            var (deviceId, _) = await RegisterAsync(store);
            for (var a = 0; a < 2; a++)
            {
                await store.DrawAsync(deviceId, Guid.NewGuid());
            }
        }

        var updated = store.GetDoorsForTests().First(d => d.Id == door.Id);
        Assert.True(updated.DrawCount <= options.MaxDrawsPerPrize);
    }

    [Fact]
    public async Task Max_two_attempts_per_device_per_door()
    {
        var (store, _, _) = Create("2026-12-01T10:00:00+01:00");
        var (deviceId, _) = await RegisterAsync(store);

        // Draw until no attempts: each draw picks among eligible; after 2 per door device can't use that door.
        for (var i = 0; i < 20; i++)
        {
            var r = await store.DrawAsync(deviceId, Guid.NewGuid());
            if (r.Result is "NONE" or "CLOSED")
            {
                break;
            }
        }

        var available = await store.GetAvailableAsync(deviceId);
        Assert.Equal(0, available.AttemptsRemaining);
    }

    [Fact]
    public async Task Weekend_doors_carry_over_to_monday()
    {
        var (store, _, _) = Create("2026-12-07T10:00:00+01:00"); // Monday after 5-6 weekend
        var (deviceId, _) = await RegisterAsync(store);
        var available = await store.GetAvailableAsync(deviceId);

        // Dec 1-7 = 14 doors if none won; 2 attempts per door
        Assert.Equal(14, available.AvailableDoors);
        Assert.Equal(14 * 2, available.AttemptsRemaining);
    }

    [Fact]
    public async Task Dec_23_and_24_open_on_Dec_22()
    {
        var (store, _, _) = Create("2026-12-22T08:00:00+01:00");
        var doors = store.GetDoorsForTests();
        var late = doors.Where(d => d.Date.Day is 23 or 24).ToList();
        Assert.All(late, d => Assert.True(d.AvailableFrom <= DateTimeOffset.Parse("2026-12-22T00:00:00+01:00")));

        var (deviceId, _) = await RegisterAsync(store);
        var available = await store.GetAvailableAsync(deviceId);
        Assert.Equal(48, available.AvailableDoors);
    }

    [Fact]
    public async Task Draws_close_after_Dec_22()
    {
        var (store, clock, _) = Create("2026-12-22T23:59:59+01:00");
        var (deviceId, _) = await RegisterAsync(store);
        var open = await store.DrawAsync(deviceId, Guid.NewGuid());
        Assert.NotEqual("CLOSED", open.Result);

        clock.UtcNow = DateTimeOffset.Parse("2026-12-23T00:00:00+01:00").ToUniversalTime();
        var closed = await store.DrawAsync(deviceId, Guid.NewGuid());
        Assert.Equal("CLOSED", closed.Result);
    }

    [Fact]
    public async Task Same_requestId_is_idempotent()
    {
        var (store, _, _) = Create("2026-12-01T12:00:00+01:00");
        var (deviceId, _) = await RegisterAsync(store);
        var requestId = Guid.NewGuid();
        var first = await store.DrawAsync(deviceId, requestId);
        var second = await store.DrawAsync(deviceId, requestId);
        Assert.Equal(first.Result, second.Result);
        Assert.Equal(first.Door, second.Door);
        Assert.Equal(first.Message, second.Message);
        Assert.Equal(first.ClaimCode, second.ClaimCode);
    }

    [Fact]
    public async Task Concurrent_draws_cannot_create_double_winners()
    {
        var (store, _, _) = Create("2026-12-01T12:00:00+01:00");
        var tasks = new List<Task<DrawResponseDto>>();
        for (var i = 0; i < 100; i++)
        {
            tasks.Add(Task.Run(async () =>
            {
                var (deviceId, _) = await RegisterAsync(store);
                return await store.DrawAsync(deviceId, Guid.NewGuid());
            }));
        }

        var results = await Task.WhenAll(tasks);
        var winsByDoor = results.Where(r => r.Result == "WIN").GroupBy(r => r.Door);
        Assert.All(winsByDoor, g => Assert.Equal(1, g.Count()));

        var wonDoors = store.GetDoorsForTests().Where(d => d.Status == DoorStatus.Won);
        Assert.All(wonDoors, d => Assert.NotNull(d.WinnerDeviceId));
    }

    [Fact]
    public async Task Winner_position_never_returned_in_public_calendar()
    {
        var (store, _, _) = Create();
        var calendar = await store.GetCalendarAsync(null);
        var json = System.Text.Json.JsonSerializer.Serialize(calendar);
        Assert.DoesNotContain("WinnerPosition", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("winnerPosition", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Seeder_creates_48_doors()
    {
        var (store, _, _) = Create();
        Assert.Equal(48, store.GetDoorsForTests().Count);
    }
}
