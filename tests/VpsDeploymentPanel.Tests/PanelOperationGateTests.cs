using System.Reflection;
using VpsDeploymentPanel.Web.Controllers;
using VpsDeploymentPanel.Web.Services;

namespace VpsDeploymentPanel.Tests;

public sealed class PanelOperationGateTests
{
    [Fact]
    public void DockerBuildArgumentSaveUsesTheConfigurationWriteGate()
    {
        var action = typeof(ProjectSettingsController).GetMethod(nameof(ProjectSettingsController.SaveDockerBuildArguments));
        Assert.NotNull(action);
        Assert.NotNull(action.GetCustomAttribute<ConfigurationWriteAttribute>());
    }

    [Fact]
    public async Task ConfigurationCanSaveWhileAnotherRequestWaitsForBackgroundWork()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var gate = new PanelOperationGate();
        var background = await gate.EnterAsync(deadline.Token);
        var ordinary = gate.EnterAdministratorAsync(configurationOnly: false, deadline.Token);

        using (await gate.EnterAdministratorAsync(configurationOnly: true, deadline.Token))
            Assert.False(ordinary.IsCompleted);

        background.Dispose();
        Task<IDisposable> settings;
        using (await ordinary)
        {
            settings = gate.EnterAdministratorAsync(configurationOnly: true, deadline.Token);
            Assert.False(settings.IsCompleted);
        }
        using var configuration = await settings;
    }

    [Fact]
    public async Task CancelingAnAdministratorRequestReleasesItsBackgroundLock()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        var gate = new PanelOperationGate();
        using var settings = await gate.EnterAdministratorAsync(configurationOnly: true, deadline.Token);
        var ordinary = gate.EnterAdministratorAsync(configurationOnly: false, canceled.Token);

        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ordinary);
        using var background = await gate.EnterAsync(deadline.Token);
    }
}
