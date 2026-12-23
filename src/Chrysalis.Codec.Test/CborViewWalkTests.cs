using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;

namespace Chrysalis.Codec.Test;

// The walkers behind lazy union views. MapValue and ListItem are bound by reflection on the public
// type name, so the rows can be written before the type exists.
// Expectations are CBOR written out as hex. CborItemCursor is internal and is called directly.
public class CborViewWalkTests
{
    private delegate ReadOnlyMemory<byte> Find(ReadOnlyMemory<byte> raw, int at);

    private static Find Bind(string name) => typeof(CborSerializer).Assembly
        .GetType("Chrysalis.Codec.Serialization.CborViewWalk", throwOnError: true)!
        .GetMethod(name, [typeof(ReadOnlyMemory<byte>), typeof(int)])!
        .CreateDelegate<Find>();

    // The exact slice must sit at the expected offset of the input array, not only hold equal bytes.
    private static void AssertSlice(byte[] input, ReadOnlyMemory<byte> found, string expectedHex, int expectedOffset)
    {
        Assert.Equal(expectedHex, Convert.ToHexString(found.Span));
        if (expectedHex.Length > 0)
        {
            Assert.True(input.AsSpan().Overlaps(found.Span, out int offset));
            Assert.Equal(expectedOffset, offset);
        }
    }

    private static byte[] Nested(int depth, string leafHex) => [.. Enumerable.Repeat((byte)0x81, depth), .. Convert.FromHexString(leafHex)];

    [Theory]
    [InlineData("A3000101616105820102", 0, "01", 2)]
    [InlineData("A3000101616105820102", 1, "6161", 4)]
    [InlineData("A3000101616105820102", 5, "820102", 7)]
    [InlineData("A3000101616105820102", 2, "", -1)]
    [InlineData("BF0001016161FF", 0, "01", 2)]
    [InlineData("BF0001016161FF", 1, "6161", 4)]
    [InlineData("BF0001016161FF", 7, "", -1)]
    [InlineData("A205000001", 0, "01", 4)]
    [InlineData("A205000001", 5, "00", 2)]
    [InlineData("A200010002", 0, "01", 2)]
    [InlineData("A10040", 0, "40", 2)]
    [InlineData("A10080", 0, "80", 2)]
    [InlineData("A0", 0, "", -1)]
    [InlineData("BFFF", 0, "", -1)]
    public void MapValueFindsTheExactSliceOfTheFirstMatch(string hex, int key, string expectedHex, int expectedOffset)
    {
        ArgumentNullException.ThrowIfNull(expectedHex);
        byte[] input = Convert.FromHexString(hex);
        AssertSlice(input, Bind("MapValue")(input, key), expectedHex, expectedOffset);
    }

    [Theory]
    [InlineData("83" + "0A" + "6161" + "820102", 0, "0A", 1)]
    [InlineData("83" + "0A" + "6161" + "820102", 1, "6161", 2)]
    [InlineData("83" + "0A" + "6161" + "820102", 2, "820102", 4)]
    [InlineData("83" + "0A" + "6161" + "820102", 3, "", -1)]
    [InlineData("9F" + "0A" + "6161" + "FF", 0, "0A", 1)]
    [InlineData("9F" + "0A" + "6161" + "FF", 1, "6161", 2)]
    [InlineData("9F" + "0A" + "6161" + "FF", 2, "", -1)]
    [InlineData("80", 0, "", -1)]
    [InlineData("9FFF", 0, "", -1)]
    [InlineData("8140", 0, "40", 1)]
    [InlineData("8180", 0, "80", 1)]
    [InlineData("D864" + "83" + "0A" + "6161" + "820102", 1, "6161", 4)]
    public void ListItemFindsTheExactSliceOfItemN(string hex, int index, string expectedHex, int expectedOffset)
    {
        ArgumentNullException.ThrowIfNull(expectedHex);
        byte[] input = Convert.FromHexString(hex);
        AssertSlice(input, Bind("ListItem")(input, index), expectedHex, expectedOffset);
    }

    // A deep shape: a member nested 16,053 levels deep is skipped without recursion, and what follows it is still found.
    [Fact]
    public void DeepNestingIsSkippedToTheNextMember()
    {
        byte[] deep = Nested(16_053, "00");
        byte[] map = [0xA2, 0x00, .. deep, 0x01, 0x18, 0x2A];
        AssertSlice(map, Bind("MapValue")(map, 0), Convert.ToHexString(deep), 2);
        AssertSlice(map, Bind("MapValue")(map, 1), "182A", 2 + deep.Length + 1);
        byte[] list = [0x82, .. deep, 0x18, 0x2A];
        AssertSlice(list, Bind("ListItem")(list, 1), "182A", 1 + deep.Length);
    }

