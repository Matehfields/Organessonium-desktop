using System.Security.Cryptography;

namespace Organessonium.Services;

internal static class LocalDataProtection
{
#if ELECTRON
    private static ReadOnlySpan<byte> Magic => "ORGLOCAL1"u8;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private static int HeaderSize => Magic.Length + NonceSize + TagSize;
    private static byte[]? _key;

    internal static void InitializePortableKey(byte[] key)
    {
        if (OperatingSystem.IsWindows() || key.Length != 32 || Interlocked.CompareExchange(ref _key, key, null) != null)
            throw new CryptographicException("Chave de proteção local inválida.");
    }

    private static AesGcm CreateCipher() => new(_key ?? throw new CryptographicException("Chave local indisponível."), TagSize);
#endif

    internal static byte[] Protect(byte[] bytes, byte[]? purpose)
    {
#if ELECTRON
        if (!OperatingSystem.IsWindows())
        {
            var output = new byte[checked(HeaderSize + bytes.Length)];
            Magic.CopyTo(output);
            var nonce = output.AsSpan(Magic.Length, NonceSize);
            RandomNumberGenerator.Fill(nonce);
            using var cipher = CreateCipher();
            cipher.Encrypt(nonce, bytes, output.AsSpan(HeaderSize), output.AsSpan(Magic.Length + NonceSize, TagSize), purpose);
            return output;
        }
#endif
        return ProtectedData.Protect(bytes, purpose, DataProtectionScope.CurrentUser);
    }

    internal static byte[] Unprotect(byte[] bytes, byte[]? purpose)
    {
#if ELECTRON
        if (!OperatingSystem.IsWindows())
        {
            if (bytes.Length < HeaderSize || !bytes.AsSpan().StartsWith(Magic))
                throw new CryptographicException("Formato de proteção local inválido.");
            var output = new byte[bytes.Length - HeaderSize];
            using var cipher = CreateCipher();
            cipher.Decrypt(bytes.AsSpan(Magic.Length, NonceSize), bytes.AsSpan(HeaderSize),
                bytes.AsSpan(Magic.Length + NonceSize, TagSize), output, purpose);
            return output;
        }
#endif
        return ProtectedData.Unprotect(bytes, purpose, DataProtectionScope.CurrentUser);
    }
}
