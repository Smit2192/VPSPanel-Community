using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using VpsDeploymentPanel.Web.Controllers;
using VpsDeploymentPanel.Web.Services;
using VpsDeploymentPanel.Web.ViewModels;

namespace VpsDeploymentPanel.Tests;

public sealed class ManagedComposeSettingsTests
{
    [Fact]
    public void BuildsStandaloneArtifactsAndKeepsRuntimeSecretsOutOfWorkflows()
    {
        var input = StackInput();
        input.Api.Environment = "SigningKey=private-value";
        input.Web.BuildArguments = "NEXT_PUBLIC_API_URL=https://api.example.test";
        input.Web.BuildTarget = "runner";
        var profile = ManagedComposeSettings.Parse(input, null);
        var generator = new GitHubWorkflowGenerator(new ProjectConfigurationValidator());

        var api = generator.GenerateArtifact(profile.BuildProject(profile.Api, "api"));
        var web = generator.GenerateArtifact(profile.BuildProject(profile.Web, "web"),
            publicBuildArguments: profile.Web.BuildArguments, dockerTarget: profile.Web.BuildTarget);

        Assert.Contains($"vps-panel-{profile.Key}-api-1:", api);
        Assert.DoesNotContain("private-value", api);
        Assert.Contains($"vps-panel-{profile.Key}-web-1:", web);
        Assert.Contains("BUILD_ARGUMENTS", web);
        Assert.Contains(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(
            "--target\0runner\0--build-arg\0NEXT_PUBLIC_API_URL=https://api.example.test\0")), web);
        Assert.DoesNotContain("private-value", web);
    }

    [Fact]
    public void EditingSourceRetainsDatabaseCredentialsAndRuntimeValues()
    {
        var input = StackInput();
        input.Api.Environment = "SigningKey={{signing_key}}";
        var original = ManagedComposeSettings.Parse(input, null);
        input.Api.Environment = null;
        input.Api.Branch = "release";
        var edited = ManagedComposeSettings.Parse(input, original);

        Assert.Equal(original.Id, edited.Id);
        Assert.Equal(original.Api.Id, edited.Api.Id);
        Assert.Equal(original.Database, edited.Database);
        Assert.NotEqual(original.Database!.AppPassword, original.Database.DeployPassword);
        Assert.Equal(original.SigningKey, edited.SigningKey);
        Assert.Equal("{{signing_key}}", edited.Api.Environment["SigningKey"]);
        Assert.Equal("release", edited.Api.Branch);
    }

    [Fact]
    public async Task StackFormPostsDifferentFieldsForEachRepository()
    {
        await using var app = CreateViewApp();
        var save = StackAction(app, "Save");
        Assert.NotNull(save.Metadata.GetMetadata<ConfigurationWriteAttribute>());

        var html = await RenderStackView(app, StackAction(app, "Create"), "Configure", StackInput());

        Assert.Contains("name=\"Api.RepositoryUrl\"", html);
        Assert.Contains("name=\"Web.RepositoryUrl\"", html);
        Assert.Contains("name=\"Api.Environment\"", html);
        Assert.Contains("name=\"Web.Environment\"", html);
        Assert.Contains("id=\"Api_RepositoryUrl-detected-application\"", html);
        Assert.Contains("id=\"Web_RepositoryUrl-detected-application\"", html);
    }

    [Fact]
    public async Task StackDeletionUsesAnAdministratorPostFromTheConfirmationPage()
    {
        var id = Guid.NewGuid();
        await using var app = CreateViewApp();
        await app.StartAsync();
        var delete = StackAction(app, "Delete");
        Assert.Equal("POST", Assert.Single(delete.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods));
        Assert.Contains(delete.Metadata.GetOrderedMetadata<IAuthorizeData>(), policy => policy.Roles == "Administrators");
        Assert.Null(delete.Metadata.GetMetadata<ConfigurationWriteAttribute>());

        var card = new ManagedComposeCard(id, "Example", "api.example.test", "app.example.test", null, null);
        var index = await RenderStackView(app, StackAction(app, "Index"), "Index", new ComposeDeploymentsView([], true, null, [card]));
        var confirmation = await RenderStackView(app, StackAction(app, "ConfirmDelete"), "ConfirmDelete", new ManagedComposeDeleteView(id, card.Name));
        var path = $"/ComposeDeployments/Manage/{id}/Delete";

        Assert.Contains($"href=\"{path}\"", index);
        Assert.Contains($"action=\"{path}\"", confirmation);
        Assert.Contains("method=\"post\"", confirmation);
        Assert.Contains("name=\"__RequestVerificationToken\"", confirmation);
    }

    private static WebApplication CreateViewApp()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(ComposeDeploymentsController).Assembly.GetName().Name
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddControllersWithViews();
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        var app = builder.Build();
        app.MapControllers();
        return app;
    }

    private static Endpoint StackAction(WebApplication app, string actionName) => ((IEndpointRouteBuilder)app).DataSources
        .SelectMany(source => source.Endpoints)
        .Single(item => item.Metadata.GetMetadata<ControllerActionDescriptor>() is { ControllerName: "ComposeDeployments" } action
            && action.ActionName == actionName);

    private static async Task<string> RenderStackView(WebApplication app, Endpoint endpoint, string viewName, object model)
    {
        var descriptor = endpoint.Metadata.GetMetadata<ControllerActionDescriptor>()!;
        await using var scope = app.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var http = new DefaultHttpContext { RequestServices = services };
        http.SetEndpoint(endpoint);
        var route = new RouteData();
        route.Values["controller"] = descriptor.ControllerName;
        route.Values["action"] = descriptor.ActionName;
        var action = new ActionContext(http, route, descriptor);
        var view = services.GetRequiredService<IRazorViewEngine>().GetView(null, $"/Views/ComposeDeployments/{viewName}.cshtml", false);
        Assert.True(view.Success, string.Join(", ", view.SearchedLocations ?? []));
        var data = new ViewDataDictionary(services.GetRequiredService<IModelMetadataProvider>(), action.ModelState) { Model = model };
        var temp = new TempDataDictionary(http, services.GetRequiredService<ITempDataProvider>());
        using var output = new StringWriter();

        await view.View.RenderAsync(new ViewContext(action, view.View, data, temp, output, new HtmlHelperOptions()));

        return output.ToString();
    }

    private static ManagedComposeInput StackInput() => new()
    {
        Name = "Example", DatabaseName = "example",
        Api = new() { RepositoryUrl = "https://github.com/example/api", Domain = "api.example.test", HostPort = 5481, ContainerPort = 5000 },
        Web = new() { RepositoryUrl = "https://github.com/example/web", Domain = "app.example.test", HostPort = 3481, ContainerPort = 3000 }
    };
}
