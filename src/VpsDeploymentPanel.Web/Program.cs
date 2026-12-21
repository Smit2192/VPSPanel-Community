using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using System.Threading.RateLimiting;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Services;

var migrateDatabase = args is ["--migrate-database"];
var builder = WebApplication.CreateBuilder(migrateDatabase ? [] : args);
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' is required.");
builder.Services.AddDbContext<ApplicationDbContext>(options => options.UseSqlServer(connectionString));
builder.Services.AddDatabaseDeveloperPageExceptionFilter();
var dataProtectionPath = builder.Configuration["DataProtection:KeysPath"];
if (!string.IsNullOrWhiteSpace(dataProtectionPath)) builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(dataProtectionPath)).SetApplicationName("VpsDeploymentPanel");
builder.Services.Configure<ForwardedHeadersOptions>(options => options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto);
builder.Services.AddDefaultIdentity<IdentityUser>(options =>
{
    options.SignIn.RequireConfirmedAccount = true;
    options.User.RequireUniqueEmail = true;
    options.Password.RequiredLength = 14;
    options.Password.RequireDigit = true;
    options.Password.RequireUppercase = true;
    options.Password.RequireLowercase = true;
    options.Password.RequireNonAlphanumeric = true;
    options.Lockout.MaxFailedAccessAttempts = 5;
    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
})
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<ApplicationDbContext>();
builder.Services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.Zero);
builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/Login";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.SlidingExpiration = true;
    options.ExpireTimeSpan = TimeSpan.FromMinutes(30);
    options.Events.OnRedirectToLogin = context =>
    {
        if (context.Request.Path.StartsWithSegments("/api/monitoring") || context.Request.Path.StartsWithSegments("/GitHub/Api")) { context.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; }
        context.Response.Redirect(context.RedirectUri); return Task.CompletedTask;
    };
    options.Events.OnRedirectToAccessDenied = context =>
    {
        if (context.Request.Path.StartsWithSegments("/api/monitoring") || context.Request.Path.StartsWithSegments("/GitHub/Api")) { context.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; }
        context.Response.Redirect(context.RedirectUri); return Task.CompletedTask;
    };
});
builder.Services.AddSingleton<ProjectJournalClient>();
builder.Services.AddSingleton<RestoreStaging>();
builder.Services.AddSingleton<SnapshotService>();
builder.Services.AddSingleton<PanelOperationGate>();
builder.Services.AddScoped<PanelBackupService>();
builder.Services.AddScoped<IAlertEmailSender, SmtpAlertEmailSender>();
builder.Services.AddScoped<EmailAlertDispatcher>();
builder.Services.AddSingleton<ProjectConfigurationValidator>();
builder.Services.AddScoped<ProjectAccess>();
builder.Services.AddMemoryCache();
builder.Services.AddScoped<GitHubConnectionStore>();
builder.Services.AddScoped<GitHubTokenProvider>();
builder.Services.AddScoped<ProjectDeploymentSettings>();
builder.Services.AddScoped<ManagedComposeSettings>();
builder.Services.AddScoped<ProjectDatabaseProvisioning>();
builder.Services.AddScoped<ProjectOverviewService>();
builder.Services.AddScoped<DeploymentRequests>();
builder.Services.AddScoped<ProjectEnvironmentApplier>();
builder.Services.AddHttpClient<GitHubClient>(client => { client.Timeout = TimeSpan.FromSeconds(30); client.MaxResponseContentBufferSize = 8 * 1024 * 1024; })
    .RemoveAllLoggers()
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddScoped<GitHubWorkflowGenerator>();
builder.Services.AddSingleton<DeploymentCredentialVault>();
builder.Services.AddSingleton<IProvisioningHelperClient, ProcessProvisioningHelperClient>();
if (builder.Configuration.GetValue<bool>("Provisioning:Enabled"))
    builder.Services.AddHostedService<ProvisioningQueueWorker>();
