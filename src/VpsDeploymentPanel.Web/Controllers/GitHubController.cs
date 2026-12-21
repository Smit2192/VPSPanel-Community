using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Models;
using VpsDeploymentPanel.Web.Services;

namespace VpsDeploymentPanel.Web.Controllers;

public sealed record GitHubFlow(string UserId, string Stamp, string State, string Verifier, DateTimeOffset Expires);
public sealed record GitHubPending(GitHubFlow Flow, GitHubToken Token);
public sealed record GitHubConnectionView(bool Configured, bool Connected, string? Login, bool Expired, string? InstallUrl, string CallbackUrl);

[Authorize(Roles = "Administrators"), AutoValidateAntiforgeryToken, EnableRateLimiting("github-api")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class GitHubController(GitHubClient github, GitHubConnectionStore store, ApplicationDbContext db,
    IDataProtectionProvider protection, IMemoryCache cache, GitHubTokenProvider? tokenProvider = null) : Controller
{
    private const string FlowCookie = "Panel.GitHub.Flow";
    private const string PendingCookie = "Panel.GitHub.Pending";
    private static readonly JsonSerializerOptions ApiJson = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;
    private IDataProtector Protector => protection.CreateProtector("GitHub.OAuth.Flow.v1");
    private static CookieOptions Cookie(SameSiteMode sameSite) => new() { HttpOnly = true, Secure = true, SameSite = sameSite, Path = "/GitHub", MaxAge = TimeSpan.FromMinutes(10), IsEssential = true };
    private void ClearPending()
    {
        var id = Request.Cookies[PendingCookie];
        if (id is not null && cache.TryGetValue<GitHubPending>("github-pending:" + id, out var pending) && pending?.Flow.UserId == UserId)
            cache.Remove("github-pending:" + id);
        Response.Cookies.Delete(PendingCookie, new() { Path = "/GitHub", Secure = true });
    }
    private GitHubConnectionView ViewState(GitHubToken? token) => new(github.Options.Configured, token is not null, token?.Login,
        token?.ExpiresAt <= DateTimeOffset.UtcNow, github.Options.Configured ? $"https://github.com/apps/{github.Options.AppSlug}/installations/new" : null, github.Options.CallbackUrl);

    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        try { return View(ViewState(await store.Read(UserId, ct))); }
        catch (GitHubException ex) { TempData["Error"] = ex.Message; return View(ViewState(null)); }
    }

    [HttpPost]
    public async Task<IActionResult> Connect(CancellationToken ct)
    {
        if (!github.Options.Configured) { TempData["Error"] = "Complete GitHub App setup first."; return RedirectToAction(nameof(Index)); }
        var user = await db.Users.AsNoTracking().SingleAsync(user => user.Id == UserId, ct);
        ClearPending();
        var flow = new GitHubFlow(UserId, user.SecurityStamp ?? "", WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32)),
            WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32)), DateTimeOffset.UtcNow.AddMinutes(10));
        Response.Cookies.Append(FlowCookie, Protector.Protect(JsonSerializer.Serialize(flow)), Cookie(SameSiteMode.Lax));
        var challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(flow.Verifier)));
        return Redirect(QueryHelpers.AddQueryString("https://github.com/login/oauth/authorize", new Dictionary<string, string?>
        {
            ["client_id"] = github.Options.ClientId, ["redirect_uri"] = github.Options.CallbackUrl,
            ["state"] = flow.State, ["code_challenge"] = challenge, ["code_challenge_method"] = "S256", ["scope"] = "offline_access"
        }));
    }

    [AllowAnonymous, HttpGet]
    public async Task<IActionResult> Callback(string? code, string? state, string? error, CancellationToken ct)
    {
        Response.Headers["Referrer-Policy"] = "no-referrer";
        GitHubFlow? flow;
        try
        {
            var cookie = Request.Cookies[FlowCookie];
            flow = cookie is null ? null : JsonSerializer.Deserialize<GitHubFlow>(Protector.Unprotect(cookie));
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException) { return BadRequest("GitHub authorization state is invalid. Start again from the panel."); }
        if (flow is null || flow.Expires < DateTimeOffset.UtcNow || state is null || state.Length != flow.State.Length
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(state), Encoding.UTF8.GetBytes(flow.State)))
            return BadRequest("GitHub authorization expired or its state did not match. Start again from the panel.");
        Response.Cookies.Delete(FlowCookie, new() { Path = "/GitHub", Secure = true });
        if (error is not null) return View("Callback", "GitHub authorization was cancelled. Return to the panel to try again.");
        if (string.IsNullOrWhiteSpace(code) || code.Length > 2048) return BadRequest("GitHub did not return a valid authorization code.");
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(user => user.Id == flow.UserId, ct);
        var admin = await db.UserRoles.AnyAsync(link => link.UserId == flow.UserId && db.Roles.Any(role => role.Id == link.RoleId && role.Name == "Administrators"), ct);
        if (user is null || user.SecurityStamp != flow.Stamp || !admin || user.LockoutEnd > DateTimeOffset.UtcNow)
            return BadRequest("Your panel account changed during authorization. Sign in and reconnect.");
        try
        {
            var token = await github.Exchange(code, flow.Verifier, ct);
            var pendingId = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
            cache.Set("github-pending:" + pendingId, new GitHubPending(flow, token), TimeSpan.FromMinutes(10));
            Response.Cookies.Append(PendingCookie, pendingId, Cookie(SameSiteMode.Strict));
            ViewBag.GitHubAuthorized = true;
            return View("Callback", "GitHub authorization succeeded. Continue to the panel to confirm the connection.");
        }
        catch (Exception ex) when (ex is GitHubException or HttpRequestException or TaskCanceledException)
        { return View("Callback", ex is GitHubException ? ex.Message : "GitHub could not be reached. Return to the panel and try again."); }
    }

    [HttpGet]
    public IActionResult Confirm() => View();

    [HttpPost]
    public async Task<IActionResult> Finish(CancellationToken ct)
    {
        var pendingId = Request.Cookies[PendingCookie];
        if (pendingId is null || !cache.TryGetValue<GitHubPending>("github-pending:" + pendingId, out var pending) || pending is null || pending.Flow.UserId != UserId)
        { TempData["Error"] = "No matching GitHub authorization was found. Reconnect from this panel account."; return RedirectToAction(nameof(Index)); }
        cache.Remove("github-pending:" + pendingId);
        Response.Cookies.Delete(PendingCookie, new() { Path = "/GitHub", Secure = true });
        var stamp = await db.Users.Where(user => user.Id == UserId).Select(user => user.SecurityStamp).SingleAsync(ct);
        if (pending.Flow.Expires < DateTimeOffset.UtcNow || stamp != pending.Flow.Stamp)
        { TempData["Error"] = "Authorization expired or your panel account changed. Reconnect GitHub."; return RedirectToAction(nameof(Index)); }
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await store.Write(UserId, pending.Token, ct);
        db.AuditLogs.Add(new AuditLog { ActorUserId = UserId, Action = "GitHub.Connected", EntityType = "User", EntityId = UserId });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        TempData["Success"] = "GitHub connected. Install the App on your selected repositories, then refresh the project wizard.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Disconnect(CancellationToken ct)
    {
        ClearPending();
        Response.Cookies.Delete(FlowCookie, new() { Path = "/GitHub", Secure = true });
        await store.Remove(UserId, ct);
        db.AuditLogs.Add(new AuditLog { ActorUserId = UserId, Action = "GitHub.Disconnected", EntityType = "User", EntityId = UserId });
        await db.SaveChangesAsync(ct);
        TempData["Success"] = "GitHub disconnected from this panel account. You can also revoke App authorization in GitHub settings.";
        return RedirectToAction(nameof(Index));
    }

    private Task<string> AccessToken(CancellationToken ct) => (tokenProvider ?? new GitHubTokenProvider(github, store)).Get(UserId, ct);

    private async Task<IActionResult> Api(Func<Task<object>> action)
    {
        try { return new JsonResult(await action(), ApiJson); }
        catch (GitHubException ex) { return BadRequest(new { error = ex.Message }); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return StatusCode(502, new { error = "GitHub could not be reached. Try again later." }); }
    }
    [HttpGet("/GitHub/Api/Status")]
    public Task<IActionResult> Status(CancellationToken ct) => Api(async () => ViewState(await store.Read(UserId, ct)));
    [HttpGet("/GitHub/Api/Installations")]
    public Task<IActionResult> Installations(CancellationToken ct) => Api(async () => await github.Installations(await AccessToken(ct), ct));
    [HttpGet("/GitHub/Api/Repositories")]
    public Task<IActionResult> Repositories(long installationId, CancellationToken ct) => Api(async () => await github.Repositories(installationId, await AccessToken(ct), ct));
    [HttpGet("/GitHub/Api/Branches")]
    public Task<IActionResult> Branches(string repository, CancellationToken ct) => Api(async () => await github.Branches(repository ?? "", await AccessToken(ct), ct));
    [HttpGet("/GitHub/Api/Detect")]
    public Task<IActionResult> Detect(string? repository, string? branch, CancellationToken ct, string? repositoryUrl = null, bool dockerOnly = false) =>
        Api(async () => await github.Detect(repositoryUrl is null ? repository ?? "" : GitHubClient.RepositoryName(repositoryUrl),
            branch?.Trim() ?? "", await AccessToken(ct), ct, dockerOnly));
}
