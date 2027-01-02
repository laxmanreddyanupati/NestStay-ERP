using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;

namespace NestStay.Api.Common;

// Protects password and activation links with a key derived from the signing key, so a link still works after the
// API restarts or when another instance receives it. In-memory keys broke every outstanding link on each restart.
public sealed class StableProtection : IDataProtectionProvider, IDataProtector
{
    const int NonceSize = 12, TagSize = 16;
    readonly byte[] key;

    public StableProtection(string signingKey) => key = HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(signingKey), 32, info: "neststay-protection-v1"u8.ToArray());
    StableProtection(byte[] parent, string purpose) => key = HKDF.DeriveKey(HashAlgorithmName.SHA256, parent, 32, info: Encoding.UTF8.GetBytes(purpose));

    public IDataProtector CreateProtector(string purpose) => new StableProtection(key, purpose);

    public byte[] Protect(byte[] plaintext)
    {
        var result = new byte[NonceSize + TagSize + plaintext.Length];
        var nonce = result.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plaintext, result.AsSpan(NonceSize + TagSize), result.AsSpan(NonceSize, TagSize));
        return result;
    }

    public byte[] Unprotect(byte[] protectedData)
    {
        if (protectedData.Length < NonceSize + TagSize) throw new CryptographicException("Invalid protected data.");
        var result = new byte[protectedData.Length - NonceSize - TagSize];
        using var aes = new AesGcm(key, TagSize);
        // Throws when the data was altered or protected with another key.
        aes.Decrypt(protectedData.AsSpan(0, NonceSize), protectedData.AsSpan(NonceSize + TagSize), protectedData.AsSpan(NonceSize, TagSize), result);
        return result;
    }
}
