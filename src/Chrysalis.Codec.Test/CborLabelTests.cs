using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;

namespace Chrysalis.Codec.Test;

public class CborLabelTests
{
    [Fact]
    public void CborLabel_IntConstructor_Works()
    {
        CborLabel label = new(42);
        Assert.Equal(CborSerializer.Deserialize<CborLabel>(Convert.FromHexString("182A")), label);
    }

    [Fact]
    public void CborLabel_LongConstructor_Works()
    {
        CborLabel label = new(42L);
        Assert.Equal(42L, label.Value);
    }

    [Fact]
    public void CborLabel_StringConstructor_Works()
    {
        CborLabel label = new("header");
        Assert.Equal("header", label.Value);
    }

    [Fact]
    public void CborLabel_StringConstructor_NullThrows() => _ = Assert.Throws<ArgumentNullException>(() => new CborLabel(null!));

    [Fact]
    public void CborLabel_ImplicitConversion_Int_Works()
    {
        CborLabel label = 42;
        Assert.Equal(42L, label.Value);
    }

    [Fact]
    public void CborLabel_ImplicitConversion_Long_Works()
    {
        CborLabel label = 42L;
        Assert.Equal(42L, label.Value);
    }

    [Fact]
    public void CborLabel_ImplicitConversion_String_Works()
    {
        CborLabel label = "custom-header";
        Assert.Equal("custom-header", label.Value);
    }

    [Fact]
    public void CborLabel_IntegerWire_DeserializesToLabel()
    {
        CborLabel label = 1;
        Assert.Equal(label, CborSerializer.Deserialize<CborLabel>(Convert.FromHexString("01")));
    }

    [Fact]
    public void CborLabel_TextWire_DeserializesToLabel()
    {
        CborLabel label = "alg";
        Assert.Equal(label, CborSerializer.Deserialize<CborLabel>(Convert.FromHexString("63616C67")));
    }

    [Fact]
    public void CborLabel_NegativeIntegerWire_DeserializesToLabel()
    {
        CborLabel label = -1;
        Assert.Equal(label, CborSerializer.Deserialize<CborLabel>(Convert.FromHexString("20")));
    }
}
