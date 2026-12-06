using SAIB.Cbor.Serialization;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Byron;

namespace Chrysalis.Codec.Test;

public class ByronTests
{
    private static byte[] LoadTestBlock(string filename)
    {
        string hex = File.ReadAllText(Path.Combine("TestData", filename)).Trim();
        return Convert.FromHexString(hex);
    }

    [Fact]
    public void ReadingAByronMainBlockDoesNotAllocateAValidator()
    {
        CborReader reader = new(LoadTestBlock("byron1.block"));
        reader.ReadBeginArray();
        _ = reader.ReadSize();
        _ = reader.ReadUInt64();
        byte[] body = reader.ReadDataItem().ToArray();
        int consumed = 0;
        long allocated = AllocationAssert.Measure(
            () =>
            {
                for (int i = 0; i < 1024; i++)
                {
                    _ = ByronMainBlock.Read(body);
                }
            },
            () =>
            {
                for (int i = 0; i < 4096; i++)
                {
                    consumed = ByronMainBlock.Read(body).Raw.Length;
                }
            },
            () => Assert.Equal(body.Length, consumed));
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void TagOneByronBlockWithByteStringBodyProofIsRejected()
    {
        byte[] original = LoadTestBlock("byron1.block");
        CborReader reader = new(original);
        reader.ReadBeginArray();
        _ = reader.ReadSize();
        Assert.Equal(1UL, reader.ReadUInt64());
        reader.ReadBeginArray();
        _ = reader.ReadSize();
        reader.ReadBeginArray();
        _ = reader.ReadSize();
        reader.SkipDataItem();
        reader.SkipDataItem();
        int proofStart = original.Length - reader.Buffer.Length;
        reader.SkipDataItem();
        int proofEnd = original.Length - reader.Buffer.Length;
        byte[] malformed = [.. original.AsSpan(0, proofStart), 0x41, 0x00, .. original.AsSpan(proofEnd)];

        BlockWithEra envelope = BlockWithEra.Read(malformed);
        Assert.Equal(1, envelope.EraNumber);
        CborValidationException exception = Assert.Throws<CborValidationException>(() => envelope.Block);
        Assert.Equal("validation failed", exception.Actual);
        Assert.Contains("ByronMainBlock", exception.TypePath, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("82F6F6")]
    [InlineData("84F6F6F6F6")]
    [InlineData("9FF6F6FF")]
    [InlineData("9FF6F6F6F6FF")]
    public void ByronMainBlocksRejectWrongMemberCount(string hex)
    {
        byte[] malformed = Convert.FromHexString(hex);
        _ = Assert.Throws<CborDecodeException>(() => ByronMainBlock.Read(malformed));
    }

    [Theory]
    [InlineData("byron1.block")]
    [InlineData("byron2.block")]
    [InlineData("byron3.block")]
    [InlineData("byron4.block")]
    [InlineData("byron5.block")]
    [InlineData("byron6.block")]
    [InlineData("byron7.block")]
    [InlineData("byron8.block")]
    public void DeserializeByronMainBlock(string filename)
    {
        byte[] cborRaw = LoadTestBlock(filename);

        BlockWithEra blockWithEra = CborSerializer.Deserialize<BlockWithEra>(cborRaw);
        Assert.Equal(1, blockWithEra.EraNumber);

        Block block = blockWithEra.Block;
        _ = Assert.IsType<ByronMainBlock>(block.Value);

        _ = Assert.IsType<ByronMainBlock>(block.Value);
    }

    [Fact]
    public void DeserializeByronEbbBlock()
    {
        byte[] cborRaw = LoadTestBlock("genesis.block");

        BlockWithEra blockWithEra = CborSerializer.Deserialize<BlockWithEra>(cborRaw);
        Assert.Equal(0, blockWithEra.EraNumber);

        Block block = blockWithEra.Block;
        _ = Assert.IsType<ByronEbBlock>(block.Value);
    }

    [Theory]
    [InlineData("byron1.block")]
    [InlineData("byron2.block")]
    [InlineData("byron3.block")]
    [InlineData("byron4.block")]
    [InlineData("byron5.block")]
    [InlineData("byron6.block")]
    [InlineData("byron7.block")]
    [InlineData("byron8.block")]
    public void ByronMainBlockIsomorphicRoundTrip(string filename)
    {
        byte[] cborRaw = LoadTestBlock(filename);

        BlockWithEra blockWithEra = CborSerializer.Deserialize<BlockWithEra>(cborRaw);
        byte[] serialized = CborSerializer.Serialize(blockWithEra);

        Assert.Equal(Convert.ToHexString(cborRaw), Convert.ToHexString(serialized));
    }

    [Fact]
    public void ByronEbbBlockIsomorphicRoundTrip()
    {
        byte[] cborRaw = LoadTestBlock("genesis.block");

        BlockWithEra blockWithEra = CborSerializer.Deserialize<BlockWithEra>(cborRaw);
        byte[] serialized = CborSerializer.Serialize(blockWithEra);

        Assert.Equal(Convert.ToHexString(cborRaw), Convert.ToHexString(serialized));
    }

    [Fact]
    public void ByronMainBlockHeaderFields()
    {
        byte[] cborRaw = LoadTestBlock("byron1.block");

        BlockWithEra blockWithEra = CborSerializer.Deserialize<BlockWithEra>(cborRaw);
        ByronMainBlock byron = Assert.IsType<ByronMainBlock>(blockWithEra.Block.Value);

        Assert.False(byron.Header.PrevBlock.IsEmpty);
        Assert.False(byron.Header.ConsensusData.PublicKey.IsEmpty);
    }

    [Fact]
    public void ByronMainBlockTransactions()
    {
        // byron2 has transactions based on Pallas test expectations
        byte[] cborRaw = LoadTestBlock("byron2.block");

        BlockWithEra blockWithEra = CborSerializer.Deserialize<BlockWithEra>(cborRaw);
        ByronMainBlock byron = Assert.IsType<ByronMainBlock>(blockWithEra.Block.Value);

        Assert.True(byron.Body.TxPayload.Count > 0);

        ByronTxPayload firstTx = byron.Body.TxPayload.First();
        Assert.True(firstTx.Transaction.Inputs.Count > 0);
        Assert.True(firstTx.Transaction.Outputs.Count > 0);

        ByronTxOut firstOutput = firstTx.Transaction.Outputs.First();
        Assert.True(firstOutput.Amount > 0);
    }
}
