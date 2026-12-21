using System.Security.Cryptography;
namespace VpsDeploymentPanel.Web.Services;
public sealed class RestoreStaging
{
    private readonly Dictionary<string,(string User,byte[] Archive,DateTimeOffset Expires)> entries=[];
    public string Add(string user,byte[] archive)
    {
        lock(entries)
        {
            foreach(var key in entries.Where(x=>x.Value.Expires<DateTimeOffset.UtcNow || x.Value.User==user).Select(x=>x.Key).ToArray()) entries.Remove(key);
            if(entries.Count>=2) throw new InvalidDataException("Other restores are being previewed. Try again in 15 minutes.");
            var id=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            entries[id]=(user,archive,DateTimeOffset.UtcNow.AddMinutes(15)); return id;
        }
    }
    public byte[] Get(string user,string id)
    {
        lock(entries)
        {
            if(string.IsNullOrEmpty(id) || !entries.TryGetValue(id,out var entry) || entry.User!=user || entry.Expires<DateTimeOffset.UtcNow) throw new InvalidDataException("Restore preview expired. Upload the backup again.");
            return entry.Archive;
        }
    }
    public void Remove(string id) { lock(entries) entries.Remove(id); }
}
