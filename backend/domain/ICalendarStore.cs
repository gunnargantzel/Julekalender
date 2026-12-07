namespace Julekalender.Domain;

public interface ICalendarStore
{
    Task<Device> RegisterOrGetDeviceAsync(string tokenHash, CancellationToken ct = default);
    Task TouchDeviceAsync(Guid deviceId, CancellationToken ct = default);
    Task<CalendarResponseDto> GetCalendarAsync(Guid? deviceId, CancellationToken ct = default);
    Task<AvailableResponseDto> GetAvailableAsync(Guid deviceId, CancellationToken ct = default);
    Task<DrawResponseDto> DrawAsync(Guid deviceId, Guid requestId, CancellationToken ct = default);
    Task<IReadOnlyList<WinningDto>> GetWinningsAsync(Guid deviceId, CancellationToken ct = default);
    Task<WinningDto> SaveSelfieAsync(Guid deviceId, Guid winningId, string imageDataUrl, CancellationToken ct = default);
    Task<AdminDashboardDto> GetAdminDashboardAsync(CancellationToken ct = default);
    Task<IReadOnlyList<AdminDoorDto>> GetAdminDoorsAsync(CancellationToken ct = default);
    Task UpsertPrizeAsync(UpsertPrizeDto dto, string actor, CancellationToken ct = default);
    Task PatchDoorAsync(Guid doorId, PatchDoorDto dto, string actor, CancellationToken ct = default);
    Task ClaimWinnerAsync(Guid winId, string actor, CancellationToken ct = default);
    Task<WinningDto?> FindWinnerByClaimCodeAsync(string claimCode, CancellationToken ct = default);
    Task<string> ExportStatsCsvAsync(CancellationToken ct = default);
    Task<int> FinalDistributeAsync(string actor, CancellationToken ct = default);
    Task ResetMockAsync(CancellationToken ct = default);
    Task<ResetTestDataResult> ResetTestDataAsync(string actor, CancellationToken ct = default);
    Task<IReadOnlyList<WinningDto>> GetWallOfFameAsync(CancellationToken ct = default);
    Task<(byte[] Bytes, string ContentType)?> GetSelfieContentAsync(Guid winningId, CancellationToken ct = default);
}
