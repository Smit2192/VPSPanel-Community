using System.Security.Cryptography;
using System.Text;
namespace VpsDeploymentPanel.Web.Services;
public static class BackupEncryption
{
    public const int MaxBytes = 128 * 1024 * 1024;
    private static readonly byte[] Header = "VPSBAK01"u8.ToArray();
    public static byte[] Encrypt(byte[] plaintext, string password)
    {
        ValidatePassword(password);
        if (plaintext.Length > MaxBytes - 52) throw new InvalidDataException("Panel backup exceeds the 128 MB download limit. Use a SQL Server native backup for larger databases.");
        var result = new byte[52 + plaintext.Length];
        Header.CopyTo(result,0);
        RandomNumberGenerator.Fill(result.AsSpan(8,16));
        RandomNumberGenerator.Fill(result.AsSpan(24,12));
        var key = Rfc2898DeriveBytes.Pbkdf2(password,result.AsSpan(8,16),600000,HashAlgorithmName.SHA256,32);
        try { using var aes=new AesGcm(key,16); aes.Encrypt(result.AsSpan(24,12),plaintext,result.AsSpan(52),result.AsSpan(36,16),Header); }
        finally { CryptographicOperations.ZeroMemory(key); }
        return result;
    }
    public static byte[] Decrypt(byte[] archive,string password)
    {
        ValidatePassword(password);
        if (archive.Length < 52 || archive.Length > MaxBytes || !archive.AsSpan(0,8).SequenceEqual(Header)) throw new InvalidDataException("This is not a supported VPS Panel backup.");
        var key=Rfc2898DeriveBytes.Pbkdf2(password,archive.AsSpan(8,16),600000,HashAlgorithmName.SHA256,32);
        var plaintext=new byte[archive.Length-52];
        try { using var aes=new AesGcm(key,16); aes.Decrypt(archive.AsSpan(24,12),archive.AsSpan(52),archive.AsSpan(36,16),plaintext,Header); return plaintext; }
        catch (CryptographicException) { CryptographicOperations.ZeroMemory(plaintext); throw new InvalidDataException("Incorrect backup password or damaged archive."); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
    public static void ValidatePassword(string password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < 14 || password.Length > 256) throw new InvalidDataException("Use a backup password between 14 and 256 characters.");
    }
}
