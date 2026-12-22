using Chrysalis.Codec.Serialization;
using Chrysalis.Network.Cbor.KeepAlive;
using Xunit;

namespace Chrysalis.Network.Tests;

public class KeepAliveCborTests
{
    [Fact]
    public void KeepAlive_Message_Matches_Pallas_Encoding()
    {
        MessageKeepAlive message = KeepAliveMessages.KeepAlive(0x1234);
        byte[] actual = CborSerializer.Serialize(message);
        byte[] expected = Convert.FromHexString("8200191234");
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void KeepAlive_Response_Matches_Pallas_Encoding()
    {
        MessageKeepAliveResponse message = KeepAliveMessages.KeepAliveResponse(0x1234);
        byte[] actual = CborSerializer.Serialize(message);
        byte[] expected = Convert.FromHexString("8201191234");
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void KeepAlive_Done_Matches_Pallas_Encoding()
    {
        MessageDone message = KeepAliveMessages.Done();
        byte[] actual = CborSerializer.Serialize(message);
        byte[] expected = Convert.FromHexString("8102");
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("82001A00011170")]
    [InlineData("82011A00011170")]
    public void AKeepAliveCookieAbove16BitsIsRefusedOnDecode(string hex) =>
        Assert.Throws<CborDecodeException>(() => CborSerializer.Deserialize<KeepAliveMessage>(Convert.FromHexString(hex)));

    [Fact]
    public void ACookieOf65535RoundTrips()
    {
        MessageKeepAlive message = KeepAliveMessages.KeepAlive(65535);
        byte[] actual = CborSerializer.Serialize(message);
        Assert.Equal(Convert.FromHexString("820019FFFF"), actual);
        Assert.Equal(65535u, Assert.IsType<MessageKeepAlive>(CborSerializer.Deserialize<KeepAliveMessage>(actual)).Cookie);
    }
}
