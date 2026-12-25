using System.Globalization;
using SAIB.Cbor.Serialization;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Byron;
using static Chrysalis.Codec.Test.ReadApiFixtures;

namespace Chrysalis.Codec.Test;

public class ByronTests
{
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

    // The union's shape probe reads an id position of a Byron block as a byte string, as it did before the typed ids,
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

    // the union's shape probe reads the extra proof of a Byron main block as a byte string, where it let any item stand,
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
        Assert.Equal(byron.Header.ConsensusData.SlotId.Slot, byron.SlotInEpoch);
    }

    // A Byron slot past ulong.MaxValue is refused, not wrapped: epoch 854015929338406 would give slot 17984, and epoch 1 with slot ulong.MaxValue overflows in the sum.
    [Fact]
    public void ByronSlotPastUlongMaxIsRefused()
    {
        byte[] epoch = [0x1B, 0x00, 0x03, 0x08, 0xB9, 0x14, 0x19, 0xCA, 0x26];
        byte[] ebb = [0x82, .. epoch, 0x80];
        byte[] main = [0x84, 0x82, .. epoch, 0x00, 0x40, 0x80, 0x00];
        byte[] lastSlot = [0x84, 0x82, 0x01, 0x1B, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x40, 0x80, 0x00];
        Assert.Multiple(
            () => Assert.Throws<OverflowException>(() => ByronEbbCons.Read(ebb).ToAbsoluteSlot()),
            () => Assert.Throws<OverflowException>(() => ByronBlockCons.Read(main).ToAbsoluteSlot()),
            () => Assert.Throws<OverflowException>(() => ByronBlockCons.Read(lastSlot).ToAbsoluteSlot()));
    }

    // the eight real Byron main blocks hold the extra proof as a bare 32-byte hash, the premise the Hash32 member rests on.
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

    // extraProof is `hash`, a bare 32-byte string (byron.cddl:23,30,181), not tag-24 bytes.
    private const string ExtraDataHead = "8483020000826A63617264616E6F2D736C01A0";
    private const string ExtraProofHex = "4BA92AA320C60ACC9AD7B9A64F2EDA55C4D2EC28E604FAF186708B4F0C4E8EDF";

    [Fact]
    public void FreshExtraProofIsABareHash()
    {
        ByronBlockExtraData extra = ByronBlockExtraData.Create(
            ByronBlockVersion.Create(2, 0, 0),
            ByronSoftwareVersion.Create("cardano-sl", 1),
            ByronAttributes.Create([]),
            new Hash32(Convert.FromHexString(ExtraProofHex)));

        Assert.Equal(ExtraDataHead + "5820" + ExtraProofHex, Convert.ToHexString(extra.Raw.Span));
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

    [Fact]
    public void ByronCommitmentsPayloadReadsItsCommitmentAndCertificates()
    {
        byte[] wire = LoadTestBlock("byron3.block");
        ByronSscCommitmentsPayload payload = Assert.IsType<ByronSscCommitmentsPayload>(MainBlock(wire).Body.SscPayload.Value);

        ByronSscSignedCommitment commitment = Assert.Single(payload.Commitments);
        ByronSscCertificate[] certificates = [.. payload.Certificates];
        Assert.Equal(wire.AsSpan(663, 64).ToArray(), commitment.PublicKey.ToArray());
        Assert.Equal(7, certificates.Length);
        Assert.Equal(155UL, certificates[0].ExpiryEpoch);
        Assert.Equal(commitment.PublicKey.ToArray(), certificates[1].SigningKey.ToArray());
    }

    [Fact]
    public void ByronSharesPayloadHoldsItsShareValueAsAShareMap()
    {
        byte[] wire = LoadTestBlock("byron6.block");
        ByronSscSharesPayload payload = Assert.IsType<ByronSscSharesPayload>(MainBlock(wire).Body.SscPayload.Value);

        KeyValuePair<Hash28, ByronShareMap> share = Assert.Single(payload.Shares);
        Assert.Equal(wire.AsSpan(960, 134).ToArray(), share.Value.Raw.ToArray());
    }

    [Fact]
    public void ByronShareMapReadsItsEntriesInWireOrder()
    {
        byte[] first = new byte[28];
        byte[] second = new byte[28];
        first.AsSpan().Fill(0x22);
        second.AsSpan().Fill(0x11);
        byte[] wire = [0xA2, 0x58, 0x1C, .. first, 0x81, 0x41, 0xAA, 0x58, 0x1C, .. second, 0x80];

        KeyValuePair<Hash28, CborList<ReadOnlyMemory<byte>>>[] entries = [.. ByronShareMap.Read(wire).Value];

        Assert.Equal(2, entries.Length);
        Assert.Equal(new Hash28(first), entries[0].Key);
        Assert.Equal(new Hash28(second), entries[1].Key);
        Assert.Equal(1, entries[0].Value.Count);
        Assert.Equal(0, entries[1].Value.Count);
    }

    [Fact]
    public void ByronOpeningsPayloadBuiltFromPartsIsReadBackAsTheSameCase()
    {
        Hash28 key = new(new byte[28]);
        KeyValuePair<Hash28, ReadOnlyMemory<byte>>[] openings = [new(key, (byte[])[1, 2, 3])];
        ByronSscOpeningsPayload built = ByronSscOpeningsPayload.Create(
            CborMap<Hash28, ReadOnlyMemory<byte>>.Create(openings, isIndefinite: false),
            CborList.Create<ByronSscCertificate>([]));

        byte[] written = CborSerializer.Serialize(new ByronSscPayload(built));

        ByronSscOpeningsPayload read = Assert.IsType<ByronSscOpeningsPayload>(ByronSscPayload.Read(written).Value);
        KeyValuePair<Hash28, ReadOnlyMemory<byte>> opening = Assert.Single(read.Openings);
        Assert.Equal(key, opening.Key);
        Assert.Equal<byte>([1, 2, 3], opening.Value.ToArray());
        Assert.Empty(read.Certificates);
    }

    [Fact]
    public void ByronSscProofOfAnotherVariantThanItsIndexIsRefusedAtRead()
    {
        // The case refuses another index at Read, as at Write, so a case of another index never reaches the check the union makes when it writes.
        CborValidationException refusal = Assert.Throws<CborValidationException>(() => ByronSscCertificatesProof.Read(Convert.FromHexString("8200" + ZeroHash)));

        Assert.Equal("index 3", refusal.Expected);
        Assert.Equal("index 0", refusal.Actual);
    }

    private const string ZeroHash = "58200000000000000000000000000000000000000000000000000000000000000000";

    [Theory]
    [InlineData("8304" + ZeroHash + ZeroHash, "registered union index")]
    [InlineData("8200" + ZeroHash, "3 to 3 items")]
    [InlineData("8303" + ZeroHash + ZeroHash, "2 to 2 items")]
    public void ByronSscProofRefusesAnIndexWithoutACaseOrWithAnotherCasesItemCount(string hex, string expected)
    {
        byte[] wire = Convert.FromHexString(hex);
        CborDecodeException refusal = Assert.Throws<CborDecodeException>(() => ByronSscProof.Read(wire));
        Assert.Equal(expected, refusal.Expected);
    }

    [Theory]
    [InlineData("8204D90102" + "80", "registered union index")]
    [InlineData("8200D90102" + "80", "3 to 3 items")]
    [InlineData("8303D90102" + "80D90102" + "80", "2 to 2 items")]
    public void ByronSscPayloadRefusesAnIndexWithoutACaseOrWithAnotherCasesItemCount(string hex, string expected)
    {
        byte[] wire = Convert.FromHexString(hex);
        CborDecodeException refusal = Assert.Throws<CborDecodeException>(() => ByronSscPayload.Read(wire));
        Assert.Equal(expected, refusal.Expected);
    }

    [Fact]
    public void ByronUpdateProposalOfAFixtureReadsItsScriptVersionSlotDurationAndDataKeys()
    {
        ByronUpdateProposal proposal = Assert.Single(MainBlock(LoadTestBlock("byron5.block")).Body.UpdPayload.Proposal);

        PlutusUint64 slotDuration = Assert.IsType<PlutusUint64>(Assert.Single(proposal.BlockVersionModifier.SlotDuration).Value);
        string[] keys = [.. proposal.Data.Select(entry => entry.Key)];
        string[] expectedKeys = ["macos64", "win64"];
        Assert.Equal(0UL, Assert.Single(proposal.BlockVersionModifier.ScriptVersion));
        Assert.Equal(20000UL, slotDuration.Value);
        Assert.Equal(expectedKeys, keys);
    }

    [Fact]
    public void ByronUpdateProposalOfAFixtureCanLeaveEveryModifierMemberOut()
    {
        ByronUpdateProposal proposal = Assert.Single(MainBlock(LoadTestBlock("byron8.block")).Body.UpdPayload.Proposal);
        ByronBlockVersionModifier modifier = proposal.BlockVersionModifier;

        Assert.Multiple(
            () => AssertEmptyExcept(modifier),
            () => Assert.Equal("linux", Assert.Single(proposal.Data).Key));
    }

    [Fact]
    public void ByronUpdateProposalRebuiltWithAnotherSlotDurationDiffersInThatByteAlone()
    {
        byte[] wire = LoadTestBlock("byron5.block");
        ByronMainBlock block = MainBlock(wire);
        ByronUpdateProposal proposal = Assert.Single(block.Body.UpdPayload.Proposal);
        ByronBlockVersionModifier modifier = proposal.BlockVersionModifier;
        ByronBlockVersionModifier changed = Modifier(modifier, slotDuration: CborList.Create([new PlutusBigInt(PlutusUint64.Create(20001))]));
        ByronUpdateProposal rebuilt = ByronUpdateProposal.Create(
            proposal.BlockVersion, changed, proposal.SoftwareVersion, proposal.Data, proposal.Attributes, proposal.Issuer, proposal.Signature);
        ByronBlockBody body = ByronBlockBody.Create(
            block.Body.TxPayload,
            block.Body.SscPayload,
            block.Body.DlgPayload,
            ByronUpdatePayload.Create(CborList.Create([rebuilt]), block.Body.UpdPayload.Votes));

        byte[] fresh = [.. wire.AsSpan(0, 2), .. ByronMainBlock.Create(block.Header, body, block.Extra).Raw.Span];

        Assert.Equal(wire.Length, fresh.Length);
        int[] differing = [.. Enumerable.Range(0, wire.Length).Where(index => wire[index] != fresh[index])];
        int[] expectedDiffering = [1034];
        Assert.Equal(expectedDiffering, differing);
    }

    [Fact]
    public void ByronModifierBuiltWithASoftForkRuleAFeePolicyAndAnUnlockEpochIsReadBack()
    {
        ByronBlockVersionModifier built = Modifier(
            softForkRule: CborList.Create([ByronSoftForkRule.Create(1, 2, 3)]),
            txFeePolicy: CborList.Create([ByronTxFeePolicy.Create(0, new CborEncodedValue((byte[])[1, 2]))]),
            unlockStakeEpoch: CborList.Create<ulong>([7]));

        ByronBlockVersionModifier read = ByronBlockVersionModifier.Read(built.Raw.ToArray());

        ByronSoftForkRule rule = Assert.Single(read.SoftForkRule);
        ByronTxFeePolicy policy = Assert.Single(read.TxFeePolicy);
        Assert.Multiple(
            () => Assert.Equal(1UL, rule.InitThreshold),
            () => Assert.Equal(2UL, rule.MinThreshold),
            () => Assert.Equal(3UL, rule.ThresholdDecrement),
            () => Assert.Equal(0, policy.Variant),
            () => Assert.Equal<byte>([1, 2], policy.Data.Value.ToArray()),
            () => Assert.Equal(7UL, Assert.Single(read.UnlockStakeEpoch)));
    }

    [Fact]
    public void ByronModifierSlotDurationHoldsABignumAsABigUint()
    {
        string hex = "8E8081C249010000000000000000808080808080808080808080";
        ByronBlockVersionModifier modifier = ByronBlockVersionModifier.Read(Convert.FromHexString(hex));
        byte[] bignum = Convert.FromHexString("010000000000000000");

        PlutusBigUint value = Assert.IsType<PlutusBigUint>(Assert.Single(modifier.SlotDuration).Value);
        ByronBlockVersionModifier built = Modifier(slotDuration: CborList.Create([new PlutusBigInt(PlutusBigUint.Create(bignum))]));
        Assert.Multiple(
            () => Assert.Equal(bignum, value.Value.ToArray()),
            () => AssertEmptyExcept(modifier, "SlotDuration"),
            () => Assert.Equal(hex, Convert.ToHexString(built.Raw.Span)));
    }

    // The modifier of the members a test names; the others are those of basis, or empty lists when there is none.
    private static ByronBlockVersionModifier Modifier(
        ByronBlockVersionModifier? basis = null,
        CborList<PlutusBigInt>? slotDuration = null,
        CborList<ByronSoftForkRule>? softForkRule = null,
        CborList<ByronTxFeePolicy>? txFeePolicy = null,
        CborList<ulong>? unlockStakeEpoch = null)
    {
        ByronBlockVersionModifier start = basis ?? ByronBlockVersionModifier.Read(Convert.FromHexString("8E" + string.Concat(Enumerable.Repeat("80", 14))));
        return ByronBlockVersionModifier.Create(
            start.ScriptVersion, slotDuration ?? start.SlotDuration, start.MaxBlockSize, start.MaxHeaderSize, start.MaxTxSize, start.MaxProposalSize, start.MpcThreshold,
            start.HeavyDelegationThreshold, start.UpdateVoteThreshold, start.UpdateProposalThreshold, start.UpdateImplicit,
            softForkRule ?? start.SoftForkRule, txFeePolicy ?? start.TxFeePolicy, unlockStakeEpoch ?? start.UnlockStakeEpoch);
    }

    // Every member of the modifier holds no item, except the members named.
    private static void AssertEmptyExcept(ByronBlockVersionModifier modifier, params string[] filled)
    {
        (string Name, int Count)[] members =
        [
            ("ScriptVersion", modifier.ScriptVersion.Count), ("SlotDuration", modifier.SlotDuration.Count), ("MaxBlockSize", modifier.MaxBlockSize.Count),
            ("MaxHeaderSize", modifier.MaxHeaderSize.Count), ("MaxTxSize", modifier.MaxTxSize.Count), ("MaxProposalSize", modifier.MaxProposalSize.Count),
            ("MpcThreshold", modifier.MpcThreshold.Count), ("HeavyDelegationThreshold", modifier.HeavyDelegationThreshold.Count),
            ("UpdateVoteThreshold", modifier.UpdateVoteThreshold.Count), ("UpdateProposalThreshold", modifier.UpdateProposalThreshold.Count),
            ("UpdateImplicit", modifier.UpdateImplicit.Count), ("SoftForkRule", modifier.SoftForkRule.Count), ("TxFeePolicy", modifier.TxFeePolicy.Count),
            ("UnlockStakeEpoch", modifier.UnlockStakeEpoch.Count),
        ];
        string[] actual = [.. members.Where(member => member.Count > 0).Select(member => member.Name)];
        Assert.Equal(filled, actual);
    }

    [Fact]
    public void ByronDelegatedSignatureRebuiltFromItsPartsHasTheSameBytes()
    {
        byte[] header = LoadTestBlock("byron1.header");
        ByronBlockSig signature = ByronBlockHead.Read(header).ConsensusData.Signature;
        ByronDelegatedSignature delegated = Assert.IsType<ByronDelegatedSignature>(signature.Data.Value);
        ByronDlg dlg = Assert.IsType<ByronDlg>(delegated.Delegation.Value);

        ByronSignatureData rebuilt = new(ByronDelegatedSignature.Create(
            new ByronSignatureDelegation(ByronDlg.Create(dlg.Epoch, dlg.Issuer, dlg.Delegate, dlg.Certificate)),
            delegated.Signature));

        Assert.Equal(2, signature.Variant);
        Assert.Equal(header.AsSpan(296, 267).ToArray(), rebuilt.Raw.ToArray());
    }

    [Theory]
    [InlineData(1, "light")]
    [InlineData(0, "bytes")]
    public void ByronBlockSigBuiltFromPartsIsReadBackWithItsVariantAndData(int variant, string kind)
    {
        ByronSignatureData data = SignatureData(kind);

        ByronBlockSig read = ByronBlockSig.Read(ByronBlockSig.Create(variant, data).Raw.ToArray());

        Assert.Equal(variant, read.Variant);
        Assert.Equal(data.Raw.ToArray(), read.Data.Raw.ToArray());
        Assert.Equal(data.Value?.GetType(), read.Data.Value?.GetType());
    }

    [Theory]
    [InlineData(0, "regular")]
    [InlineData(0, "light")]
    [InlineData(1, "bytes")]
    [InlineData(1, "regular")]
    [InlineData(2, "bytes")]
    [InlineData(2, "light")]
    [InlineData(3, "bytes")]
    public void ByronBlockSigRefusesAVariantThatDoesNotNameItsData(int variant, string kind)
    {
        byte[] wire = [0x82, (byte)variant, .. SignatureData(kind).Raw.Span];

        CborValidationException refusal = Assert.Throws<CborValidationException>(() => ByronBlockSig.Read(wire));

        Assert.Equal("validation failed", refusal.Actual);
        Assert.Contains(nameof(ByronBlockSig), refusal.TypePath, StringComparison.Ordinal);
    }

    [Fact]
    public void ByronBlockSigRefusesADataOfThreeItems()
    {
        byte[] wire = Convert.FromHexString("820283404040");
        _ = Assert.Throws<CborDecodeException>(() => ByronBlockSig.Read(wire));
    }

    private static ByronSignatureData SignatureData(string kind) => kind switch
    {
        "bytes" => new ByronSignatureData(CborBytes.Create(new byte[64])),
        "regular" => new ByronSignatureData(ByronDelegatedSignature.Create(
            new ByronSignatureDelegation(ByronDlg.Create(0, new byte[64], new byte[64], new byte[64])), new byte[64])),
        "light" => new ByronSignatureData(ByronDelegatedSignature.Create(
            new ByronSignatureDelegation(ByronLightDlg.Create(ByronEpochRange.Create(1, 2), new byte[64], new byte[64], new byte[64])), new byte[64])),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    [Fact]
    public void ByronAttributesOfOneEntryAreReadAndRebuiltToTheSameBytes()
    {
        ByronAttributes attributes = ByronAttributes.Read(Convert.FromHexString("A1014102"));

        KeyValuePair<CborAny, CborAny> entry = Assert.Single(attributes.Value);
        Assert.Equal("01", Convert.ToHexString(entry.Key.Raw.Span));
        Assert.Equal("4102", Convert.ToHexString(entry.Value.Raw.Span));
        Assert.Equal("A1014102", Convert.ToHexString(ByronAttributes.Create(attributes.Value).Raw.Span));
    }

    [Fact]
    public void ByronAttributesKeepTheirOrderAndAnIndefiniteMarkWhenRebuilt()
    {
        byte[] wire = Convert.FromHexString("BFF6F601D81841000102FF");
        ByronAttributes attributes = ByronAttributes.Read(wire);

        (string Key, string Value)[] entries = [.. attributes.Value.Select(entry => (Convert.ToHexString(entry.Key.Raw.Span), Convert.ToHexString(entry.Value.Raw.Span)))];
        (string Key, string Value)[] expectedEntries = [("F6", "F6"), ("01", "D8184100"), ("01", "02")];
        List<KeyValuePair<CborAny, CborAny>> changed = [.. attributes.Value];
        changed[^1] = new(changed[^1].Key, new CborAny((byte[])[0x03]));
        IndefiniteStateTracker.SetIndefinite(changed);
        byte[] fresh = ByronAttributes.Create(changed).Raw.ToArray();

        Assert.Equal(expectedEntries, entries);
        Assert.Equal(wire.Length, fresh.Length);
        int[] differing = [.. Enumerable.Range(0, wire.Length).Where(index => wire[index] != fresh[index])];
        int[] expectedDiffering = [9];
        Assert.Equal(expectedDiffering, differing);
    }

    [Fact]
    public void ByronExtraAttributesReadsAListOfOneAttributesMap()
    {
        ByronExtraAttributes extra = ByronExtraAttributes.Read(Convert.FromHexString("81A0"));
        Assert.Empty(extra.Attributes.Value);
    }

    [Theory]
    [InlineData("80")]
    [InlineData("82A0A0")]
    public void ByronExtraAttributesRefusesAnotherItemCount(string hex)
    {
        byte[] wire = Convert.FromHexString(hex);
        _ = Assert.Throws<CborDecodeException>(() => ByronExtraAttributes.Read(wire));
    }

    [Fact]
    public void ByronExtraAttributesRefusesAMapWithTheReadersOwnException()
    {
        byte[] wire = Convert.FromHexString("A0");
        _ = Assert.Throws<SAIB.Cbor.CborException>(() => ByronExtraAttributes.Read(wire));
    }

    [Fact]
    public void ByronEbbBodyHoldsItsIdsInWireOrderAsAnIndefiniteList()
    {
        byte[] wire = LoadTestBlock("genesis.block");
        CborList<Hash28> ids = Ebb(wire).Body;

        Hash28[] chosen = [ids.ElementAt(0), ids.ElementAt(1), ids.ElementAt(21598)];

        Assert.Equal(21600, ids.Count);
        Assert.True(ids.IsIndefinite);
        Assert.Equal(new Hash28(wire.AsSpan(86, 28)), chosen[0]);
        Assert.Equal(new Hash28(wire.AsSpan(116, 28)), chosen[1]);
        Assert.Equal(new Hash28(wire.AsSpan(648026, 28)), chosen[2]);
        Assert.Equal(3, new HashSet<Hash28>(chosen).Count);
    }

    [Fact]
    public void ByronBlockBodyBuiltWithADelegationIsReadBackWithIt()
    {
        ByronDlg dlg = ByronDlg.Create(1, (byte[])[1], (byte[])[2], (byte[])[3]);
        ByronBlockBody built = ByronBlockBody.Create(
            CborList.Create<ByronTxPayload>([]),
            new ByronSscPayload(ByronSscCertificatesPayload.Create(CborList.Create<ByronSscCertificate>([]))),
            CborList.Create([dlg]),
            ByronUpdatePayload.Create(CborList.Create<ByronUpdateProposal>([]), CborList.Create<ByronUpdateVote>([])));

        ByronBlockBody read = ByronBlockBody.Read(built.Raw.ToArray());

        Assert.Equal(dlg.Raw.ToArray(), Assert.Single(read.DlgPayload).Raw.ToArray());
    }

    [Fact]
    public void BlockReadRefusesAByronBlockWhoseExtraIsNotOneAttributesMap()
    {
        byte[] wire = LoadTestBlock("byron1.block");
        byte[] inner = wire[2..];
        byte[] editedInner = [.. inner.AsSpan(0, 632), 0x80];
        byte[] editedFile = [.. wire.AsSpan(0, 634), 0x80];

        _ = Assert.IsType<ByronMainBlock>(Block.Read(inner).Value);
        _ = Assert.Throws<CborDecodeException>(() => Block.Read(editedInner));
        _ = MainBlock(editedFile);
    }
}
