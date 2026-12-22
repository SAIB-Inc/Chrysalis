using System.Globalization;
using SAIB.Cbor.Serialization;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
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

    // X18-UNION-SHAPE: the union's shape probe reads an id position of a Byron block as a byte string, as it did before the typed ids,
    // so a block whose previous-block item is an integer fails the union match instead of matching the Byron case.
    [Fact]
    public void BlockUnionRefusesAByronBlockWhoseIdIsNotAByteString()
    {
        CborReader reader = new(LoadTestBlock("byron1.block"));
        reader.ReadBeginArray();
        _ = reader.ReadSize();
        _ = reader.ReadUInt64();
        byte[] body = reader.ReadDataItem().ToArray();
        CborReader header = new(body);
        header.ReadBeginArray();
        _ = header.ReadSize();
        header.ReadBeginArray();
        _ = header.ReadSize();
        header.SkipDataItem();
        int idStart = body.Length - header.Buffer.Length;
        header.SkipDataItem();
        int idEnd = body.Length - header.Buffer.Length;
        byte[] malformed = [.. body.AsSpan(0, idStart), 0x00, .. body.AsSpan(idEnd)];

        _ = Assert.IsType<ByronMainBlock>(Block.Read(body).Value);
        CborDecodeException refusal = Assert.Throws<CborDecodeException>(() => Block.Read(malformed));
        Assert.Multiple(
            () => Assert.Equal("Chrysalis.Codec.Types.Cardano.Core.Block.Chrysalis.Codec.Types.Cardano.Core.Byron.ByronEbbHead.PrevBlock", refusal.TypePath),
            () => Assert.Equal("byte string", refusal.Expected),
            () => Assert.Equal("unsigned integer", refusal.Actual),
            () => Assert.Equal(7, refusal.Offset));
    }

    // X45-PROOF: the union's shape probe reads the extra proof of a Byron main block as a byte string, where it let any item stand,
    // so a block whose extra proof is an integer fails the union match instead of matching the Byron case.
    [Fact]
    public void BlockUnionRefusesAByronBlockWhoseExtraProofIsNotAByteString()
    {
        CborReader reader = new(LoadTestBlock("byron1.block"));
        reader.ReadBeginArray();
        _ = reader.ReadSize();
        _ = reader.ReadUInt64();
        byte[] body = reader.ReadDataItem().ToArray();
        CborReader header = new(body);
        header.ReadBeginArray();
        _ = header.ReadSize();
        header.ReadBeginArray();
        _ = header.ReadSize();
        header.SkipDataItem();
        header.SkipDataItem();
        header.SkipDataItem();
        header.SkipDataItem();
        header.ReadBeginArray();
        _ = header.ReadSize();
        header.SkipDataItem();
        header.SkipDataItem();
        header.SkipDataItem();
        int proofStart = body.Length - header.Buffer.Length;
        header.SkipDataItem();
        int proofEnd = body.Length - header.Buffer.Length;
        byte[] malformed = [.. body.AsSpan(0, proofStart), 0x00, .. body.AsSpan(proofEnd)];

        _ = Assert.IsType<ByronMainBlock>(Block.Read(body).Value);
        CborDecodeException refusal = Assert.Throws<CborDecodeException>(() => Block.Read(malformed));
        Assert.Multiple(
            () => Assert.Equal("Chrysalis.Codec.Types.Cardano.Core.Block.Chrysalis.Codec.Types.Cardano.Core.Byron.ByronBlockExtraData.ExtraProof", refusal.TypePath),
            () => Assert.Equal("byte string", refusal.Expected),
            () => Assert.Equal("unsigned integer", refusal.Actual),
            () => Assert.Equal(proofStart, refusal.Offset));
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

        Assert.NotEqual(default, byron.Header.PrevBlock);
        Assert.False(byron.Header.ConsensusData.PublicKey.IsEmpty);
    }

    // X45-PROOF: the eight real Byron main blocks hold the extra proof as a bare 32-byte hash, the premise the Hash32 member rests on.
    [Theory]
    [InlineData("byron1.block")]
    [InlineData("byron2.block")]
    [InlineData("byron3.block")]
    [InlineData("byron4.block")]
    [InlineData("byron5.block")]
    [InlineData("byron6.block")]
    [InlineData("byron7.block")]
    [InlineData("byron8.block")]
    public void ByronMainBlockExtraProofIsABareHash(string filename)
    {
        byte[] cborRaw = LoadTestBlock(filename);

        BlockWithEra blockWithEra = CborSerializer.Deserialize<BlockWithEra>(cborRaw);
        ByronMainBlock byron = Assert.IsType<ByronMainBlock>(blockWithEra.Block.Value);

        Assert.Equal(ExtraProofHex, Convert.ToHexString(byron.Header.ExtraData.ExtraProof.AsSpan()));
        Assert.EndsWith("A05820" + ExtraProofHex, Convert.ToHexString(byron.Header.ExtraData.Raw.Span), StringComparison.Ordinal);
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

    // X45-PROOF: extraProof is `hash`, a bare 32-byte string (byron.cddl:23,30,181), not tag-24 bytes.
    private const string ExtraDataHead = "8483020000826A63617264616E6F2D736C01A0";
    private const string ExtraProofHex = "4BA92AA320C60ACC9AD7B9A64F2EDA55C4D2EC28E604FAF186708B4F0C4E8EDF";

    [Fact]
    public void FreshExtraProofIsABareHash()
    {
        ByronBlockExtraData extra = ByronBlockExtraData.Create(
            ByronBlockVersion.Create(2, 0, 0),
            ByronSoftwareVersion.Create("cardano-sl", 1),
            new CborEncodedValue((byte[])[0xA0]),
            new Hash32(Convert.FromHexString(ExtraProofHex)));

        CborReader reader = new(extra.Raw.Span);
        reader.ReadBeginArray();
        _ = reader.ReadSize();
        reader.SkipDataItem();
        reader.SkipDataItem();
        reader.SkipDataItem();
        Assert.Equal("5820" + ExtraProofHex, Convert.ToHexString(reader.Buffer));
    }

    [Theory]
    [InlineData(31)]
    [InlineData(33)]
    public void ExtraProofOfAnotherLengthIsRefused(int length)
    {
        byte[] wire = [.. Convert.FromHexString(ExtraDataHead), 0x58, (byte)length, .. new byte[length]];
        CborValidationException refusal = Assert.Throws<CborValidationException>(() => _ = ByronBlockExtraData.Read(wire).ExtraProof);
        Assert.Contains(nameof(ByronBlockExtraData.ExtraProof), refusal.TypePath, StringComparison.Ordinal);
        Assert.Equal("32-byte Hash32", refusal.Expected);
        Assert.Equal(length.ToString(CultureInfo.InvariantCulture), refusal.Actual);
    }

    [Fact]
    public void ExtraProofOf32BytesIsRead()
    {
        ByronBlockExtraData extra = ByronBlockExtraData.Read(Convert.FromHexString(ExtraDataHead + "5820" + ExtraProofHex));
        Assert.Equal(ExtraProofHex, Convert.ToHexString(extra.ExtraProof.AsSpan()));
    }

    // Each member is the item the Byron schema gives it (byron.cddl), at its place in the fixture.
    [Theory]
    [InlineData("ByronTx.Attributes", "byron1.tx", 220, 1)]
    [InlineData("ByronBlockExtraData.Attributes", "byron1.header", 581, 1)]
    [InlineData("ByronBlockProof.SscProof", "byron1.header", 111, 36)]
    [InlineData("ByronBlockSig.Data", "byron1.header", 296, 267)]
    [InlineData("ByronBlockBody.SscPayload", "byron1.block", 622, 6)]
    [InlineData("ByronBlockBody.DlgPayload", "byron1.block", 628, 2)]
    [InlineData("ByronBlockBody.UpdPayload", "byron1.block", 630, 4)]
    [InlineData("ByronMainBlock.Extra", "byron1.block", 634, 2)]
    [InlineData("ByronEbbHead.ExtraData", "genesis.block", 81, 2)]
    [InlineData("ByronEbBlock.Body", "genesis.block", 83, 648002)]
    [InlineData("ByronEbBlock.Extra", "genesis.block", 648085, 2)]
    public void MemberIsItsSchemaItem(string member, string file, int offset, int length)
    {
        byte[] wire = LoadTestBlock(file);
        ReadOnlyMemory<byte> item = member switch
        {
            "ByronTx.Attributes" => ByronTxPayload.Read(wire).Transaction.Attributes.Raw,
            "ByronBlockExtraData.Attributes" => ByronBlockHead.Read(wire).ExtraData.Attributes.Raw,
            "ByronBlockProof.SscProof" => ByronBlockHead.Read(wire).BodyProof.SscProof.Raw,
            "ByronBlockSig.Data" => ByronBlockHead.Read(wire).ConsensusData.Signature.Data.Raw,
            "ByronBlockBody.SscPayload" => MainBlock(wire).Body.SscPayload.Raw,
            "ByronBlockBody.DlgPayload" => MainBlock(wire).Body.DlgPayload.Raw,
            "ByronBlockBody.UpdPayload" => MainBlock(wire).Body.UpdPayload.Raw,
            "ByronMainBlock.Extra" => MainBlock(wire).Extra.Raw,
            "ByronEbbHead.ExtraData" => Ebb(wire).Header.ExtraData.Raw,
            "ByronEbBlock.Body" => Ebb(wire).Body.Raw,
            "ByronEbBlock.Extra" => Ebb(wire).Extra.Raw,
            _ => throw new ArgumentOutOfRangeException(nameof(member))
        };

        Assert.Equal(wire.AsSpan(offset, length).ToArray(), item.ToArray());
    }

    private static ByronMainBlock MainBlock(byte[] wire) => Assert.IsType<ByronMainBlock>(BlockWithEra.Read(wire).Block.Value);

    private static ByronEbBlock Ebb(byte[] wire) => Assert.IsType<ByronEbBlock>(BlockWithEra.Read(wire).Block.Value);
}
