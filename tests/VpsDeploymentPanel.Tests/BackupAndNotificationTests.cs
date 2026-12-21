using System.Text;
using System.Text.Json;
using VpsDeploymentPanel.Web.Models;
using VpsDeploymentPanel.Web.Services;
using Xunit;
namespace VpsDeploymentPanel.Tests;
public class BackupAndNotificationTests
{
    // Community change: generate a fresh test value per run.
    private static readonly string Password = System.Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
    [Fact]
    public void BackupRoundTripsWithoutPlaintextSecrets()
    {
        var data=Encoding.UTF8.GetBytes("smtp-secret-and-project-credentials");
        var encrypted=BackupEncryption.Encrypt(data,Password);
        Assert.Equal(data,BackupEncryption.Decrypt(encrypted,Password));
        Assert.DoesNotContain("smtp-secret",Encoding.UTF8.GetString(encrypted));
        Assert.NotEqual(encrypted,BackupEncryption.Encrypt(data,Password));
    }
    [Fact]
    public void WrongPasswordAndTamperingAreRejected()
    {
        var encrypted=BackupEncryption.Encrypt("private"u8.ToArray(),Password);
        Assert.Throws<InvalidDataException>(()=>BackupEncryption.Decrypt(encrypted,"a-different-password-42"));
        encrypted[^1]^=1;
        Assert.Throws<InvalidDataException>(()=>BackupEncryption.Decrypt(encrypted,Password));
    }
    [Theory]
    [InlineData("")][InlineData("short")]
    public void WeakPasswordIsRejected(string value) => Assert.Throws<InvalidDataException>(()=>BackupEncryption.Encrypt([],value));
    [Fact]
    public void InvalidArchiveIsRejected() => Assert.Throws<InvalidDataException>(()=>BackupEncryption.Decrypt(new byte[64],Password));
    [Fact]
    public void RecipientsAreValidatedAndDeduplicated()
    {
        Assert.Equal(new[]{"ops@example.com","admin@example.com"},SmtpAlertEmailSender.ParseRecipients("ops@example.com; ops@example.com, admin@example.com"));
        Assert.Throws<FormatException>(()=>SmtpAlertEmailSender.ParseRecipients(""));
        Assert.Throws<FormatException>(()=>SmtpAlertEmailSender.ParseRecipients("not a valid address"));
        Assert.Throws<FormatException>(()=>SmtpAlertEmailSender.ParseRecipients(string.Join(",",Enumerable.Range(1,21).Select(x=>$"user{x}@example.com"))));
    }
    [Theory]
    [InlineData("Created",false,true)][InlineData("Escalated",false,true)][InlineData("Recovered",true,true)]
    [InlineData("Recovered",false,false)][InlineData("Acknowledged",true,false)]
    public void EmailFiltersOnlyRelevantTransitions(string type,bool recovery,bool expected)
    {
        Assert.Equal(expected,EmailAlertDispatcher.ShouldSend(new(){SendRecovery=recovery},new(){EventType=type}));
    }
    [Fact]
    public void RestorePreviewIsBoundToItsOwner()
    {
        var staging=new RestoreStaging();var archive=new byte[]{1,2,3};var id=staging.Add("admin-a",archive);
        Assert.Throws<InvalidDataException>(()=>staging.Get("admin-b",id));
        Assert.Equal(archive,staging.Get("admin-a",id));
        staging.Remove(id);
        Assert.Throws<InvalidDataException>(()=>staging.Get("admin-a",id));
    }
    [Theory]
    [InlineData("../etc/passwd")][InlineData("/root")][InlineData("abc")][InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public void SnapshotIdRejectsPathsAndUnsupportedNames(string id) => Assert.Throws<InvalidDataException>(()=>SnapshotService.ValidateId(id));
    private static PanelBackup Backup(string status="Succeeded",bool administrator=true)
    {
        JsonElement[] Row(params object[] values)=>values.Select(x=>JsonSerializer.SerializeToElement(x)).ToArray();
        return new(1,DateTimeOffset.UtcNow,[],Convert.ToBase64String(new byte[32]),"env-v1",[
            new("AspNetUsers",["Id","PasswordHash"],[Row("u1","hash")]),
            new("AspNetRoles",["Id","Name"],[Row("r1",administrator?"Administrators":"Readers")]),
            new("AspNetUserRoles",["UserId","RoleId"],[Row("u1","r1")]),
            new("ProvisioningJobs",["Status"],[Row(status)])]);
    }
    [Fact]
    public void RestoreRequiresAdminAndCompletedJobs()
    {
        PanelBackupService.ValidateContents(Backup());
        Assert.Throws<InvalidDataException>(()=>PanelBackupService.ValidateContents(Backup(administrator:false)));
        Assert.Throws<InvalidDataException>(()=>PanelBackupService.ValidateContents(Backup("Running")));
        Assert.Throws<InvalidDataException>(()=>PanelBackupService.ValidateContents(Backup("Queued")));
    }
    [Fact]
    public void RestoreRejectsDuplicateTablesAndMismatchedRows()
    {
        var backup=Backup(); backup.Tables.Add(backup.Tables[0]);
        Assert.Throws<InvalidDataException>(()=>PanelBackupService.ValidateContents(backup));
        backup=Backup(); backup.Tables[0].Rows.Add([]);
        Assert.Throws<InvalidDataException>(()=>PanelBackupService.ValidateContents(backup));
    }
}
