namespace Julekalender.Domain;

public sealed record DrawRequestDto(Guid RequestId);

public sealed record PrizeDto(string Name, string? ImageUrl = null, string? Description = null);

public sealed record DrawResponseDto(
    string Result,
    string Message,
    string? Door = null,
    int? AttemptsRemainingForDoor = null,
    PrizeDto? Prize = null,
    string? ClaimCode = null,
    Guid? WinningId = null,
    bool RequiresSelfie = false);

public sealed record SaveSelfieDto(string ImageDataUrl);

public sealed record DoorPublicDto(
    Guid Id,
    string Label,
    int Day,
    string Slot,
    string Status,
    DateOnly Date,
    DateTimeOffset AvailableFrom,
    string? PrizeName,
    string? PrizeImageUrl);

public sealed record CalendarResponseDto(
    int Year,
    string TimeZone,
    string LocalDate,
    bool DrawOpen,
    DateTimeOffset LastDrawClosesAt,
    IReadOnlyList<DoorPublicDto> Doors);

public sealed record AvailableResponseDto(
    int AvailableDoors,
    int AttemptsRemaining,
    bool DrawOpen,
    string LocalDate,
    string Message);

public sealed record WinningDto(
    Guid Id,
    string Door,
    string PrizeName,
    string? PrizeImageUrl,
    string ClaimCode,
    string Status,
    DateTimeOffset WonAt,
    DateTimeOffset? ClaimedAt,
    string? SelfieDataUrl = null,
    bool HasSelfie = false);

public sealed record AdminDashboardDto(
    int TotalPrizes,
    int AwardedPrizes,
    int AvailablePrizes,
    int TotalDraws,
    int UniqueDevices,
    int UnclaimedWins,
    int UnwonPrizes,
    IReadOnlyList<WinningDto> Winners);

public sealed record AdminDoorDto(
    Guid Id,
    string Label,
    DateOnly Date,
    string Slot,
    string Status,
    string PrizeName,
    string PrizeDescription,
    string? PrizeImageUrl,
    int DrawCount,
    int MaxDraws,
    DateTimeOffset AvailableFrom,
    DateTimeOffset? WonAt,
    bool HasWinner,
    int DrawsForDoor);

public sealed record UpsertPrizeDto(
    Guid? DoorId,
    string PrizeName,
    string? PrizeDescription,
    string? PrizeImageUrl);

public sealed record PatchDoorDto(string? Status, string? PrizeName, string? PrizeDescription, string? PrizeImageUrl);

public sealed record ResetTestDataResult(int DoorsReset, int DrawsDeleted, int WinsDeleted);
