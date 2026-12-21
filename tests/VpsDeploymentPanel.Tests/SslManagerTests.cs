using VpsDeploymentPanel.Web.Models;
using VpsDeploymentPanel.Web.ViewModels;

namespace VpsDeploymentPanel.Tests;

public sealed class SslManagerTests
{
    [Theory]
    [InlineData(false, false, null, "Disabled")]
    [InlineData(true, true, null, "External")]
    [InlineData(true, false, null, "Pending SSL")]
    [InlineData(true, false, "Pending DNS", "Pending DNS")]
    [InlineData(true, false, "Active", "Active")]
    public void ShowsTheDomainCertificateState(bool enabled, bool external, string? storedStatus, string expected)
    {
        var domain = new ProjectDomain { HostName = "example.com", SslEnabled = enabled };
        var certificate = storedStatus is null ? null : new SslCertificateRecord { Status = storedStatus, ProjectDomainId = domain.Id };
        Assert.Equal(expected, new SslManagerRow(domain, "Project", external, certificate).Status);
    }

    [Fact]
    public void ExpiredCertificateTakesPrecedenceOverLastStoredActiveState()
    {
        var domain = new ProjectDomain { HostName = "example.com", SslEnabled = true };
        var certificate = new SslCertificateRecord { Status = "Active", ExpiresAt = DateTimeOffset.UtcNow.AddDays(-1) };
        Assert.Equal("Expired", new SslManagerRow(domain, "Project", false, certificate).Status);
    }
}
