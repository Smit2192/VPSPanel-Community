using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using VpsDeploymentPanel.Web.Models;

namespace VpsDeploymentPanel.Web.Services;

public sealed class DeploymentCredentialVault(IConfiguration configuration)
{
    private const int KeyLength = 32;
    private const int NonceLength = 12;
    private const int TagLength = 16;
    private readonly string _keyId = configuration["PANEL_CREDENTIAL_ENCRYPTION_KEY_ID"] ?? "env-v1";

    public DeploymentCredential Protect(Guid projectId, string kind, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentNullException.ThrowIfNull(value);
        var key = GetKey();
        var nonce = RandomNumberGenerator.GetBytes(NonceLength);
        var plaintext = Encoding.UTF8.GetBytes(value);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagLength];
        try
        {
            using var aes = new AesGcm(key, TagLength);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, AssociatedData(projectId, kind, _keyId));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plaintext);
        }
        return new DeploymentCredential
        {
            ProjectId = projectId,
            Kind = kind,
            KeyId = _keyId,
            Ciphertext = ciphertext,
            Nonce = nonce,
            AuthenticationTag = tag
        };
    }

    public string Reveal(DeploymentCredential credential)
    {
        if (!string.Equals(credential.KeyId, _keyId, StringComparison.Ordinal))
            throw new InvalidOperationException($"No encryption key is configured for credential key id '{credential.KeyId}'.");
        var key = GetKey();
        var plaintext = new byte[credential.Ciphertext.Length];
        try
        {
            using var aes = new AesGcm(key, TagLength);
            aes.Decrypt(credential.Nonce, credential.Ciphertext, credential.AuthenticationTag, plaintext, AssociatedData(credential.ProjectId, credential.Kind, credential.KeyId));
            return Encoding.UTF8.GetString(plaintext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private byte[] GetKey()
    {
        var encoded = configuration["PANEL_CREDENTIAL_ENCRYPTION_KEY"];
        if (string.IsNullOrWhiteSpace(encoded))
            throw new InvalidOperationException("PANEL_CREDENTIAL_ENCRYPTION_KEY must be configured before project FTP credentials can be created or revealed.");
        byte[] key;
        try { key = Convert.FromBase64String(encoded); }
        catch (FormatException ex) { throw new InvalidOperationException("PANEL_CREDENTIAL_ENCRYPTION_KEY must be a base64-encoded 256-bit key.", ex); }
        if (key.Length != KeyLength)
        {
            CryptographicOperations.ZeroMemory(key);
            throw new InvalidOperationException("PANEL_CREDENTIAL_ENCRYPTION_KEY must decode to exactly 32 bytes.");
        }
        return key;
    }

    private static byte[] AssociatedData(Guid projectId, string kind, string keyId) => Encoding.UTF8.GetBytes($"{projectId:D}:{kind}:{keyId}");
}
