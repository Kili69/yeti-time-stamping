using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Macs;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

namespace Yeti.TimeStamping.ClockMonitor;

/// <summary>
/// AES-SIV-CMAC-256 (RFC 5297) authenticated encryption, the AEAD algorithm (ID 15) that NTS (RFC 8915) uses to
/// protect NTP packets and to carry cookies.
/// </summary>
/// <remarks>
/// SIV derives a synthetic IV (the 16-byte tag) from the plaintext and associated data with S2V (CMAC-based), then
/// encrypts with AES-CTR using that tag as IV. The 32-byte key is split: the first 16 bytes key the CMAC, the last
/// 16 bytes key the CTR encryption. Output format is tag (16 bytes) followed by the ciphertext. Note that NTS passes
/// the NTP packet bytes and the nonce as associated data components.
/// RFC 5297 S2V/CTR composition; AES and CMAC are provided by Bouncy Castle.
/// </remarks>
public static class NtsAesSiv
{
    /// <summary>
    /// Encrypts and authenticates <paramref name="plaintext"/>.
    /// </summary>
    /// <param name="key">The 32-byte AES-SIV-CMAC-256 key.</param>
    /// <param name="plaintext">Data to encrypt; may be empty (then the result is only the tag).</param>
    /// <param name="associatedData">Components that are authenticated but not encrypted, in order (at most 126).</param>
    /// <returns>The 16-byte tag followed by the ciphertext (same length as <paramref name="plaintext"/>).</returns>
    /// <exception cref="ArgumentException">The key is not 32 bytes or there are more than 126 associated data components.</exception>
    public static byte[] Encrypt(byte[] key, byte[] plaintext, params byte[][] associatedData)
    {
        ValidateKey(key, associatedData.Length);
        var tag = ComputeTag(key, plaintext, associatedData);
        var result = new byte[16 + plaintext.Length];
        tag.CopyTo(result, 0);
        Transform(key, tag, plaintext).CopyTo(result, 16);
        return result;
    }

    /// <summary>
    /// Verifies and decrypts a ciphertext produced by <see cref="Encrypt"/>.
    /// </summary>
    /// <param name="key">The 32-byte AES-SIV-CMAC-256 key.</param>
    /// <param name="ciphertext">The 16-byte tag followed by the encrypted data.</param>
    /// <param name="associatedData">The same associated data components, in the same order, that were used for encryption.</param>
    /// <returns>The plaintext.</returns>
    /// <exception cref="ArgumentException">The key is not 32 bytes or there are more than 126 associated data components.</exception>
    /// <exception cref="ClockMeasurementException">The input is shorter than the tag or authentication fails.</exception>
    public static byte[] Decrypt(byte[] key, byte[] ciphertext, params byte[][] associatedData)
    {
        ValidateKey(key, associatedData.Length);
        if (ciphertext.Length < 16)
            throw new ClockMeasurementException("NTS ciphertext is shorter than its authentication tag.");
        var tag = ciphertext[..16];
        // SIV: decrypt first (the tag is the CTR IV), then recompute the tag over the plaintext and compare.
        var plaintext = Transform(key, tag, ciphertext[16..]);
        var expected = ComputeTag(key, plaintext, associatedData);
        // Constant-time comparison avoids leaking how many tag bytes matched.
        if (!CryptographicOperations.FixedTimeEquals(tag, expected))
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw new ClockMeasurementException("NTS response authentication failed.");
        }
        return plaintext;
    }

    /// <summary>Checks the key length and the associated data component limit.</summary>
    /// <param name="key">The key to check (must be 32 bytes).</param>
    /// <param name="components">Number of associated data components (at most 126).</param>
    /// <exception cref="ArgumentException">A limit is violated.</exception>
    private static void ValidateKey(byte[] key, int components)
    {
        if (key.Length != 32 || components > 126)
            throw new ArgumentException("AES-SIV-CMAC-256 requires a 32-byte key and at most 126 associated data components.");
    }

    /// <summary>
    /// Computes the synthetic IV / authentication tag with S2V (RFC 5297 section 2.4).
    /// </summary>
    /// <param name="key">The full 32-byte key; the first 16 bytes are used for CMAC.</param>
    /// <param name="plaintext">The data being protected (the last S2V input).</param>
    /// <param name="associatedData">The preceding S2V inputs.</param>
    /// <returns>The 16-byte tag.</returns>
    private static byte[] ComputeTag(byte[] key, byte[] plaintext, byte[][] associatedData)
    {
        var mac = new CMac(new AesEngine());
        mac.Init(new KeyParameter(key, 0, 16));
        byte[] Digest(byte[] input)
        {
            mac.BlockUpdate(input, 0, input.Length);
            var output = new byte[16];
            mac.DoFinal(output, 0);
            return output;
        }
        var state = Digest(new byte[16]);
        foreach (var component in associatedData)
        {
            Double(state);
            Xor(state, Digest(component));
        }
        // S2V final step: with 16 or more plaintext bytes, XOR the state into the last 16 bytes (xorend);
        // otherwise double the state and XOR it into the plaintext padded with 0x80 and zeros.
        if (plaintext.Length >= 16)
        {
            var input = plaintext.ToArray();
            Xor(input.AsSpan(input.Length - 16), state);
            return Digest(input);
        }
        Double(state);
        var padded = new byte[16];
        plaintext.CopyTo(padded, 0);
        padded[plaintext.Length] = 0x80;
        Xor(padded, state);
        return Digest(padded);
    }

    /// <summary>
    /// Applies the AES-CTR keystream; encryption and decryption are the same operation.
    /// </summary>
    /// <param name="key">The full 32-byte key; the last 16 bytes are used for CTR.</param>
    /// <param name="tag">The SIV tag, which provides the initial counter block.</param>
    /// <param name="input">The data to transform.</param>
    /// <returns>The transformed data, same length as <paramref name="input"/>.</returns>
    private static byte[] Transform(byte[] key, byte[] tag, byte[] input)
    {
        var counter = tag.ToArray();
        // RFC 5297 section 2.5: clear bit 31 and bit 63 of the tag to form the initial counter (allows 32/64-bit counter implementations).
        counter[8] &= 0x7f;
        counter[12] &= 0x7f;
        var cipher = new SicBlockCipher(new AesEngine());
        cipher.Init(true, new ParametersWithIV(new KeyParameter(key, 16, 16), counter));
        // Process whole blocks, then cut the result back to the input length.
        var padded = new byte[(input.Length + 15) / 16 * 16];
        input.CopyTo(padded, 0);
        var output = new byte[padded.Length];
        for (var offset = 0; offset < padded.Length; offset += 16)
            cipher.ProcessBlock(padded, offset, output, offset);
        return output[..input.Length];
    }

    /// <summary>Doubles a 128-bit block in GF(2^128) in place (shift left by one; reduce with 0x87 if the top bit was set).</summary>
    /// <param name="block">The 16-byte block.</param>
    private static void Double(Span<byte> block)
    {
        var carry = block[0] >> 7;
        for (var index = 0; index < 15; index++)
            block[index] = (byte)((block[index] << 1) | (block[index + 1] >> 7));
        block[15] = (byte)((block[15] << 1) ^ (carry * 0x87));
    }

    /// <summary>XORs <paramref name="right"/> into the start of <paramref name="left"/> in place.</summary>
    /// <param name="left">The buffer that is modified; must be at least as long as <paramref name="right"/>.</param>
    /// <param name="right">The bytes to XOR in.</param>
    private static void Xor(Span<byte> left, ReadOnlySpan<byte> right)
    {
        for (var index = 0; index < right.Length; index++)
            left[index] ^= right[index];
    }
}
