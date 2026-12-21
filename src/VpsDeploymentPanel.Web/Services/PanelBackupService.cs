using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using VpsDeploymentPanel.Web.Data;
using VpsDeploymentPanel.Web.Models;
namespace VpsDeploymentPanel.Web.Services;

public sealed record BackupTable(string Name, string[] Columns, List<JsonElement[]> Rows);
public sealed record PanelBackup(int Version, DateTimeOffset CreatedAt, string[] Migrations, string CredentialKey, string CredentialKeyId, List<BackupTable> Tables);
public sealed record BackupPreview(DateTimeOffset CreatedAt, int Tables, int Rows, int Users, int Projects);
public sealed class PanelBackupService(ApplicationDbContext db, IConfiguration configuration, DeploymentCredentialVault vault)
{
    private static string Q(string name) => "[" + name.Replace("]", "]]") + "]";
    private List<string> OrderedTables()
    {
        var entities=db.Model.GetEntityTypes().ToArray();
        var pending=entities.GroupBy(x=>x.GetTableName()!).ToDictionary(g=>g.Key,g=>g.SelectMany(x=>x.GetForeignKeys()).Select(x=>x.PrincipalEntityType.GetTableName()!).Where(x=>x!=g.Key).ToHashSet());
        var result=new List<string>();
        while(pending.Count>0)
        {
            var ready=pending.Where(x=>x.Value.All(result.Contains)).Select(x=>x.Key).Order().ToArray();
            if(ready.Length==0) throw new InvalidDataException("Database relationships cannot be restored in dependency order.");
            foreach(var table in ready) { result.Add(table); pending.Remove(table); }
        }
        return result;
    }
    public async Task<byte[]> ExportAsync(string password,CancellationToken token)
    {
        BackupEncryption.ValidatePassword(password);
        if(await db.ProvisioningJobs.AnyAsync(x=>x.Status==ProvisioningJobStatus.Queued || x.Status==ProvisioningJobStatus.Running,token))
            throw new InvalidDataException("Wait for provisioning jobs to finish before exporting a restorable backup.");
        var key=configuration["PANEL_CREDENTIAL_ENCRYPTION_KEY"] ?? throw new InvalidDataException("Configure the panel credential encryption key before exporting.");
        var migrations=(await db.Database.GetAppliedMigrationsAsync(token)).ToArray();
        await using var connection=new SqlConnection(configuration.GetConnectionString("DefaultConnection"));
        await connection.OpenAsync(token);
        await using var transaction=(SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable,token);
        var tables=new List<BackupTable>(); long estimatedBytes=0;
        foreach(var name in OrderedTables())
        {
            using var command=new SqlCommand($"SELECT * FROM {Q(name)} WITH (TABLOCK, HOLDLOCK)",connection,transaction) { CommandTimeout=120 };
            await using var reader=await command.ExecuteReaderAsync(token);
            var columns=Enumerable.Range(0,reader.FieldCount).Select(reader.GetName).ToArray();
            var rows=new List<JsonElement[]>();
            while(await reader.ReadAsync(token))
            {
                var row=new JsonElement[reader.FieldCount];
                for(var i=0;i<row.Length;i++) row[i]=JsonSerializer.SerializeToElement(reader.IsDBNull(i)?null:reader.GetValue(i));
                estimatedBytes+=row.Sum(x=>(long)x.GetRawText().Length*2+8);
                if(estimatedBytes>BackupEncryption.MaxBytes/2) throw new InvalidDataException("Database is too large for a panel download. Use SQL Server native backup.");
                rows.Add(row);
            }
            tables.Add(new(name,columns,rows));
        }
        await transaction.CommitAsync(token);
        var data=JsonSerializer.SerializeToUtf8Bytes(new PanelBackup(1,DateTimeOffset.UtcNow,migrations,key,configuration["PANEL_CREDENTIAL_ENCRYPTION_KEY_ID"]??"env-v1",tables));
        try { return BackupEncryption.Encrypt(data,password); }
        finally { CryptographicOperations.ZeroMemory(data); }
    }
    public PanelBackup Read(byte[] archive,string password)
    {
        var data=BackupEncryption.Decrypt(archive,password);
        try { return JsonSerializer.Deserialize<PanelBackup>(data) ?? throw new InvalidDataException("Empty backup."); }
        catch(JsonException) { throw new InvalidDataException("Invalid backup contents."); }
        finally { CryptographicOperations.ZeroMemory(data); }
    }
    public static void ValidateContents(PanelBackup backup)
    {
        if(backup.Version!=1 || backup.Tables is null || backup.Migrations is null || backup.CredentialKey is null || backup.Tables.Any(x=>x is null)) throw new InvalidDataException("Unsupported backup format.");
        try { if(Convert.FromBase64String(backup.CredentialKey).Length!=32) throw new FormatException(); }
        catch(FormatException) { throw new InvalidDataException("Invalid credential key in backup."); }
        if(backup.Tables.Select(x=>x.Name).Distinct().Count()!=backup.Tables.Count) throw new InvalidDataException("Duplicate backup table.");
        foreach(var table in backup.Tables)
            if(table.Columns is null || table.Rows is null || table.Columns.Distinct().Count()!=table.Columns.Length || table.Rows.Any(x=>x is null || x.Length!=table.Columns.Length)) throw new InvalidDataException("Invalid table data.");
        string? Cell(BackupTable t, JsonElement[] row,string column)
        {
            var index=Array.IndexOf(t.Columns,column);
            if(index<0) throw new InvalidDataException("Required backup column is missing.");
            return row[index].ValueKind==JsonValueKind.String?row[index].GetString():null;
        }
        var users=backup.Tables.SingleOrDefault(x=>x.Name=="AspNetUsers");
        var roles=backup.Tables.SingleOrDefault(x=>x.Name=="AspNetRoles");
        var memberships=backup.Tables.SingleOrDefault(x=>x.Name=="AspNetUserRoles");
        if(users is null || roles is null || memberships is null) throw new InvalidDataException("Backup is missing user accounts.");
        var admins=roles.Rows.Where(x=>Cell(roles,x,"Name")=="Administrators").Select(x=>Cell(roles,x,"Id")).ToHashSet();
        var adminUsers=memberships.Rows.Where(x=>admins.Contains(Cell(memberships,x,"RoleId"))).Select(x=>Cell(memberships,x,"UserId")).ToHashSet();
        if(!users.Rows.Any(x=>adminUsers.Contains(Cell(users,x,"Id")) && !string.IsNullOrWhiteSpace(Cell(users,x,"PasswordHash")))) throw new InvalidDataException("Backup must contain an administrator with a password.");
        var jobs=backup.Tables.SingleOrDefault(x=>x.Name=="ProvisioningJobs");
        if(jobs is not null && jobs.Rows.Any(x=>Cell(jobs,x,"Status") is "Queued" or "Running")) throw new InvalidDataException("Backup contains unfinished provisioning jobs.");
    }
    public async Task<BackupPreview> ValidateAsync(PanelBackup backup,CancellationToken token)
    {
        ValidateContents(backup);
        var tables=OrderedTables();
        if(backup.Tables.Count!=tables.Count || !backup.Tables.Select(x=>x.Name).Order().SequenceEqual(tables.Order())) throw new InvalidDataException("Backup table list does not match this panel version.");
        if(!backup.Migrations.SequenceEqual(await db.Database.GetAppliedMigrationsAsync(token))) throw new InvalidDataException("Install the same panel database version before restoring this backup.");
        foreach(var table in backup.Tables)
        {
            if(table.Columns is null || table.Rows is null || table.Columns.Distinct().Count()!=table.Columns.Length || table.Rows.Any(x=>x is null || x.Length!=table.Columns.Length)) throw new InvalidDataException("Invalid table data.");
        }
        return new(backup.CreatedAt,backup.Tables.Count,backup.Tables.Sum(x=>x.Rows.Count),backup.Tables.Single(x=>x.Name=="AspNetUsers").Rows.Count,backup.Tables.Single(x=>x.Name=="Projects").Rows.Count);
    }
    public async Task RestoreAsync(PanelBackup backup,string? actor,CancellationToken token)
    {
        await ValidateAsync(backup,token);
        var sourceVault=new DeploymentCredentialVault(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> {
            ["PANEL_CREDENTIAL_ENCRYPTION_KEY"]=backup.CredentialKey,["PANEL_CREDENTIAL_ENCRYPTION_KEY_ID"]=backup.CredentialKeyId }).Build());
        var ordered=OrderedTables();
        await using var connection=new SqlConnection(configuration.GetConnectionString("DefaultConnection"));
        await connection.OpenAsync(token);
        await using var transaction=(SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable,token);
        var data=new Dictionary<string,DataTable>();
        // Validate and convert every value before deleting anything. Table names come only from the EF model.
        foreach(var name in ordered)
        {
            using var command=new SqlCommand($"SELECT TOP (0) * FROM {Q(name)} WITH (TABLOCKX, HOLDLOCK)",connection,transaction);
            await using var reader=await command.ExecuteReaderAsync(token);
            var table=new DataTable(name);
            for(int i=0;i<reader.FieldCount;i++) table.Columns.Add(reader.GetName(i),reader.GetFieldType(i));
            var source=backup.Tables.Single(x=>x.Name==name);
            if(!source.Columns.SequenceEqual(table.Columns.Cast<DataColumn>().Select(x=>x.ColumnName))) throw new InvalidDataException("Backup columns do not match the installed database.");
            foreach(var row in source.Rows)
            {
                var values=new object[row.Length];
                for(int i=0;i<row.Length;i++) values[i]=row[i].ValueKind==JsonValueKind.Null?DBNull.Value:row[i].Deserialize(table.Columns[i].DataType)!;
                table.Rows.Add(values);
            }
            data.Add(name,table);
        }
        if(data["ProvisioningJobs"].Rows.Cast<DataRow>().Any(x=>x["Status"].ToString() is "Running" or "Queued")) throw new InvalidDataException("Backup contains unfinished provisioning jobs. Export after jobs finish.");
        using(var busy=new SqlCommand("SELECT COUNT(*) FROM ProvisioningJobs WHERE Status IN ('Running','Queued')",connection,transaction))
            if(Convert.ToInt32(await busy.ExecuteScalarAsync(token))>0) throw new InvalidDataException("Wait for current provisioning jobs to finish before restoring.");
        foreach(DataRow row in data["DeploymentCredentials"].Rows)
        {
            var credential=new DeploymentCredential { ProjectId=(Guid)row["ProjectId"],Kind=(string)row["Kind"],KeyId=(string)row["KeyId"],Ciphertext=(byte[])row["Ciphertext"],Nonce=(byte[])row["Nonce"],AuthenticationTag=(byte[])row["AuthenticationTag"] };
            var updated=vault.Protect(credential.ProjectId,credential.Kind,sourceVault.Reveal(credential));
            row["KeyId"]=updated.KeyId; row["Ciphertext"]=updated.Ciphertext; row["Nonce"]=updated.Nonce; row["AuthenticationTag"]=updated.AuthenticationTag;
        }
        foreach(DataRow row in data["EmailAlertConfigurations"].Rows)
        {
            if(row["ProtectedPassword"] is string encrypted)
            {
                var old=JsonSerializer.Deserialize<DeploymentCredential>(encrypted)!;
                row["ProtectedPassword"]=JsonSerializer.Serialize(vault.Protect(Guid.Empty,"smtp.password",sourceVault.Reveal(old)));
            }
            row["Enabled"]=false; // Administrator explicitly enables delivery on the restored host.
        }
        foreach(DataRow row in data["AspNetUsers"].Rows) row["SecurityStamp"]=Guid.NewGuid().ToString();
        foreach(var name in ordered.AsEnumerable().Reverse())
        {
            using var command=new SqlCommand($"DELETE FROM {Q(name)}",connection,transaction) { CommandTimeout=120 };
            await command.ExecuteNonQueryAsync(token);
        }
        foreach(var name in ordered)
        {
            using var copy=new SqlBulkCopy(connection,SqlBulkCopyOptions.KeepIdentity|SqlBulkCopyOptions.KeepNulls|SqlBulkCopyOptions.CheckConstraints,transaction) { DestinationTableName=Q(name),BulkCopyTimeout=120 };
            foreach(DataColumn column in data[name].Columns) copy.ColumnMappings.Add(column.ColumnName,column.ColumnName);
            await copy.WriteToServerAsync(data[name],token);
        }
        using(var audit=new SqlCommand("INSERT INTO AuditLogs (Id,ActorUserId,Action,EntityType,OccurredAt,SafeDetails) VALUES (@id,@actor,'PanelRestored','Panel',@at,'Encrypted panel backup restored; email delivery disabled pending review.')",connection,transaction))
        {
            audit.Parameters.AddWithValue("@id",Guid.NewGuid()); audit.Parameters.AddWithValue("@actor",(object?)actor??DBNull.Value); audit.Parameters.AddWithValue("@at",DateTimeOffset.UtcNow);
            await audit.ExecuteNonQueryAsync(token);
        }
        await transaction.CommitAsync(token);
        db.ChangeTracker.Clear();
    }
}
