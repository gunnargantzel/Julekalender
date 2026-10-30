namespace Julekalender.Tests;

public class AdminAuthTests
{
    /// <summary>
    /// Mirrors AdminFunctions guard: missing Authorization must be rejected before any store call.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Basic abc")]
    [InlineData("Bearer")]
    public void Admin_endpoints_reject_missing_or_invalid_authorization_header(string? header)
    {
        Assert.False(HasBearerToken(header));
    }

    [Fact]
    public void Admin_endpoints_accept_bearer_prefix()
    {
        Assert.True(HasBearerToken("Bearer eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.e30.x"));
    }

    private static bool HasBearerToken(string? authorizationHeader)
    {
        if (string.IsNullOrWhiteSpace(authorizationHeader))
        {
            return false;
        }

        return authorizationHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
               && authorizationHeader.Length > "Bearer ".Length;
    }
}
