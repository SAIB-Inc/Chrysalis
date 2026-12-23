using System.Runtime.CompilerServices;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;

namespace Chrysalis.Codec.Test;

// The ledger's script_n_of_k is [3, n : int64, [* native_script]]. Every wire below is written by hand, not by the writer under test:
// the script [3, n, []] is 83 03 <n> 80, and <n> is the shortest head of RFC 8949 section 3.1 (major type 0 for n >= 0, 1 for n < 0):
//   min_int64 3B7FFFFFFFFFFFFFFF, -2147483649 3A80000000, -1 20, 0 00, 2147483648 1A80000000, max_int64 1B7FFFFFFFFFFFFFFF;
// and 2^63 is 1B8000000000000000, -2^63 - 1 is 3B8000000000000000 (one past each end of the range).
public class NativeScriptThresholdTests
{
    [Theory]
    [InlineData("83033B7FFFFFFFFFFFFFFF80", long.MinValue)]
    [InlineData("83033A8000000080", -2147483649L)]
    [InlineData("83032080", -1L)]
    [InlineData("83030080", 0L)]
    [InlineData("83031A8000000080", 2147483648L)]
    [InlineData("83031B7FFFFFFFFFFFFFFF80", long.MaxValue)]
    public void AThresholdReadsAndReencodes(string wire, long n)
    {
        byte[] bytes = Convert.FromHexString(wire);
        NativeScript script = NativeScript.Read(bytes);
        ScriptNOfK threshold = Assert.IsType<ScriptNOfK>(script.Value);
        long actual = threshold.N;
        Assert.Equal(n, actual);
        Assert.Equal(bytes, CborSerializer.Serialize(script));
    }

    [Theory]
    [InlineData("83031B800000000000000080")]
    [InlineData("83033B800000000000000080")]
    public void AThresholdOutsideInt64IsRefused(string wire)
    {
        byte[] bytes = Convert.FromHexString(wire);
        NativeScript script = NativeScript.Read(bytes);
        Assert.Equal(bytes, CborSerializer.Serialize(script));
        ScriptNOfK threshold = Assert.IsType<ScriptNOfK>(script.Value);
        _ = Assert.Throws<CborDecodeException>(() => threshold.N);
    }

    [Theory]
    [InlineData(long.MinValue, "83033B7FFFFFFFFFFFFFFF80")]
    [InlineData(-2147483649L, "83033A8000000080")]
    [InlineData(-1L, "83032080")]
    [InlineData(0L, "83030080")]
    [InlineData(2147483648L, "83031A8000000080")]
    [InlineData(long.MaxValue, "83031B7FFFFFFFFFFFFFFF80")]
    public void AThresholdIsCreatedAtEveryValue(long n, string wire)
    {
        ScriptNOfK script = ScriptNOfK.Create(n, CborList.Create<NativeScript>([]));
        Assert.Equal((n, wire), (script.N, Convert.ToHexString(CborSerializer.Serialize(script))));
    }

    // Guards that the member type adds no field: the struct holds one slice of its own bytes, one per member, a flag and an index.
    // The expected size may be re-based when the generator changes its private layout.
    [Fact]
    public void TheStructHoldsOnlySlices() =>
        Assert.Equal((4 * Unsafe.SizeOf<ReadOnlyMemory<byte>>()) + 8, Unsafe.SizeOf<ScriptNOfK>());
}
