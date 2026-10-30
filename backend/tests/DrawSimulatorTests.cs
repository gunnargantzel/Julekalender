using System.Collections.Concurrent;
using Julekalender.Domain;
using Julekalender.DrawCore;

namespace Julekalender.Tests;

public class DrawSimulatorTests
{
    [Fact]
    public void Winner_positions_are_uniform_across_seeding()
    {
        var counts = new int[31];
        for (var i = 0; i < 3000; i++)
        {
            var options = new CalendarOptions();
            var clock = new MutableClock { UtcNow = DateTimeOffset.Parse("2026-12-01T12:00:00+01:00").ToUniversalTime() };
            var store = new MockCalendarStore(options, clock);
            foreach (var pos in store.GetWinnerPositionsForTests().Values)
            {
                counts[pos]++;
            }
        }

        // 3000 seeds * 48 doors = 144000 positions
        var total = counts.Skip(1).Sum();
        Assert.Equal(3000 * 48, total);
        for (var p = 1; p <= 30; p++)
        {
            var expected = total / 30.0;
            var ratio = counts[p] / expected;
            Assert.InRange(ratio, 0.9, 1.1);
        }
    }

    [Fact]
    public async Task Thousands_of_draws_win_exactly_at_winner_position()
    {
        var options = new CalendarOptions();
        var clock = new MutableClock { UtcNow = DateTimeOffset.Parse("2026-12-22T12:00:00+01:00").ToUniversalTime() };
        var store = new MockCalendarStore(options, clock);
        var positions = store.GetWinnerPositionsForTests();

        var winDrawNumbers = new ConcurrentDictionary<Guid, int>();

        for (var i = 0; i < 5000; i++)
        {
            var token = TokenService.CreateDeviceToken();
            var device = await store.RegisterOrGetDeviceAsync(TokenService.HashToken(token));
            var result = await store.DrawAsync(device.Id, Guid.NewGuid());
            if (result.Result == "WIN")
            {
                var door = store.GetDoorsForTests().First(d => d.Label == result.Door);
                winDrawNumbers[door.Id] = door.DrawCount;
            }

            if (result.Result is "NONE" or "CLOSED")
            {
                break;
            }
        }

        foreach (var kv in winDrawNumbers)
        {
            Assert.Equal(positions[kv.Key], kv.Value);
        }
    }

    [Fact]
    public void DoorSelection_prefers_lowest_draw_ratio()
    {
        var doors = new List<DoorSelection.Candidate>
        {
            new() { DoorId = Guid.NewGuid(), Label = "1A", DrawCount = 10, MaxDraws = 30, DeviceAttempts = 0, MaxAttemptsPerDevice = 2, Status = "available", AvailableFrom = DateTimeOffset.MinValue },
            new() { DoorId = Guid.NewGuid(), Label = "1B", DrawCount = 0, MaxDraws = 30, DeviceAttempts = 0, MaxAttemptsPerDevice = 2, Status = "available", AvailableFrom = DateTimeOffset.MinValue },
        };

        var selected = DoorSelection.SelectDoor(doors, _ => 0);
        Assert.Equal("1B", selected!.Label);
    }
}
