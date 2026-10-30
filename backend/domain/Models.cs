namespace Julekalender.Domain;

public enum DoorStatus
{
    Available,
    Won,
    Closed
}

public enum DrawResultType
{
    Lose,
    Win
}

public enum PrizeClaimStatus
{
    Unclaimed,
    Claimed,
    FinalDistributed
}

public sealed class Door
{
    public Guid Id { get; set; }
    public Guid CalendarId { get; set; }
    public DateOnly Date { get; set; }
    public string Slot { get; set; } = "A";
    public DateTimeOffset AvailableFrom { get; set; }
    public DoorStatus Status { get; set; } = DoorStatus.Available;
    public string PrizeName { get; set; } = "Juleoverraskelse";
    public string PrizeDescription { get; set; } = "";
    public string? PrizeImageUrl { get; set; }
    public int WinnerPosition { get; set; }
    public int DrawCount { get; set; }
    public Guid? WinnerDeviceId { get; set; }
    public DateTimeOffset? WonAt { get; set; }
    public long RowVersion { get; set; }
    public string Label => $"{Date.Day}{Slot}";
}

public sealed class Device
{
    public Guid Id { get; set; }
    public string TokenHash { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
}

public sealed class DrawRecord
{
    public Guid Id { get; set; }
    public Guid DoorId { get; set; }
    public Guid DeviceId { get; set; }
    public int DrawNumber { get; set; }
    public DrawResultType Result { get; set; }
    public Guid RequestId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string Message { get; set; } = "";
    public string? ClaimCodePlaintext { get; set; }
    public Guid? WinningId { get; set; }
    public string DoorLabel { get; set; } = "";
    public string? PrizeName { get; set; }
    public string? PrizeImageUrl { get; set; }
    public int AttemptsRemainingForDoor { get; set; }
}

public sealed class PrizeWin
{
    public Guid Id { get; set; }
    public Guid DoorId { get; set; }
    public Guid DeviceId { get; set; }
    public DateTimeOffset WonAt { get; set; }
    public string ClaimCodeHash { get; set; } = "";
    public string? ClaimCodePlaintext { get; set; }
    public DateTimeOffset? ClaimedAt { get; set; }
    public PrizeClaimStatus Status { get; set; } = PrizeClaimStatus.Unclaimed;
    public string DoorLabel { get; set; } = "";
    public string PrizeName { get; set; } = "";
    public string? PrizeImageUrl { get; set; }
    /// <summary>JPEG/PNG data URL from winner selfie (mock/local). Production can store blob URL.</summary>
    public string? SelfieDataUrl { get; set; }
}

public sealed class AuditLogEntry
{
    public Guid Id { get; set; }
    public string Action { get; set; } = "";
    public string EntityName { get; set; } = "";
    public string EntityId { get; set; } = "";
    public string? OldValue { get; set; }
    public string? NewValue { get; set; }
    public string Actor { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class CalendarState
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "Julekalender";
    public int Year { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly LastDrawDate { get; set; }
    public DateOnly EndDate { get; set; }
    public string Status { get; set; } = "active";
    public string TimeZone { get; set; } = "Europe/Oslo";
    public int MaxDrawsPerDoor { get; set; } = 30;
    public int MaxAttemptsPerDevice { get; set; } = 2;
}
