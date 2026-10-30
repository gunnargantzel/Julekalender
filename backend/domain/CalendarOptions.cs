namespace Julekalender.Domain;

public sealed class CalendarOptions
{
    public const string SectionName = "Calendar";

    public int CalendarYear { get; set; } = 2026;
    public string CalendarStart { get; set; } = "2026-12-01";
    public string LastDrawDate { get; set; } = "2026-12-22";
    public string CalendarEnd { get; set; } = "2026-12-24";
    public int PrizesPerDay { get; set; } = 2;
    public int MaxDrawsPerPrize { get; set; } = 30;
    public int MaxAttemptsPerDevicePerPrize { get; set; } = 2;
    public bool CarryOverUnclaimedPrizes { get; set; } = true;
    public bool ReleaseRemainingPrizesOnLastDay { get; set; } = true;
    public string TimeZone { get; set; } = "Europe/Oslo";
    public bool EnableAnimations { get; set; } = true;
    public bool EnableSound { get; set; } = true;
    public string Mode { get; set; } = "Mock";
    public bool AllowMock { get; set; } = true;

    public DateOnly GetStartDate() => DateOnly.Parse(CalendarStart);
    public DateOnly GetLastDrawDate() => DateOnly.Parse(LastDrawDate);
    public DateOnly GetEndDate() => DateOnly.Parse(CalendarEnd);
}
