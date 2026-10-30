namespace Julekalender.Dataverse;

public sealed class DataverseOptions
{
    public const string SectionName = "Dataverse";

    public string? EnvironmentUrl { get; set; }
    public string AuthMode { get; set; } = "ManagedIdentity"; // ManagedIdentity | Certificate
    public string? TenantId { get; set; }
    public string? ClientId { get; set; }
    public string? CertificateThumbprint { get; set; }
}
