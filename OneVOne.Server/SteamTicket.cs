using System.Buffers.Binary;
using System.Security.Cryptography;

namespace OneVOne;

/// <summary>
/// Reads the Steam ticket the game sends as its auth token. Steam signs the ownership part, so the Steam ID can be trusted without
/// calling Steam or needing a Web API key.
/// shortcut: the signature proves who the ticket was issued to, not that this is a fresh login, so a stolen ticket works until it expires.
/// Call ISteamUserAuth/AuthenticateUserTicket with a publisher key if this ever runs as a public service.
/// </summary>
static class SteamTicket
{
    const uint AppId = 2305790;
    const int SignatureLength = 128;

    static readonly byte[] SteamPublicKey = Convert.FromBase64String(
        "MIGdMA0GCSqGSIb3DQEBAQUAA4GLADCBhwKBgQDf7BrWLBBmLBc1OhSwfFkRf53T2Ct64+AVzRkeRuh7h3SiGEYxqQMUeYKO6UWiSRKpI2hzic9pobFhRr3Bvr/WARvYgdTckPv+T1JzZsuVcNfFjrocejN1oWI0Rrtgt4Bo+hOneoo3S57G9F1fOpn5nsQ66WOiu4gZKODnFMBCiQIBEQ==");

    public static string? VerifiedSteamId(string? hex, out string problem)
    {
        problem = "";
        try
        {
            var ticket = Convert.FromHexString(hex ?? "").AsSpan();
            var offset = 0;
            // A session ticket starts with a 20-byte GC token and a 24-byte session header, each with a length in front.
            if (U32(ticket, 0) == 20) offset = 4 + 20 + 4 + 24 + 4;
            var length = (int)U32(ticket, offset);
            var ownership = ticket.Slice(offset, length);
            var signature = ticket.Slice(offset + length, SignatureLength);

            using var rsa = RSA.Create();
            rsa.ImportSubjectPublicKeyInfo(SteamPublicKey, out _);
            if (!rsa.VerifyData(ownership, signature, HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1)) problem = "Steam didn't sign this ticket";
            else if (U32(ownership, 16) != AppId) problem = "ticket is for a different game";
            else if (DateTimeOffset.FromUnixTimeSeconds(U32(ownership, 36)) < DateTimeOffset.UtcNow) problem = "ticket has expired";
            else return BinaryPrimitives.ReadUInt64LittleEndian(ownership[8..]).ToString();
        }
        catch (Exception e) when (e is FormatException or ArgumentException or CryptographicException)
        {
            problem = "not a Steam ticket";
        }
        return null;
    }

    static uint U32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
}
