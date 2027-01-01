using System.Numerics;
using System.Security.Cryptography;

namespace OneVOne.Photon;

/// <summary>
/// Photon's payload encryption: 768-bit Diffie-Hellman (Oakley group 1), SHA-256 of the shared secret, then AES-CBC with a zero IV.
/// It's weak by modern standards, but the client won't speak anything else.
/// </summary>
sealed class PhotonCipher
{
    static readonly BigInteger Prime = new(Convert.FromHexString(
        "FFFFFFFFFFFFFFFFC90FDAA22168C234C4C6628B80DC1CD129024E088A67CC74" +
        "020BBEA63B139B22514A08798E3404DDEF9519B3CD3A431B302B0A6DF25F1437" +
        "4FE1356D6D51C245E485B576625E7EC6F44C42E9A63A3620FFFFFFFFFFFFFFFF"), isUnsigned: true, isBigEndian: true);
    static readonly BigInteger Generator = 22;
    static readonly byte[] Iv = new byte[16];

    readonly Aes _aes = Aes.Create();

    public byte[] PublicKey { get; }

    public PhotonCipher(byte[] clientPublicKey)
    {
        var client = new BigInteger(clientPublicKey, isUnsigned: true, isBigEndian: true);
        if (client <= 1 || client >= Prime - 1) throw new FormatException("Bad Photon public key");
        var secret = new BigInteger(RandomNumberGenerator.GetBytes(20), isUnsigned: true);
        PublicKey = BigInteger.ModPow(Generator, secret, Prime).ToByteArray(isUnsigned: true, isBigEndian: true);
        _aes.Key = SHA256.HashData(BigInteger.ModPow(client, secret, Prime).ToByteArray(isUnsigned: true, isBigEndian: true));
    }

    public byte[] Encrypt(ReadOnlySpan<byte> data) => _aes.EncryptCbc(data, Iv);
    public byte[] Decrypt(ReadOnlySpan<byte> data) => _aes.DecryptCbc(data, Iv);
}
