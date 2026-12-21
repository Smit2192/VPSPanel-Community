using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using VpsDeploymentPanel.Web.Services;

namespace VpsDeploymentPanel.Tests;

public sealed class ProjectCleanupTests
{
    [Fact]
    public async Task MissingHelperProducesActionableErrorWithoutExposingRequestCredentials()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Provisioning:HelperPath"] = Path.Combine(Path.GetTempPath(), "missing-panel-helper-" + Guid.NewGuid().ToString("N"))
        }).Build();
        var helper = new ProcessProvisioningHelperClient(configuration, NullLogger<ProcessProvisioningHelperClient>.Instance);
        var request = new ProjectDeletionRequest(Guid.NewGuid(), Guid.NewGuid(), "cleanup-test", "cleanup.example.test", "private-test-username");
        var error = await Assert.ThrowsAsync<HelperInvocationException>(() => helper.DeleteProjectAsync(request, default));
        Assert.DoesNotContain(request.FtpUsername, error.Message);
        if (OperatingSystem.IsLinux()) Assert.Contains("Install the restricted VPS helper", error.Message);
        else Assert.Contains("Linux", error.Message);
    }
}