    // Every failure is a CborDecodeException: truncated bytes, the wrong major type, an empty input, a key that is not an integer,
    // and a deep shape cut short.
    [Theory]
    [InlineData("MapValue", "", 0)]
    [InlineData("MapValue", "80", 0)]
    [InlineData("MapValue", "01", 0)]
    [InlineData("MapValue", "A100", 0)]
    [InlineData("MapValue", "A2000100", 1)]
    [InlineData("MapValue", "A1616100", 0)]
    [InlineData("MapValue", "BF0001", 5)]
    [InlineData("MapValue", "A100", 0, 16_053)]
    [InlineData("ListItem", "", 0)]
    [InlineData("ListItem", "A0", 0)]
    [InlineData("ListItem", "83", 0)]
    [InlineData("ListItem", "830A", 2)]
    [InlineData("ListItem", "8261", 0)]
    [InlineData("ListItem", "9F01", 5)]
    [InlineData("ListItem", "81", 0, 16_053)]
    public void FailuresAreCborDecodeExceptions(string name, string hex, int at, int deep = 0)
    {
        byte[] input = [.. Convert.FromHexString(hex), .. Enumerable.Repeat((byte)0x81, deep)];
        Find find = Bind(name);
        _ = Assert.Throws<CborDecodeException>(() => find(input, at));
    }

    private static string CursorItems(string hex, bool mapItems)
    {
        CborItemCursor cursor = new(Convert.FromHexString(hex), mapItems, "Probe");
        string result = "";
        while (cursor.MoveNext())
        {
            result += Convert.ToHexString(cursor.Current.Span) + "|";
        }
        return result;
    }

    // The cursor steps over the items of a list and gives each item's exact bytes; with map items it refuses a repeated key (0 to 63).
    [Theory]
    [InlineData("83" + "0A" + "6161" + "820102", false, "0A|6161|820102|")]
    [InlineData("9F" + "0A" + "6161" + "FF", false, "0A|6161|")]
    [InlineData("80", false, "")]
    [InlineData("9FFF", false, "")]
    [InlineData("D90102" + "82" + "0102", false, "01|02|")]
    [InlineData("82" + "A10001" + "A200010102", true, "A10001|A200010102|")]
    [InlineData("82" + "BF0001FF" + "A0", true, "BF0001FF|A0|")]
    [InlineData("81" + "A200010002", false, "A200010002|")]
    [InlineData("81" + "A2184001184002", true, "A2184001184002|")]
    public void CursorStepsOverTheItems(string hex, bool mapItems, string expected) => Assert.Equal(expected, CursorItems(hex, mapItems));

    [Theory]
    [InlineData("", false, "array")]
    [InlineData("A0", false, "array")]
    [InlineData("D81881" + "01", false, "array or set tag 258")]
    [InlineData("83" + "0A", false, "")]
    [InlineData("9F" + "01", false, "end of indefinite array")]
    [InlineData("81" + "A200010002", true, "unique field key")]
    [InlineData("81" + "01", true, "")]
    [InlineData("81" + "BF0001", true, "")]
    public void CursorFailuresAreCborDecodeExceptions(string hex, bool mapItems, string expectedPart)
    {
        CborDecodeException error = Assert.Throws<CborDecodeException>(() => CursorItems(hex, mapItems));
        Assert.Contains(expectedPart, error.Expected, StringComparison.Ordinal);
    }

    // A deep shape: one item nested 16,053 levels is stepped over without recursion.
    [Fact]
    public void CursorSkipsADeeplyNestedItem()
    {
        string deep = Convert.ToHexString(Nested(16_053, "00"));
        Assert.Equal(deep + "|", CursorItems("81" + deep, false));
        _ = Assert.Throws<CborDecodeException>(() => CursorItems("81" + deep[..^2], false));
    }

    // The cursor refuses a list header as CborList does: the same Expected and Offset, or neither refuses.
    [Theory]
    [InlineData("")]
    [InlineData("A0")]
    [InlineData("D81881" + "01")]
    [InlineData("D90102" + "8101")]
    public void CursorRefusesAHeaderAsCborListDoes(string hex)
    {
        CborDecodeException? list = Record.Exception(() => CborList<int>.Read(Convert.FromHexString(hex))) as CborDecodeException;
        CborDecodeException? cursor = Record.Exception(() => CursorItems(hex, false)) as CborDecodeException;
        Assert.Equal((list?.Expected, list?.Offset), (cursor?.Expected, cursor?.Offset));
    }

    // The cursor is for the code the generator writes into the caller's assembly, which never names it: it is not public.
    [Fact]
    public void ItemCursorIsNotPublic() => Assert.DoesNotContain(typeof(CborSerializer).Assembly.GetExportedTypes(), static type => type.Name == "CborItemCursor");
}
