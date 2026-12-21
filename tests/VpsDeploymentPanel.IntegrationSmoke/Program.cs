using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Models;
using VpsDeploymentPanel.Web.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
using VpsDeploymentPanel.Web.Controllers;

if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("PANEL_DEPLOYMENT_SMOKE") != "1"
    || Environment.GetEnvironmentVariable("Deployment__LocalOnly") != "true")
    throw new InvalidOperationException("Opt-in WSL-only smoke test. Stop the local panel service and use the documented runner; never run on production.");

var id = Guid.NewGuid();
var key = "artifact-smoke-" + id.ToString("N")[..10];
var release = new DeploymentRelease { ProjectId = id, ReleaseId = "panel-" + Guid.NewGuid().ToString("N"), CommitSha = "pending", Status = "DeployQueued" };
const string commit = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
var head = commit;
var userId = Guid.NewGuid().ToString();
var configuration = new ConfigurationBuilder().AddEnvironmentVariables().AddInMemoryCollection(new Dictionary<string,string?> {
    ["GitHub:ClientId"]="mock",["GitHub:ClientSecret"]="mock",["GitHub:AppSlug"]="mock",["GitHub:CallbackUrl"]="https://localhost:5443/GitHub/Callback",
    ["Deployment:LocalOnly"]="true", ["Deployment:Enabled"]="true"
}).Build();
using var zipData = new MemoryStream();
using (var zip = new ZipArchive(zipData,ZipArchiveMode.Create,true))
using (var writer = new StreamWriter(zip.CreateEntry("index.html").Open())) writer.Write("<h1>Artifact deployment verified</h1>");
var bytes = zipData.ToArray();
var services = new ServiceCollection();
services.AddSingleton<IConfiguration>(configuration);
services.AddLogging(logging=>logging.SetMinimumLevel(LogLevel.Warning));
services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
services.AddDbContext<ApplicationDbContext>(options=>options.UseSqlServer(configuration.GetConnectionString("DefaultConnection")));
services.AddScoped<GitHubConnectionStore>(); services.AddScoped<GitHubTokenProvider>();
services.AddScoped<ProjectDeploymentSettings>(); services.AddScoped<DeploymentRequests>(); services.AddScoped<ProjectEnvironmentApplier>();
services.AddSingleton<DeploymentCredentialVault>(); services.AddSingleton<PanelOperationGate>();
services.AddScoped<GitHubWorkflowGenerator>(); services.AddSingleton<ProjectConfigurationValidator>();
services.AddSingleton<IProvisioningHelperClient,ProcessProvisioningHelperClient>();
services.AddScoped<GitHubClient>(_=>new GitHubClient(new HttpClient(new FakeGitHub(request=>{
    var uri=request.RequestUri!;
    if(uri.Host=="local-smoke.blob.core.windows.net")return new(HttpStatusCode.OK){Content=uri.AbsolutePath=="/job.log" ? new StringContent("Build completed: private-smoke-api-value mock-token") : new ByteArrayContent(bytes)};
    var path=uri.AbsolutePath;
    if(request.Method!=HttpMethod.Get)return Json(request.Method==HttpMethod.Put?HttpStatusCode.Created:HttpStatusCode.NoContent,"{}");
    if(path.Contains("/contents/"))return Json(HttpStatusCode.NotFound,"{}");
    if(path.Contains("/branches/"))return Json(HttpStatusCode.OK,JsonSerializer.Serialize(new{commit=new{sha=head}}));
    if(path.EndsWith("/jobs"))return Json(HttpStatusCode.OK,"{\"jobs\":[{\"id\":7,\"name\":\"Build\",\"status\":\"completed\",\"conclusion\":\"success\",\"steps\":[{\"name\":\"Upload\",\"status\":\"completed\",\"conclusion\":\"success\"}]}]}");
    if(path.EndsWith("/logs")){var response=new HttpResponseMessage(HttpStatusCode.Found);response.Headers.Location=new Uri("https://local-smoke.blob.core.windows.net/job.log");return response;}
    if(path=="/user/installations")return Json(HttpStatusCode.OK,"{\"installations\":[{\"id\":1,\"account\":{\"login\":\"mock\"},\"permissions\":{\"contents\":\"write\",\"workflows\":\"write\",\"actions\":\"write\"}}]}");
    if(path=="/user/installations/1/repositories")return Json(HttpStatusCode.OK,"{\"repositories\":[{\"id\":1,\"full_name\":\"mock/site\",\"default_branch\":\"main\",\"private\":true}]}");
    if(path.EndsWith("/runs"))return Json(HttpStatusCode.OK,JsonSerializer.Serialize(new{workflow_runs=new[]{new{id=1,display_title="VPS Panel "+release.ReleaseId,head_sha=commit,status="completed",conclusion="success"}}}));
    if(path.EndsWith("/artifacts"))return Json(HttpStatusCode.OK,JsonSerializer.Serialize(new{artifacts=new[]{new{id=9,name="panel-"+id.ToString("N"),expired=false,size_in_bytes=bytes.Length}}}));
    if(path.EndsWith("/zip")){var response=new HttpResponseMessage(HttpStatusCode.Found);response.Headers.Location=new Uri("https://local-smoke.blob.core.windows.net/build.zip");return response;}
    if(path=="/repos/mock/site")return Json(HttpStatusCode.OK,"{\"default_branch\":\"main\",\"permissions\":{\"push\":true}}");
    throw new Exception("Unexpected mock API route");
})),configuration));
using var provider=services.BuildServiceProvider();
using var scope=provider.CreateScope();
var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
var vault=scope.ServiceProvider.GetRequiredService<DeploymentCredentialVault>();
var project=new DeploymentProject{Id=id,Name=key,NameNormalized=key.ToUpperInvariant(),Key=key,Domain=key+".example.test",RepositoryUrl="https://github.com/mock/site",SslEnabled=false,
    Components=[new(){Name="Website",Technology=ComponentTechnology.Static,SourceDirectory=".",OutputDirectory=".",DeploymentDestination="app",Route="/"}]};
