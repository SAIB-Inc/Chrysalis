using Chrysalis.Codec.Serialization;

namespace Chrysalis.Codec.Test;

public class CborAnyWriteTests
{
    // A CborAny member is written through the codec, which refuses a value that holds no data item or two, as writing the CborAny by itself does.
    [Theory]
    [InlineData("")]
    [InlineData("0102")]
    public void CborAnyMemberThatIsNotOneItemIsRefusedOnWrite(string hex)
    {
        LengthEnvelope value = new(new(new byte[] { 0x18, 0x2a }), new(Convert.FromHexString(hex)));
        _ = Assert.Throws<CborValidationException>(() => CborSerializer.Serialize(value));
    }
}