if (builder.Configuration.GetValue<bool>("Deployment:Enabled"))
{
    builder.Services.AddHostedService<ArtifactDeploymentWorker>();
    builder.Services.AddHostedService<ManagedComposeWorker>();
    builder.Services.AddHostedService<AutoDeploymentWorker>();
}
builder.Services.AddSingleton<ISystemMetricsCollector, ProcfsSystemMetricsCollector>();
builder.Services.AddHostedService<MonitoringBackgroundService>();
builder.Services.AddRateLimiter(options =>
{
    options.AddPolicy("github-api", context => RateLimitPartition.GetFixedWindowLimiter(context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? context.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    options.AddPolicy("backup-operations", context => RateLimitPartition.GetFixedWindowLimiter(context.User.Identity?.Name ?? "anonymous", _ => new FixedWindowRateLimiterOptions { PermitLimit=6, Window=TimeSpan.FromMinutes(5), QueueLimit=0 }));
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("monitoring-api", context => RateLimitPartition.GetFixedWindowLimiter(context.User.Identity?.Name ?? context.Connection.RemoteIpAddress?.ToString() ?? "anonymous", _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true }));
    options.AddPolicy("monitoring-streams", context => RateLimitPartition.GetConcurrencyLimiter(context.User.Identity?.Name ?? context.Connection.RemoteIpAddress?.ToString() ?? "anonymous", _ => new ConcurrencyLimiterOptions { PermitLimit = 4, QueueLimit = 0 }));
});
builder.Services.AddAuthorization(options => options.FallbackPolicy = options.DefaultPolicy);
builder.Services.AddControllersWithViews();
builder.Services.AddRazorPages();

var app = builder.Build();
if (migrateDatabase || app.Configuration.GetValue<bool>("Database:ApplyMigrationsOnStartup"))
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    await db.Database.MigrateAsync();
}
if (migrateDatabase)
{
    Console.WriteLine("Database migrations completed.");
    await app.DisposeAsync();
    return;
}

var bootstrapEmail = builder.Configuration["PANEL_BOOTSTRAP_ADMIN_EMAIL"];
var bootstrapPassword = builder.Configuration["PANEL_BOOTSTRAP_ADMIN_PASSWORD"];
if (!string.IsNullOrWhiteSpace(bootstrapEmail) && !string.IsNullOrWhiteSpace(bootstrapPassword))
{
    await using var scope = app.Services.CreateAsyncScope();
    var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
    var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
    if (!await roles.RoleExistsAsync("Administrators"))
    {
        var roleResult = await roles.CreateAsync(new IdentityRole("Administrators"));
        if (!roleResult.Succeeded) throw new InvalidOperationException("The administrator role could not be created.");
    }
    var admin = await users.FindByEmailAsync(bootstrapEmail);
    if (admin is null)
    {
        admin = new IdentityUser { UserName = bootstrapEmail, Email = bootstrapEmail, EmailConfirmed = true };
        var created = await users.CreateAsync(admin, bootstrapPassword);
        if (!created.Succeeded)
        {
            var errors = string.Join("; ", created.Errors.Select(error => $"{error.Code}: {error.Description}"));
            throw new InvalidOperationException($"The bootstrap administrator could not be created: {errors}");
        }
    }
    if (!await users.IsInRoleAsync(admin, "Administrators"))
    {
        var assignment = await users.AddToRoleAsync(admin, "Administrators");
        if (!assignment.Succeeded) throw new InvalidOperationException("The bootstrap administrator role assignment failed.");
    }
}

app.UseForwardedHeaders();
if (app.Environment.IsDevelopment()) app.UseMigrationsEndPoint();
else { app.UseExceptionHandler("/Home/Error"); app.UseHsts(); }
app.UseHttpsRedirection();
app.UseRouting();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
app.Use(async (context, next) =>
{
    if (HttpMethods.IsPost(context.Request.Method) && context.User.IsInRole("Administrators"))
    {
        var configurationOnly = context.GetEndpoint()?.Metadata.GetMetadata<ConfigurationWriteAttribute>() is not null;
        using var operation = await context.RequestServices.GetRequiredService<PanelOperationGate>()
            .EnterAdministratorAsync(configurationOnly, context.RequestAborted);
        await next(context);
    }
    else await next(context);
});
app.MapGet("/healthz", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
// Login must load public web-root assets before a user has a session.
app.MapStaticAssets().AllowAnonymous();
app.MapControllerRoute(name: "default", pattern: "{controller=Home}/{action=Index}/{id?}").WithStaticAssets();
app.MapRazorPages().WithStaticAssets();
app.Run();

public partial class Program { }








