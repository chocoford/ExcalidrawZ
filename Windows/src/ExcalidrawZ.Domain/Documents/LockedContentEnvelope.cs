using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ExcalidrawZ.Domain.Documents;

/// <summary>The version-1 EDZENC format used by the macOS client.</summary>
public static class LockedContentEnvelope
{
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private sealed record Kdf(string Algorithm, string Salt, int OutputBytes);
    private sealed record Sealed(string Nonce, string Ciphertext, string Tag);
    private sealed record Envelope(string Magic, int Version, string ContentType, string ContentID, string Algorithm, Kdf RecoveryKeyDerivation, Sealed RecoveryWrappedFileKey, Sealed Payload);
    public sealed record Identity(string ContentType, string ContentId);

    public static string GenerateRecoveryKey() => FormatRecoveryKey(RandomNumberGenerator.GetBytes(20));

    public static string FormatRecoveryKey(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != 20) throw new ArgumentException("A recovery key contains 20 bytes.", nameof(bytes));
        StringBuilder text = new("EDZ2"); uint buffer = 0; int bits = 0, count = 0;
        foreach (byte value in bytes)
        {
            buffer = (buffer << 8) | value; bits += 8;
            while (bits >= 5)
            {
                bits -= 5; if (count++ % 4 == 0) text.Append('-'); text.Append(Alphabet[(int)(buffer >> bits) & 31]);
            }
        }
        return text.ToString();
    }

    public static byte[] ParseRecoveryKey(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string compact = new(text.ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());
        if (compact.Length != 36 || !compact.StartsWith("EDZ2", StringComparison.Ordinal))
            throw new FormatException("Paste the complete EDZ2 recovery key.");
        byte[] bytes = new byte[20]; uint buffer = 0; int bits = 0, offset = 0;
        foreach (char character in compact.AsSpan(4))
        {
            char normalized = character switch { 'O' => '0', 'I' or 'L' => '1', _ => character };
            int value = Alphabet.IndexOf(normalized);
            if (value < 0) throw new FormatException("The recovery key contains an invalid character.");
            buffer = (buffer << 5) | (uint)value; bits += 5;
            if (bits >= 8) { bits -= 8; bytes[offset++] = (byte)(buffer >> bits); }
        }
        return bytes;
    }

    public static bool IsLocked(ReadOnlySpan<byte> bytes)
    {
        try
        {
            Utf8JsonReader reader = new(bytes);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return false;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                if (reader.TokenType != JsonTokenType.PropertyName) return false;
                bool magic = reader.ValueTextEquals("magic"); if (!reader.Read()) return false;
                if (magic) return reader.TokenType == JsonTokenType.String && reader.ValueTextEquals("EDZENC");
                reader.Skip();
            }
            return false;
        }
        catch (JsonException) { return false; }
    }

    public static Identity Inspect(ReadOnlySpan<byte> bytes)
    {
        var envelope = Read(bytes); return new(envelope.ContentType, envelope.ContentID);
    }

    public static byte[] Encrypt(ReadOnlySpan<byte> plaintext, string recoveryKey, string contentType, string contentId)
    {
        byte[] fileKey = RandomNumberGenerator.GetBytes(32), salt = RandomNumberGenerator.GetBytes(32);
        byte[] recovery = ParseRecoveryKey(recoveryKey);
        byte[] wrappingKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, recovery, 32, salt, "ExcalidrawZ locked content recovery v1"u8.ToArray());
        try
        {
            Envelope envelope = new("EDZENC", 1, contentType, contentId, "AES-GCM-256", new("HKDF-SHA256", Convert.ToBase64String(salt), 32),
                Seal(fileKey, wrappingKey, Aad("recoveryWrappedFileKey", contentType, contentId)), Seal(plaintext, fileKey, Aad("payload", contentType, contentId)));
            byte[] encoded = JsonSerializer.SerializeToUtf8Bytes(envelope, Options);
            byte[] verified = Decrypt(encoded, recoveryKey, contentType, contentId);
            try { if (!CryptographicOperations.FixedTimeEquals(plaintext, verified)) throw new CryptographicException("Recovery verification failed."); }
            finally { CryptographicOperations.ZeroMemory(verified); }
            return encoded;
        }
        finally { CryptographicOperations.ZeroMemory(fileKey); CryptographicOperations.ZeroMemory(wrappingKey); CryptographicOperations.ZeroMemory(recovery); }
    }

    public static byte[] Decrypt(ReadOnlySpan<byte> bytes, string recoveryKey, string? expectedType = null, string? expectedId = null)
    {
        Envelope envelope = Read(bytes);
        if (expectedType is not null && expectedType != envelope.ContentType || expectedId is not null && expectedId != envelope.ContentID)
            throw new CryptographicException("The encrypted content belongs to a different drawing.");
        byte[] recovery = ParseRecoveryKey(recoveryKey);
        byte[] wrappingKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, recovery, 32,
            Convert.FromBase64String(envelope.RecoveryKeyDerivation.Salt), "ExcalidrawZ locked content recovery v1"u8.ToArray());
        byte[]? key = null;
        try
        {
            key = Open(envelope.RecoveryWrappedFileKey, wrappingKey, Aad("recoveryWrappedFileKey", envelope.ContentType, envelope.ContentID));
            if (key.Length != 32) throw new CryptographicException("The wrapped content key is invalid.");
            return Open(envelope.Payload, key, Aad("payload", envelope.ContentType, envelope.ContentID));
        }
        finally { CryptographicOperations.ZeroMemory(recovery); CryptographicOperations.ZeroMemory(wrappingKey); if (key is not null) CryptographicOperations.ZeroMemory(key); }
    }

    public static byte[] Rewrap(ReadOnlySpan<byte> bytes, string oldRecoveryKey, string newRecoveryKey)
    {
        Envelope envelope = Read(bytes);
        byte[] oldRaw = ParseRecoveryKey(oldRecoveryKey), newRaw = ParseRecoveryKey(newRecoveryKey);
        byte[] oldWrapping = HKDF.DeriveKey(HashAlgorithmName.SHA256, oldRaw, 32, Convert.FromBase64String(envelope.RecoveryKeyDerivation.Salt), "ExcalidrawZ locked content recovery v1"u8.ToArray());
        byte[] salt = RandomNumberGenerator.GetBytes(32), newWrapping = HKDF.DeriveKey(HashAlgorithmName.SHA256, newRaw, 32, salt, "ExcalidrawZ locked content recovery v1"u8.ToArray());
        byte[]? fileKey = null;
        try
        {
            fileKey = Open(envelope.RecoveryWrappedFileKey, oldWrapping, Aad("recoveryWrappedFileKey", envelope.ContentType, envelope.ContentID));
            if (fileKey.Length != 32) throw new CryptographicException("The wrapped content key is invalid.");
            // Authenticate the original payload before changing its recovery wrapper.
            byte[] verified = Open(envelope.Payload, fileKey, Aad("payload", envelope.ContentType, envelope.ContentID)); CryptographicOperations.ZeroMemory(verified);
            var replaced = envelope with { RecoveryKeyDerivation = new("HKDF-SHA256", Convert.ToBase64String(salt), 32), RecoveryWrappedFileKey = Seal(fileKey, newWrapping, Aad("recoveryWrappedFileKey", envelope.ContentType, envelope.ContentID)) };
            return JsonSerializer.SerializeToUtf8Bytes(replaced, Options);
        }
        finally
        { CryptographicOperations.ZeroMemory(oldRaw); CryptographicOperations.ZeroMemory(newRaw); CryptographicOperations.ZeroMemory(oldWrapping); CryptographicOperations.ZeroMemory(newWrapping); if (fileKey is not null) CryptographicOperations.ZeroMemory(fileKey); }
    }

    private static Envelope Read(ReadOnlySpan<byte> bytes)
    {
        Envelope envelope;
        try { envelope = JsonSerializer.Deserialize<Envelope>(bytes, Options) ?? throw new InvalidDataException("Invalid encrypted content."); }
        catch (JsonException error) { throw new InvalidDataException("Invalid encrypted content.", error); }
        if (envelope.Magic != "EDZENC" || envelope.Version != 1 || envelope.Algorithm != "AES-GCM-256" ||
            envelope.RecoveryKeyDerivation is not { Algorithm: "HKDF-SHA256", OutputBytes: 32 } ||
            string.IsNullOrEmpty(envelope.ContentID) || string.IsNullOrEmpty(envelope.ContentType) ||
            !HasDecodedLength(envelope.RecoveryKeyDerivation.Salt, 32) ||
            !ValidSealed(envelope.RecoveryWrappedFileKey, 32) || !ValidSealed(envelope.Payload))
            throw new InvalidDataException("Unsupported or damaged encrypted content.");
        return envelope;
    }

    private static bool HasDecodedLength(string? text, int length) =>
        text is not null && System.Buffers.Text.Base64.IsValid(text.AsSpan(), out int actual) && actual == length;

    private static bool ValidSealed(Sealed? data, int? ciphertextLength = null) => data is not null &&
        HasDecodedLength(data.Nonce, 12) && HasDecodedLength(data.Tag, 16) && data.Ciphertext is not null &&
        System.Buffers.Text.Base64.IsValid(data.Ciphertext.AsSpan(), out int actual) && (ciphertextLength is null || actual == ciphertextLength);

    private static byte[] Aad(string kind, string type, string id) => Encoding.UTF8.GetBytes($"EDZENC|1|AES-GCM-256|{kind}|{type}|{id}");
    private static Sealed Seal(ReadOnlySpan<byte> bytes, byte[] key, byte[] aad)
    {
        byte[] nonce = RandomNumberGenerator.GetBytes(12), ciphertext = new byte[bytes.Length], tag = new byte[16];
        using AesGcm aes = new(key, 16); aes.Encrypt(nonce, bytes, ciphertext, tag, aad);
        return new(Convert.ToBase64String(nonce), Convert.ToBase64String(ciphertext), Convert.ToBase64String(tag));
    }
    private static byte[] Open(Sealed data, byte[] key, byte[] aad)
    {
        byte[] ciphertext = Convert.FromBase64String(data.Ciphertext), plaintext = new byte[ciphertext.Length];
        using AesGcm aes = new(key, 16);
        try { aes.Decrypt(Convert.FromBase64String(data.Nonce), ciphertext, Convert.FromBase64String(data.Tag), plaintext, aad); return plaintext; }
        catch { CryptographicOperations.ZeroMemory(plaintext); throw; }
    }
}
