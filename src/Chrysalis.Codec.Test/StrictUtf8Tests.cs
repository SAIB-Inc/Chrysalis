using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types;

namespace Chrysalis.Codec.Test;

[CborSerializable, CborList]
public partial record StrictUtf8Text([CborOrder(0)] string Value) : CborRecord;

/// <summary>SAIB.Cbor 3.2.0 refuses invalid UTF-8 in text strings; the codec must still say where and what.</summary>
public class StrictUtf8Tests
{
    private const string TextKinds = "expected text string; actual text string.";

    private static string MemberError(string hex) =>
        Assert.Throws<CborDecodeException>(() => CborSerializer.Deserialize<StrictUtf8Text>(Convert.FromHexString(hex))).Message;

    [Fact]
    public void ValidTextStillReads()
    {
        byte[] data = Convert.FromHexString("62C3A9");
        Assert.Equal("\u00E9", CborSerializer.Deserialize<string>(data));
    }

    [Fact]
    public void InvalidTextAtTheTopLevelIsATypedError()
    {
        byte[] data = Convert.FromHexString("62FFFE");
        CborDecodeException error = Assert.Throws<CborDecodeException>(() => CborSerializer.Deserialize<string>(data));
        Assert.Equal($"CBOR System.String at byte 0: {TextKinds}", error.Message);
    }

    [Fact]
    public void InvalidTextInAMemberPointsAtTheMember()
    {
        // One-byte and two-byte text headers: a fixed step back from the cursor cannot satisfy both.
        string twoByteHeader = "817818FF" + string.Concat(Enumerable.Repeat("61", 23));
        string expected = $"CBOR {typeof(StrictUtf8Text).FullName}.Value at byte 1: {TextKinds}";
        Assert.Equal($"{expected}\n{expected}", $"{MemberError("8162FFFE")}\n{MemberError(twoByteHeader)}");
    }

    [Fact]
    public void InvalidTextInAChunkIsATypedErrorAtTheCursor()
    {
        byte[] data = Convert.FromHexString("7F62FFFEFF");
        CborDecodeException error = Assert.Throws<CborDecodeException>(() => CborSerializer.Deserialize<string>(data));
        Assert.Equal($"CBOR System.String at byte 2: {TextKinds}", error.Message);
    }
}
