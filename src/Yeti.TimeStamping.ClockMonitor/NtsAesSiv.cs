using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Macs;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

namespace Yeti.TimeStamping.ClockMonitor;

// RFC 5297 S2V/CTR composition; AES and CMAC are provided by Bouncy Castle.
public static class NtsAesSiv
{
    public static byte[] Encrypt(byte[] key, byte[] plaintext, params byte[][] associatedData)
    {
        ValidateKey(key, associatedData.Length);
        var tag = ComputeTag(key, plaintext, associatedData);
        var result = new byte[16 + plaintext.Length];
        tag.CopyTo(result, 0);
        Transform(key, tag, plaintext).CopyTo(result, 16);
        return result;
    }

    public static byte[] Decrypt(byte[] key, byte[] ciphertext, params byte[][] associatedData)
    {
        ValidateKey(key, associatedData.Length);
        if (ciphertext.Length < 16)
            throw new ClockMeasurementException("NTS ciphertext is shorter than its authentication tag.");
        var tag = ciphertext[..16];
        var plaintext = Transform(key, tag, ciphertext[16..]);
        var expected = ComputeTag(key, plaintext, associatedData);
        if (!CryptographicOperations.FixedTimeEquals(tag, expected))
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw new ClockMeasurementException("NTS response authentication failed.");
        }
        return plaintext;
    }

    private static void ValidateKey(byte[] key, int components)
    {
        if (key.Length != 32 || components > 126)
            throw new ArgumentException("AES-SIV-CMAC-256 requires a 32-byte key and at most 126 associated data components.");
    }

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

    private static byte[] Transform(byte[] key, byte[] tag, byte[] input)
    {
        var counter = tag.ToArray();
        counter[8] &= 0x7f;
        counter[12] &= 0x7f;
        var cipher = new SicBlockCipher(new AesEngine());
        cipher.Init(true, new ParametersWithIV(new KeyParameter(key, 16, 16), counter));
        var padded = new byte[(input.Length + 15) / 16 * 16];
        input.CopyTo(padded, 0);
        var output = new byte[padded.Length];
        for (var offset = 0; offset < padded.Length; offset += 16)
            cipher.ProcessBlock(padded, offset, output, offset);
        return output[..input.Length];
    }

    private static void Double(Span<byte> block)
    {
        var carry = block[0] >> 7;
        for (var index = 0; index < 15; index++)
            block[index] = (byte)((block[index] << 1) | (block[index + 1] >> 7));
        block[15] = (byte)((block[15] << 1) ^ (carry * 0x87));
    }

    private static void Xor(Span<byte> left, ReadOnlySpan<byte> right)
    {
        for (var index = 0; index < right.Length; index++)
            left[index] ^= right[index];
    }
}