var username="ftp_"+new string(key.Where(char.IsLetterOrDigit).Take(12).ToArray())+"_"+id.ToString("N")[..8];
try{
    var role=await db.Roles.SingleAsync(role=>role.Name=="Administrators");
    db.Users.Add(new IdentityUser{Id=userId,UserName=key+"@example.test",NormalizedUserName=(key+"@example.test").ToUpperInvariant(),Email=key+"@example.test",EmailConfirmed=true,SecurityStamp=Guid.NewGuid().ToString()});
    db.UserRoles.Add(new IdentityUserRole<string>{UserId=userId,RoleId=role.Id});
    db.Projects.Add(project);db.DeploymentReleases.Add(release);
    db.DeploymentCredentials.AddRange(vault.Protect(id,"ftp.username",username),vault.Protect(id,"ftp.password","Smoke9"+Guid.NewGuid().ToString("N")));
    db.DeploymentHistory.Add(new DeploymentHistory{ProjectId=id,ReleaseId=release.Id,Stage=ArtifactDeploymentWorker.ContextStage,Outcome="Requested",SafeDetails=JsonSerializer.Serialize(new ArtifactDeploymentContext(userId,project.RepositoryUrl,project.Branch,project.Key,GitHubClient.WorkflowName(project)))});
    await db.SaveChangesAsync();
    await scope.ServiceProvider.GetRequiredService<GitHubConnectionStore>().Write(userId,new GitHubToken("mock-token",null,null,null,"mock"),default);
    var worker=new ArtifactDeploymentWorker(provider.GetRequiredService<IServiceScopeFactory>(),provider.GetRequiredService<PanelOperationGate>(),provider.GetRequiredService<ILogger<ArtifactDeploymentWorker>>());
    var process=typeof(ArtifactDeploymentWorker).GetMethod("Process",BindingFlags.NonPublic|BindingFlags.Instance)!;
    await (Task)process.Invoke(worker,[release.Id,CancellationToken.None])!;
    await db.Entry(release).ReloadAsync();
    if(release.Status!="Building")throw new Exception("Preparation failed: "+release.FailureDetails);
    await (Task)process.Invoke(worker,[release.Id,CancellationToken.None])!;
    await db.Entry(release).ReloadAsync();
    if(release.Status!="Deployed"||!release.IsActive)throw new Exception("Activation failed: "+release.FailureDetails);
    using var http=new HttpClient(new HttpClientHandler{UseProxy=false});
    var served=false;var httpStatus=0;
    for(var attempt=0;attempt<20;attempt++){
        using var request=new HttpRequestMessage(HttpMethod.Get,"http://127.0.0.1/");request.Headers.Host=key+".localhost";
        using var response=await http.SendAsync(request);httpStatus=(int)response.StatusCode;
        if(response.IsSuccessStatusCode&&(await response.Content.ReadAsStringAsync()).Contains("Artifact deployment verified")){served=true;break;}
        await Task.Delay(200);
    }
    if(!served)throw new Exception("Nginx did not serve the activated artifact, HTTP "+httpStatus);
    Console.WriteLine("PASS: complete artifact pipeline, real restricted helper activation, and HTTP response from local Nginx (mock GitHub only).");
    var settings=scope.ServiceProvider.GetRequiredService<ProjectDeploymentSettings>();
    await settings.Write(id,"app.environment",new Dictionary<string,string>{{"API_KEY","private-smoke-api-value"}},default);
    await settings.Write(id,ProjectDeploymentSettings.RequiredKind,new[]{"API_KEY"},default);
    await db.SaveChangesAsync();
    var controller=ActivatorUtilities.CreateInstance<DeploymentController>(scope.ServiceProvider);
    controller.ControllerContext=new ControllerContext{HttpContext=new DefaultHttpContext{User=new ClaimsPrincipal(new ClaimsIdentity(new[]{new Claim(ClaimTypes.NameIdentifier,userId),new Claim(ClaimTypes.Role,"Administrators")},"smoke"))}};
    var logs=(BuildLogView)((ViewResult)await controller.Logs(id,release.Id,null,default)).Model!;
    if(logs.Error is not null || !logs.Log.Contains("Build completed") || logs.Log.Contains("private-smoke-api-value") || logs.Log.Contains("mock-token"))throw new Exception("Build log retrieval or redaction failed");
    if(await controller.Logs(id,release.Id,999,default) is not NotFoundResult)throw new Exception("Foreign build job was not rejected");
    Console.WriteLine("PASS: build steps and bounded job logs, known-secret redaction and foreign job rejection.");
    await settings.Write(id,ProjectDeploymentSettings.AutoKind,new AutoDeploySettings(userId,project.RepositoryUrl,project.Branch,commit),default);
    await settings.Write(id,ProjectDeploymentSettings.RequiredKind,new[]{"API_KEY","MISSING"},default);
    await db.SaveChangesAsync();
    var auto=new AutoDeploymentWorker(provider.GetRequiredService<IServiceScopeFactory>(),provider.GetRequiredService<PanelOperationGate>(),provider.GetRequiredService<ILogger<AutoDeploymentWorker>>());
    head=new string('b',40);
    await auto.CheckProject(id,default);
    if(await db.DeploymentReleases.CountAsync(r=>r.ProjectId==id)!=1)throw new Exception("Missing required environment did not block auto deploy");
    await settings.Write(id,ProjectDeploymentSettings.RequiredKind,new[]{"API_KEY"},default);await db.SaveChangesAsync();
    await auto.CheckProject(id,default);
    if(await db.DeploymentReleases.CountAsync(r=>r.ProjectId==id)!=2)throw new Exception("New commit was not queued");
    await auto.CheckProject(id,default);
    if(await db.DeploymentReleases.CountAsync(r=>r.ProjectId==id)!=2)throw new Exception("Duplicate automatic deployment");
    db.ChangeTracker.Clear();
    var automatic=await db.DeploymentReleases.SingleAsync(r=>r.ProjectId==id&&r.Id!=release.Id);
    automatic.Status="Failed";automatic.CommitSha=head;await db.SaveChangesAsync();
    await auto.CheckProject(id,default);
    if(await db.DeploymentReleases.CountAsync(r=>r.ProjectId==id)!=2)throw new Exception("Failed SHA was automatically retried");
    head=new string('c',40);
    var adminLink=await db.UserRoles.SingleAsync(r=>r.UserId==userId);db.UserRoles.Remove(adminLink);await db.SaveChangesAsync();
    await auto.CheckProject(id,default);
    if(await db.DeploymentReleases.CountAsync(r=>r.ProjectId==id)!=2)throw new Exception("Demoted administrator queued deployment");
    var blocked=await settings.Read<AutoDeploySettings>(id,ProjectDeploymentSettings.AutoKind,default);
    if(blocked?.LastObservedSha==head)throw new Exception("Blocked commit was acknowledged instead of left for retry");
    await settings.Write<AutoDeploySettings>(id,ProjectDeploymentSettings.AutoKind,null,default);await db.SaveChangesAsync();
    await auto.CheckProject(id,default);
    if(await db.DeploymentReleases.CountAsync(r=>r.ProjectId==id)!=2)throw new Exception("Disabled automation queued deployment");
    Console.WriteLine("PASS: automatic commit detection, missing-variable block, duplicate suppression, failed-SHA suppression, administrator revocation and disable.");
}finally{
    db.ChangeTracker.Clear();
    if(await db.Projects.AnyAsync(project=>project.Id==id)){
        var helper=provider.GetRequiredService<IProvisioningHelperClient>();
        var deleted=await helper.DeleteProjectAsync(new ProjectDeletionRequest(Guid.NewGuid(),id,key,key+".example.test",username),default);
        if(!deleted.Succeeded)throw new Exception("Test project cleanup failed");
        Console.WriteLine("TEST_ARCHIVE="+deleted.ArchiveFileName);
        db.DeploymentHistory.RemoveRange(db.DeploymentHistory.Where(row=>row.ProjectId==id));
        db.DeploymentCredentials.RemoveRange(db.DeploymentCredentials.Where(row=>row.ProjectId==id));
        db.Projects.Remove(await db.Projects.SingleAsync(row=>row.Id==id));
        db.Users.Remove(await db.Users.SingleAsync(row=>row.Id==userId));await db.SaveChangesAsync();
    }
}
static HttpResponseMessage Json(HttpStatusCode status,string body)=>new(status){Content=new StringContent(body,System.Text.Encoding.UTF8,"application/json")};
sealed class FakeGitHub(Func<HttpRequestMessage,HttpResponseMessage> handler):HttpMessageHandler{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)=>Task.FromResult(handler(request));
}
