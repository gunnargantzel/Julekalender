using System.Security.Cryptography;

namespace Julekalender.Domain;

public static class DoorSeeder
{
    public static IReadOnlyList<Door> CreateDoors(CalendarState calendar, CalendarOptions options, TimeZoneService tz)
    {
        var doors = new List<Door>();
        var slots = options.PrizesPerDay <= 1
            ? new[] { "A" }
            : Enumerable.Range(0, options.PrizesPerDay)
                .Select(i => ((char)('A' + i)).ToString())
                .ToArray();

        var earlyReleaseDate = options.GetLastDrawDate();

        for (var day = options.GetStartDate(); day <= options.GetEndDate(); day = day.AddDays(1))
        {
            var availableFromDate = day > earlyReleaseDate ? earlyReleaseDate : day;
            foreach (var slot in slots)
            {
                doors.Add(new Door
                {
                    Id = Guid.NewGuid(),
                    CalendarId = calendar.Id,
                    Date = day,
                    Slot = slot,
                    AvailableFrom = tz.StartOfDay(availableFromDate),
                    Status = DoorStatus.Available,
                    PrizeName = $"Julepremie {day.Day}{slot}",
                    PrizeDescription = "En hyggelig juleoverraskelse fra arbeidsplassen.",
                    WinnerPosition = RandomNumberGenerator.GetInt32(1, options.MaxDrawsPerPrize + 1),
                    DrawCount = 0,
                    RowVersion = 0
                });
            }
        }

        return doors;
    }
}
