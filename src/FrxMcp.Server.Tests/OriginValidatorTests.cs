using FrxMcp.Server.Services;

namespace FrxMcp.Server.Tests;

public class OriginValidatorTests
{
    [Theory]
    // No Origin at all: every non-browser MCP client. Must keep working.
    [InlineData(null)]
    [InlineData("")]
    [InlineData("http://localhost:3001")]
    [InlineData("http://127.0.0.1:3001")]
    [InlineData("http://[::1]:3001")]
    [InlineData("https://localhost")]
    [InlineData("http://127.0.0.1:3001/")]
    public void IsAllowed_AcceptsLoopbackAndMissingOrigin(string? origin)
    {
        Assert.True(new OriginValidator([]).IsAllowed(origin));
    }

    [Theory]
    [InlineData("https://evil.example.com")]
    [InlineData("http://attacker.test:3001")]
    // A sandboxed iframe or file:// page sends the literal string "null".
    [InlineData("null")]
    // Hostnames that merely *contain* a loopback name must not pass.
    [InlineData("http://localhost.evil.example.com")]
    [InlineData("http://127.0.0.1.evil.example.com")]
    public void IsAllowed_RejectsRemoteOrigins(string origin)
    {
        Assert.False(new OriginValidator([]).IsAllowed(origin));
    }

    [Fact]
    public void IsAllowed_AcceptsExplicitlyConfiguredOrigin()
    {
        var validator = new OriginValidator(["https://reports.contoso.internal"]);

        Assert.True(validator.IsAllowed("https://reports.contoso.internal"));
        Assert.True(validator.IsAllowed("https://reports.contoso.internal/"));
        Assert.False(validator.IsAllowed("https://reports.contoso.example"));
    }
}
