using VpsDeploymentPanel.Web.Models;
using VpsDeploymentPanel.Web.Services;

namespace VpsDeploymentPanel.Tests;

public sealed class ProjectDomainRulesTests
{
    [Theory]
    [InlineData(" Example.COM. ", "example.com")]
    [InlineData("www.Loan.Example.com", "www.loan.example.com")]
    [InlineData("*.Example.COM", "*.example.com")]
    [InlineData("bücher.example.com", "xn--bcher-kva.example.com")]
    public void NormalizesRootSubdomainWildcardAndInternationalNames(string input, string expected) =>
        Assert.Equal(expected, ProjectDomainRules.Normalize(input));

    [Theory]
    [InlineData("example.com; return 200")]
    [InlineData("https://example.com")]
    [InlineData("example.com:80")]
    [InlineData("127.0.0.1")]
    [InlineData("a.*.example.com")]
    [InlineData("example.com*")]
    [InlineData("a..example.com")]
    public void RejectsInvalidDomainAndConfigurationSyntax(string input) =>
        Assert.Null(ProjectDomainRules.Normalize(input));

    [Theory]
    [InlineData("example.com", "EXAMPLE.com", true)]
    [InlineData("*.example.com", "www.example.com", true)]
    [InlineData("*.example.com", "*.staging.example.com", true)]
    [InlineData("*.example.com", "example.com", false)]
    [InlineData("*.example.com", "notexample.com", false)]
    public void DomainReservationIsSymmetric(string first, string second, bool overlaps)
    {
        Assert.Equal(overlaps, ProjectDomainRules.Overlaps(first, second));
        Assert.Equal(overlaps, ProjectDomainRules.Overlaps(second, first));
    }

    [Theory]
    [InlineData("www.example.com", true)]
    [InlineData("staging.www.example.com", false)]
    [InlineData("example.com", false)]
    public void WildcardVerificationAcceptsOnlyOneAdditionalLabel(string host, bool matches) =>
        Assert.Equal(matches, ProjectDomainRules.MatchesWildcard("*.example.com", host));

    [Fact]
    public void DisabledSslDoesNotSendAnHttpsRedirectToTheHelper()
    {
        var domain = new ProjectDomain { HostName = "example.com", SslEnabled = false, RedirectHttpToHttps = true };
        Assert.False(ProjectDomainRules.ToRequest(domain).RedirectHttpToHttps);
    }
}
