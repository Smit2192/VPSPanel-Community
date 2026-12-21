using System.Diagnostics;
using System.Text.Json;
namespace VpsDeploymentPanel.Web.Services;
public sealed record SnapshotInfo(string Id,string State,string Message,string CreatedAt,long Size);
public sealed class SnapshotService
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive=true };
    private static Process Start(object request)
    {
        if(!OperatingSystem.IsLinux()) throw new InvalidOperationException("VPS export is available on the installed Linux server.");
        var info=new ProcessStartInfo("/usr/bin/sudo") { RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false };
        info.ArgumentList.Add("-n"); info.ArgumentList.Add("/usr/local/sbin/vps-panel-snapshot-helper");
        var process=Process.Start(info) ?? throw new InvalidOperationException("Could not start snapshot helper.");
        process.StandardInput.Write(JsonSerializer.Serialize(request)); process.StandardInput.Close();
        return process;
    }
    private static async Task<string> RunAsync(object request,CancellationToken token)
    {
        using var process=Start(request);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var output=process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error=process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            var result=await output; var failure=await error;
            if(process.ExitCode!=0)
            {
                string message="Snapshot helper unavailable. Install the latest panel helper and sudo rule.";
                try { using var json=JsonDocument.Parse(failure); message=json.RootElement.GetProperty("error").GetString() ?? message; } catch(JsonException) { }
                throw new InvalidOperationException(message);
            }
            return result;
        }
        finally { if(!process.HasExited) process.Kill(true); }
    }
    public async Task<List<SnapshotInfo>> ListAsync(CancellationToken token) => JsonSerializer.Deserialize<List<SnapshotInfo>>(await RunAsync(new {operation="list"},token),Json) ?? [];
    public async Task CreateAsync(string password,CancellationToken token) { BackupEncryption.ValidatePassword(password); await RunAsync(new {operation="create",password},token); }
    public async Task DeleteAsync(string id,CancellationToken token) { ValidateId(id); await RunAsync(new {operation="delete",id},token); }
    public static void ValidateId(string id) { if(string.IsNullOrEmpty(id) || id.Length!=32 || id.Any(c=>!"0123456789abcdef".Contains(c))) throw new InvalidDataException("Invalid export identifier."); }
    public async Task DownloadAsync(string id,HttpResponse response,CancellationToken token)
    {
        ValidateId(id);
        var snapshot=(await ListAsync(token)).SingleOrDefault(x=>x.Id==id && x.State=="Ready") ?? throw new InvalidOperationException("Export is not ready.");
        using var process=Start(new {operation="download",id});
        try
        {
            var error=process.StandardError.ReadToEndAsync(token);
            response.ContentType="application/octet-stream";
            response.ContentLength=snapshot.Size;
            response.Headers.ContentDisposition=$"attachment; filename=vps-rootfs-{id}.tar.gz.gpg";
            response.Headers.CacheControl="no-store";
            await process.StandardOutput.BaseStream.CopyToAsync(response.Body,token);
            await process.WaitForExitAsync(token); await error;
            if(process.ExitCode!=0) throw new IOException("Snapshot download interrupted.");
        }
        finally { if(!process.HasExited) process.Kill(true); }
    }
}
