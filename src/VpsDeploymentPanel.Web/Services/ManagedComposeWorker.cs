using System.Text;
using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Data;

namespace VpsDeploymentPanel.Web.Services;

public sealed class ManagedComposeWorker(IServiceScopeFactory scopeFactory, PanelOperationGate gate, ILogger<ManagedComposeWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var jobs = await scope.ServiceProvider.GetRequiredService<ManagedComposeSettings>()
                    .List<ManagedComposeJob>(ManagedComposeSettings.PendingKind, stoppingToken);
                foreach (var job in jobs)
                    await Process(job.ProfileId, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Compose deployment queue cycle failed."); }
        }
    }

    private async Task Process(Guid id, CancellationToken ct)
    {
        using var operation = await gate.EnterAsync(ct);
        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var settings = services.GetRequiredService<ProjectDeploymentSettings>();
        var db = services.GetRequiredService<ApplicationDbContext>();
        var job = await settings.Read<ManagedComposeJob>(id, ManagedComposeSettings.PendingKind, ct);
        if (job is null) return;
        var helper = services.GetRequiredService<IProvisioningHelperClient>();
        try
        {
            if (job.State == "Activating")
            {
                var result = await helper.ReadManagedComposeStatusAsync(id, ct);
                if (!result.Succeeded || result.Status is null || result.Status.RunId != job.Id.ToString("N"))
                    throw new GitHubException(result.SafeMessage ?? "The VPS rollout status is unavailable.");
                if (result.Status.IsPending) return;
                await Finish(result.Status.State, result.Status.Message ?? result.Status.Stage);
                return;
            }
            if (DateTimeOffset.UtcNow - job.StartedAt > TimeSpan.FromMinutes(45))
                throw new GitHubException("The GitHub builds timed out. Review the repository Actions runs and retry.");
            var profile = await settings.Read<ManagedComposeProfile>(id, ManagedComposeSettings.ProfileKind, ct)
                ?? throw new GitHubException("The Compose profile is unavailable.");
            var github = services.GetRequiredService<GitHubClient>();
            var access = services.GetRequiredService<DeploymentRequests>();
            var token = await access.AdministratorToken(job.Actor, ct);
            var api = profile.BuildProject(profile.Api, "api");
            var web = profile.BuildProject(profile.Web, "web");
            var requestId = "compose-" + job.Id.ToString("N");
            if (job.State == "Queued")
            {
                var generator = services.GetRequiredService<GitHubWorkflowGenerator>();
                await github.InstallBuildWorkflow(api, generator.GenerateArtifact(api, publicBuildArguments: profile.Api.BuildArguments, dockerTarget: profile.Api.BuildTarget), token, ct);
                var webSha = await github.InstallBuildWorkflow(web, generator.GenerateArtifact(web, publicBuildArguments: profile.Web.BuildArguments, dockerTarget: profile.Web.BuildTarget), token, ct);
                var apiSha = await github.BranchHead(api, token, ct);
                job = job with { State = "Building", ApiSha = apiSha, WebSha = webSha };
                await settings.Write(id, ManagedComposeSettings.PendingKind, job, ct);
                await db.SaveChangesAsync(ct);
                await github.DispatchBuild(api, requestId, token, ct);
                await github.DispatchBuild(web, requestId, token, ct);
                return;
            }

            var apiRun = await ReadyRun(github, api, requestId, job.ApiSha!, token, ct);
            var webRun = await ReadyRun(github, web, requestId, job.WebSha!, token, ct);
            if (apiRun is null || webRun is null) return;
            var limit = await db.MonitoringConfigurations.AsNoTracking().Select(item => (int?)item.MaxArtifactMiB).FirstOrDefaultAsync(ct)
                ?? Models.ArtifactSizeLimits.DefaultMiB;
            var apiPath = ArtifactPath(job.ApiArtifact);
            var webPath = ArtifactPath(job.WebArtifact);
            try
            {
                File.Delete(apiPath);
                File.Delete(webPath);
                await github.DownloadBuild(api, apiRun.Value, apiPath, token, ct, limit);
                await github.DownloadBuild(web, webRun.Value, webPath, token, ct, limit);
                var bootstrap = profile.Database?.BootstrapSqlPath is { } path
                    ? await ReadBootstrap(github, api, token, job.ApiSha!, path, ct)
                    : null;
                var local = services.GetRequiredService<IConfiguration>().GetValue<bool>("Deployment:LocalOnly");
                var started = await helper.ActivateManagedComposeAsync(new(job.Id, profile,
                    new(job.ApiArtifact, job.ApiSha!), new(job.WebArtifact, job.WebSha!), bootstrap, limit, local), ct);
                if (!started.Succeeded) throw new GitHubException(started.SafeMessage ?? "The VPS rejected the Compose release.");
                await settings.Write(id, ManagedComposeSettings.PendingKind, job with { State = "Activating" }, ct);
                await db.SaveChangesAsync(ct);
            }
            finally
            {
                File.Delete(apiPath);
                File.Delete(webPath);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Compose deployment {Id} failed.", job.Id);
            await Finish("Failed", ex is GitHubException or HelperInvocationException ? ex.Message : "Deployment failed. Check the panel service journal.");
        }

        async Task Finish(string state, string message)
        {
            await settings.Write<ManagedComposeJob>(id, ManagedComposeSettings.PendingKind, null, ct);
            await settings.Write(id, ManagedComposeSettings.ResultKind, job with { State = state, Message = message }, ct);
            await db.SaveChangesAsync(ct);
        }
    }

    private static string ArtifactPath(Guid id) => $"/var/lib/vps-panel/artifacts/{id:N}.zip";

    private static async Task<long?> ReadyRun(GitHubClient github, Models.DeploymentProject project, string requestId,
        string sha, string token, CancellationToken ct)
    {
        var run = await github.FindBuild(project, requestId, token, ct);
        if (run is null) return null;
        if (run.Value.GetProperty("head_sha").GetString() != sha)
            throw new GitHubException($"The branch moved before {project.Name} built. Start a new deployment.");
        if (run.Value.GetProperty("status").GetString() != "completed") return null;
        if (run.Value.GetProperty("conclusion").GetString() != "success")
            throw new GitHubException($"{project.Name} failed to build. Open its repository Actions run for details.");
        return run.Value.GetProperty("id").GetInt64();
    }

    private static async Task<string> ReadBootstrap(GitHubClient github, Models.DeploymentProject api, string token, string sha, string path,
        CancellationToken ct)
    {
        var repo = GitHubClient.RepositoryPath(GitHubClient.RepositoryName(api.RepositoryUrl));
        var filePath = string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
        using var file = await github.Get($"{repo}/contents/{filePath}?ref={sha}", token, ct);
        var root = file.RootElement;
        if (root.GetProperty("type").GetString() != "file" || root.GetProperty("size").GetInt32() > 65536 ||
            root.GetProperty("encoding").GetString() != "base64")
            throw new GitHubException("The database bootstrap must be a SQL file up to 64 KiB.");
        return Encoding.UTF8.GetString(Convert.FromBase64String(root.GetProperty("content").GetString()!));
    }
}
