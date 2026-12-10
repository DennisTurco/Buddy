using System.Security.Cryptography;
using System.Text;

namespace Buddy.Core;

/// <summary>
/// A backup locked with a password (".buddybackup"): the zip encrypted with AES-GCM, the key derived from the password
/// with PBKDF2-SHA256. The journal and the notes about colleagues travel in it, so a copy left on a USB key or a shared
/// drive must not be readable. A lost password cannot be recovered.
/// </summary>
public static class BackupCrypto
{
    public const string Extension = ".buddybackup";

    private static readonly byte[] Magic = "BUDDYBK1"u8.ToArray();
    private const int Iterations = 600_000;
    private const int SaltSize = 16;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    /// <summary>Whether <paramref name="path"/> is a locked backup (by its first bytes, not its name).</summary>
    public static bool IsEncrypted(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var head = new byte[Magic.Length];
            return stream.Read(head) == head.Length && head.AsSpan().SequenceEqual(Magic);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Encrypts <paramref name="zipPath"/> into <paramref name="target"/> (replaced when it exists).</summary>
    public static void Encrypt(string zipPath, string target, string password)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        var plain = File.ReadAllBytes(zipPath);
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var cipher = new byte[plain.Length];
        var tag = new byte[TagSize];
        using (var aes = new AesGcm(Key(password, salt), TagSize))
        {
            aes.Encrypt(nonce, plain, cipher, tag, Magic);
        }

        var temporary = target + ".tmp";
        using (var output = File.Create(temporary))
        {
            output.Write(Magic);
            output.Write(salt);
            output.Write(nonce);
            output.Write(tag);
            output.Write(cipher);
        }

        File.Move(temporary, target, overwrite: true);
    }

    /// <summary>The zip inside a locked backup; <see cref="CryptographicException"/> when the password is wrong or the file damaged.</summary>
    public static byte[] Decrypt(string path, string password)
    {
        var data = File.ReadAllBytes(path);
        var header = Magic.Length + SaltSize + NonceSize + TagSize;
        if (data.Length < header || !data.AsSpan(0, Magic.Length).SequenceEqual(Magic))
        {
            throw new CryptographicException("Non è un backup protetto da password.");
        }

        var salt = data.AsSpan(Magic.Length, SaltSize);
        var nonce = data.AsSpan(Magic.Length + SaltSize, NonceSize);
        var tag = data.AsSpan(Magic.Length + SaltSize + NonceSize, TagSize);
        var cipher = data.AsSpan(header);
        var plain = new byte[cipher.Length];
        using var aes = new AesGcm(Key(password, salt.ToArray()), TagSize);
        aes.Decrypt(nonce, cipher, tag, plain, Magic);
        return plain;
    }

    private static byte[] Key(string password, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, Iterations, HashAlgorithmName.SHA256, 32);
}
