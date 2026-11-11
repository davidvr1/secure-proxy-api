using System.Security.Cryptography;
using System.Text;
using SecureProxy.Api.Common;
using SecureProxy.Api.Contracts;

namespace SecureProxy.Api.Security;

/// <summary>Secure key source abstraction. Keys never live in the database.</summary>
public interface IKeySource
{
    byte[] GetKey(string keyReference);
}

/// <summary>Reads base64 256-bit keys from configuration (user-secrets / env vars / secret manager provider).</summary>
public sealed class ConfigurationKeySource(IConfiguration configuration) : IKeySource
{
    public byte[] GetKey(string keyReference)
    {
        var b64 = configuration["ProxyKeys:" + keyReference];
        if (string.IsNullOrWhiteSpace(b64)) throw new KeyUnavailableException();
        try
        {
            var key = Convert.FromBase64String(b64);
            if (key.Length != 32) throw new KeyUnavailableException();
            return key;
        }
        catch (FormatException)
        {
            throw new KeyUnavailableException();
        }
    }
}

public static class AesGcmPayload
{
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int MaxCiphertext = 1_048_576;

    /// <summary>
    /// AES-256-GCM. The operation key is bound as associated data so a ciphertext cannot be replayed
    /// against a different operation. Throws CryptographicException / FormatException / ArgumentException on any problem.
    /// </summary>
    public static byte[] Decrypt(byte[] key, EncryptedPayload p, string associatedData)
    {
        if (p.Nonce is null || p.Ciphertext is null || p.Tag is null) throw new ArgumentException("Incomplete payload.");
        var nonce = Convert.FromBase64String(p.Nonce);
        var cipher = Convert.FromBase64String(p.Ciphertext);
        var tag = Convert.FromBase64String(p.Tag);
        if (nonce.Length != NonceSize || tag.Length != TagSize || cipher.Length == 0 || cipher.Length > MaxCiphertext)
            throw new ArgumentException("Invalid payload dimensions.");

        var plain = new byte[cipher.Length];
        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(nonce, cipher, tag, plain, Encoding.UTF8.GetBytes(associatedData));
        return plain;
    }
}
