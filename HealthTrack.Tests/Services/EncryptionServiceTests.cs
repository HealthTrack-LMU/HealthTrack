using System.Security.Cryptography;
using HealthTrack.Services;
using Microsoft.Extensions.Options;

namespace HealthTrack.Tests.Services;

/// <summary>Unit tests for EncryptionService (REQ-NF-SEC-3.3): AES-256-GCM round trip, tamper detection, key validation.</summary>
[TestClass]
public class EncryptionServiceTests
{
    private static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static EncryptionService Create(string? key = null) =>
        new(Options.Create(new EncryptionOptions { Key = key ?? NewKey() }));

    [TestMethod]
    public void RoundTrip_ReturnsOriginal_AndCiphertextDiffers()
    {
        var sut = Create();
        var cipher = sut.Encrypt("120/80");
        Assert.AreNotEqual("120/80", cipher);
        Assert.AreEqual("120/80", sut.Decrypt(cipher));
    }

    [TestMethod]
    public void Encrypt_SamePlaintextTwice_GivesDifferentCiphertexts()
    {
        var sut = Create();
        var a = sut.Encrypt("same");
        var b = sut.Encrypt("same");
        Assert.AreNotEqual(a, b);
        Assert.AreEqual("same", sut.Decrypt(a));
        Assert.AreEqual("same", sut.Decrypt(b));
    }

    [TestMethod]
    public void UnicodeAndLongText_RoundTrip()
    {
        var sut = Create();
        var text = string.Concat(Enumerable.Repeat("café ñandú 😀 ", 150)); // 2100 chars, no split surrogate pair;
        Assert.AreEqual(text, sut.Decrypt(sut.Encrypt(text)));
    }

    [TestMethod]
    public void NullAndEmpty_PassThrough()
    {
        var sut = Create();
        Assert.IsNull(sut.Encrypt(null));
        Assert.IsNull(sut.Decrypt(null));
        Assert.AreEqual("", sut.Encrypt(""));
        Assert.AreEqual("", sut.Decrypt(""));
    }

    [TestMethod]
    public void Decrypt_AnyFlippedByte_Throws()
    {
        var sut = Create();
        var bytes = Convert.FromBase64String(sut.Encrypt("120/80")!);
        for (var i = 0; i < bytes.Length; i++)
        {
            var copy = (byte[])bytes.Clone();
            copy[i] ^= 0x01;
            var tampered = Convert.ToBase64String(copy);
            Assert.ThrowsExactly<EncryptionException>(() => sut.Decrypt(tampered), $"byte {i}");
        }
    }

    [TestMethod]
    [DataRow("not base64 !!!")]
    [DataRow("QUJD")] // 3 bytes: too short for nonce + tag
    public void Decrypt_InvalidInput_Throws(string input)
    {
        Assert.ThrowsExactly<EncryptionException>(() => Create().Decrypt(input));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("%%%not-base64%%%")]
    [DataRow("QUJDREVGR0g=")] // 8 bytes, not 32
    public void Construction_BadKey_ThrowsHelpfulMessage_WithoutKeyValue(string? key)
    {
        var ex = Assert.ThrowsExactly<InvalidOperationException>(() => Create(key ?? ""));
        StringAssert.Contains(ex.Message, "dotnet user-secrets set \"Encryption:Key\"");
        if (!string.IsNullOrEmpty(key))
        {
            Assert.IsFalse(ex.Message.Contains(key));
        }
    }

    [TestMethod]
    public void Decrypt_WithDifferentKey_Throws()
    {
        var cipher = Create().Encrypt("secret");
        Assert.ThrowsExactly<EncryptionException>(() => Create().Decrypt(cipher));
    }
}
