using System.Buffers;
using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using Blake2Fast;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Byron;
using Chrysalis.Codec.Types.Cardano.Core.Header;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using SAIB.Cbor;
using SAIB.Cbor.Serialization;

namespace Chrysalis.Codec.Test;

public class X16UnionTests
{
    private const string OutputPath = "Chrysalis.Codec.Types.Cardano.Core.Transaction.TransactionOutput";
    private const string ParentOutputPath = "Chrysalis.Codec.Types.Cardano.Core.Transaction.ITransactionOutput";

    private static readonly string Hash29 = new('0', 58);
    private static readonly string Hash32 = new('0', 64);
    private static readonly string IssuerKey = string.Concat(Enumerable.Repeat("11", 32));
    private static readonly string VrfKey = string.Concat(Enumerable.Repeat("22", 32));
    private static readonly string AlonzoHeaderWire = $"8F0000F65820{IssuerKey}5820{VrfKey}824040824040005820{Hash32}5820{Hash32}0000400900";
    internal static readonly string BabbageHeaderWire = $"8A0000F65820{Hash32}5820{Hash32}824040005820{Hash32}845820{Hash32}000040820900";

    [Fact]
    public void BabbageBodyGivesItsNetworkId()
    {
        BabbageTransactionBody body = BabbageTransactionBody.Read(Convert.FromHexString("A40080018002000F01"));
        Assert.Equal(1, ((TransactionBody)body).NetworkId);
    }

    [Fact]
    public void AlonzoHeaderBodyGivesItsIssuerKeyPlainOrTagged()
    {
        AlonzoHeaderBody header = AlonzoHeaderBody.Read(Convert.FromHexString(AlonzoHeaderWire));
        Assert.Equal(Convert.FromHexString(IssuerKey), ((BlockHeaderBody)header).IssuerVKey.ToArray());

        CborDecodeException refusal = Assert.Throws<CborDecodeException>(() => BlockHeaderBody.Read(Convert.FromHexString("D864" + AlonzoHeaderWire)));
        Assert.Equal(0, refusal.Offset);
        Assert.Equal("untagged union case", refusal.Expected);
        (string Hex, bool Indefinite)[] tagged = [("D864" + AlonzoHeaderWire, false), ("D8649F" + AlonzoHeaderWire[2..] + "FF", true)];
        foreach ((string hex, bool indefinite) in tagged)
        {
            byte[] wire = Convert.FromHexString(hex);
            BlockHeaderBody union = AlonzoHeaderBody.Read(wire);
            Assert.Equal(wire, union.Raw.ToArray());
            Assert.True(union.TryGetValue(out AlonzoHeaderBody matched));
            Assert.Equal(Convert.FromHexString(IssuerKey), matched.IssuerVkey.ToArray());
            Assert.Equal((0UL, indefinite), Facade.Metadata(union));
        }
    }

    [Fact]
    public void ParityOutputRead()
    {
        string address = $"581D{Hash29}";
        (string Hex, Type Case)[] outputs =
        [
            ($"D86482{address}00", typeof(AlonzoTransactionOutput)),
            ($"D864A200{address}0100", typeof(PostAlonzoTransactionOutput)),
            ($"82{address}00", typeof(AlonzoTransactionOutput)),
            ($"83{address}005820{Hash32}", typeof(AlonzoTransactionOutput)),
            ($"9F{address}00FF", typeof(AlonzoTransactionOutput)),
            ($"9F{address}005820{Hash32}FF", typeof(AlonzoTransactionOutput)),
            ($"A200{address}0100", typeof(PostAlonzoTransactionOutput)),
            ($"BF00{address}0100FF", typeof(PostAlonzoTransactionOutput)),
        ];
        foreach ((string hex, Type @case) in outputs)
        {
            byte[] item = Convert.FromHexString(hex);
            byte[] data = [.. item, 0];
            TransactionOutput direct = TransactionOutput.Read(data, out int directCount);
            TransactionOutput facade = CborSerializer.Deserialize<TransactionOutput>(data, out int facadeCount);
            Assert.IsType(@case, direct.Value);
            Assert.IsType(@case, facade.Value);
            Assert.Equal(item, direct.Raw.ToArray());
            Assert.Equal(item, facade.Raw.ToArray());
            Assert.Equal(Convert.FromHexString(Hash29), direct.Address.ToArray());
            ICborType matched = Assert.IsAssignableFrom<ICborType>(direct.Value);
            Assert.Equal((matched.ConstrIndex, matched.IsIndefinite), Facade.Metadata(direct));
            Assert.Equal(item.Length, directCount);
            Assert.Equal(item.Length, facadeCount);
        }

        foreach (byte[] data in new byte[][] { [], [0x61, 0x61], [0xFF] })
        {
            Exception? direct = Record.Exception(() => TransactionOutput.Read(data, out _));
            Exception? facade = Record.Exception(() => CborSerializer.Deserialize<TransactionOutput>(data, out _));
            string? state = null;
            CborException? probeFailure = null;
            try
            {
                state = new CborReader(data).GetCurrentDataItemType().ToString();
            }
            catch (CborException failure)
            {
                probeFailure = failure;
            }
            if (data.Length == 0)
            {
                Assert.NotNull(probeFailure);
            }
            if (probeFailure is not null)
            {
                AssertSameReaderFailure(probeFailure, Assert.IsType<CborException>(direct));
                CborDecodeException wrapped = Assert.IsType<CborDecodeException>(facade);
                AssertSameReaderFailure(probeFailure, Assert.IsType<CborException>(wrapped.InnerException));
                AssertOutputError(wrapped, Math.Max(0, probeFailure.Offset), OutputPath, CborError.Actual(data, probeFailure.Offset));
            }
            else
            {
                Assert.NotNull(state);
                CborDecodeException directError = Assert.IsType<CborDecodeException>(direct);
                CborDecodeException facadeError = Assert.IsType<CborDecodeException>(facade);
                Assert.Null(directError.InnerException);
                Assert.Null(facadeError.InnerException);
                AssertOutputError(directError, 0, "registered union kind", state);
                AssertOutputError(facadeError, 0, "registered union kind", state);
            }
        }
    }

    [Fact]
    public void ParityByronFacade()
    {
        Block block = ReadByronBlock();
        ByronMainBlock byron = Assert.IsType<ByronMainBlock>(block.Value);
        ByronTx first = byron.Body.TxPayload.First().Transaction;
        TransactionBody body = block.TransactionBodies.First();
        TransactionOutput output = body.Outputs.First();

        Assert.Equal(first.Raw.ToArray(), CborSerializer.Serialize(body));
        Assert.Equal(first.Outputs.First().Raw.ToArray(), CborSerializer.Serialize(output));
        Assert.Equal(Convert.ToHexStringLower(Blake2b.HashData(32, first.Raw.Span)), body.Hash.ToString());
    }

    [Fact]
    public void ParityNoWitnessSetNoRedeemer()
    {
        Block byron = ReadByronBlock();
        TransactionInput input = byron.TransactionBodies.First().Inputs.First();
        Assert.Empty(byron.TransactionWitnessSets);
        Assert.Null(input.Redeemer(byron));

        byte[] data = Convert.FromHexString($"8582{BabbageHeaderWire}4082A3008001800200A30081825820{Hash32}000180020081A0A080");
        Block shortWitnesses = ConwayBlock.Read(data);
        TransactionBody second = shortWitnesses.TransactionBodies.ElementAt(1);
        Assert.Empty(shortWitnesses.TransactionBodies.First().Inputs);
        _ = Assert.Single(shortWitnesses.TransactionWitnessSets);
        Assert.Null(Assert.Single(second.Inputs).Redeemer(shortWitnesses));
    }

    [Fact]
    public void FifthFamilyVectorsKeepTheirCasesAndBytes()
    {
        string conway = "A3008001800200";
        string babbage = "A50080018002000682A0001280";
        string alonzo = "A40080018002000682A000";
        string h29 = "E10102030405060708090A0B0C0D0E0F101112131415161718191A1B1C";
        string h32 = h29[2..] + "1D1E1F20";
        string list = $"82581D{h29}1A001E8480";
        string map = $"A200581D{h29}011A001E8480";
        string alonzoHeader = $"8F0000F65820{h32}5820{h32}824040824040005820{h32}5820{h32}0000400900";
        string babbageHeader = $"8A0000F65820{h32}5820{h32}824040005820{h32}845820{h32}000040820900";
        Check<AlonzoTransactionOutput>(list);
        Check<PostAlonzoTransactionOutput>(map);
        Check<ConwayTransactionBody>(conway);
        Check<BabbageTransactionBody>(babbage);
        Check<AlonzoTransactionBody>(alonzo);
        Check<PostAlonzoTransactionWitnessSet>("A10080");
        Check<AlonzoTransactionWitnessSet>("A10180");
        Check<AlonzoHeaderBody>(alonzoHeader);
        Check<BabbageHeaderBody>(babbageHeader);
        Check<PostMaryTransaction>($"84{conway}A10080F5F6");
        Check<AllegraTransaction>($"83{conway}A10080F6");
        Check<ShelleyTransaction>($"83{conway}A10080F6");

        Check<TransactionOutput>(list, typeof(AlonzoTransactionOutput));
        Check<TransactionOutput>(map, typeof(PostAlonzoTransactionOutput));
        Check<TransactionBody>(conway, typeof(ConwayTransactionBody));
        Check<TransactionBody>(babbage, typeof(BabbageTransactionBody));
        Check<TransactionBody>(alonzo, typeof(AlonzoTransactionBody));
        Check<BlockHeaderBody>(alonzoHeader, typeof(AlonzoHeaderBody));
        Check<BlockHeaderBody>(babbageHeader, typeof(BabbageHeaderBody));
        Check<TransactionWitnessSet>("A10080", typeof(PostAlonzoTransactionWitnessSet));
        Check<TransactionWitnessSet>("A10180", typeof(PostAlonzoTransactionWitnessSet));
        Check<TransactionWitnessSet>("BF0080FF", typeof(PostAlonzoTransactionWitnessSet));
        Assert.Equal((0UL, false), Facade.Metadata(TransactionWitnessSet.Read(Convert.FromHexString("A10080"))));

        BlockHeader firstHeader = BlockHeader.Read(Convert.FromHexString($"82{alonzoHeader}40"));
        BlockHeader secondHeader = BlockHeader.Read(Convert.FromHexString($"82{babbageHeader}40"));
        _ = Assert.IsType<AlonzoHeaderBody>(firstHeader.HeaderBody.Value);
        _ = Assert.IsType<BabbageHeaderBody>(secondHeader.HeaderBody.Value);
        PostMaryTransaction envelope = PostMaryTransaction.Read(Convert.FromHexString($"84{conway}A10080F5F6"));
        _ = Assert.IsType<ConwayTransactionBody>(envelope.Body.Value);
        _ = Assert.IsType<PostAlonzoTransactionWitnessSet>(envelope.Witnesses.Value);
        ConwayTransactionBody withOutputs = ConwayTransactionBody.Read(Convert.FromHexString($"A300800182{list}{map}0200"));
        _ = Assert.IsType<AlonzoTransactionOutput>(withOutputs.Outputs.ElementAt(0).Value);
        _ = Assert.IsType<PostAlonzoTransactionOutput>(withOutputs.Outputs.ElementAt(1).Value);
        Assert.Equal(389, firstHeader.HeaderBody.Raw.Length + secondHeader.HeaderBody.Raw.Length + envelope.Body.Raw.Length
            + envelope.Witnesses.Raw.Length + withOutputs.Outputs.Sum(output => output.Raw.Length));

        // A checked envelope must have a witness map allowed by the explicitly selected era.
        byte[] modern = Convert.FromHexString($"84{conway}A0F5F6");
        byte[] legacy = Convert.FromHexString($"83{conway}A0F6");
        PostMaryTransaction alonzoTx = Assert.IsType<PostMaryTransaction>(Transaction.Read(modern, Era.Alonzo).Value);
        PostMaryTransaction conwayTx = Assert.IsType<PostMaryTransaction>(Transaction.Read(modern, Era.Conway).Value);
        _ = Assert.IsType<AlonzoTransactionWitnessSet>(alonzoTx.Witnesses.Value);
        _ = Assert.IsType<PostAlonzoTransactionWitnessSet>(conwayTx.Witnesses.Value);
        _ = Assert.IsType<ShelleyTransaction>(Transaction.Read(legacy, Era.Shelley).Value);
        _ = Assert.IsType<AllegraTransaction>(Transaction.Read(legacy, Era.Mary).Value);

        static void Check<T>(string hex, Type? expectedCase = null) where T : ICborType
        {
            byte[] bytes = Convert.FromHexString(hex);
            T decoded = CborSerializer.Deserialize<T>(bytes, out int consumed);
            Assert.Equal(bytes.Length, consumed);
            Assert.Equal(bytes, decoded.Raw.ToArray());
            if (expectedCase is not null)
            {
                Assert.IsType(expectedCase, Assert.IsAssignableFrom<IUnion>(decoded).Value);
            }
            ArrayBufferWriter<byte> output = new();
            GenericSerializationUtil.Write(output, decoded);
            Assert.Equal(bytes, output.WrittenSpan.ToArray());
        }
    }

    [Fact]
    public void RefusalsNameTheUnionsAndKeepTheirHints()
    {
        CborDecodeException output = Assert.Throws<CborDecodeException>(() => TransactionOutput.Read("aa"u8.ToArray()));
        Assert.Equal(OutputPath, output.TypePath);
        CborDecodeException header = Assert.Throws<CborDecodeException>(() => BlockHeaderBody.Read(Convert.FromHexString("89000000000000000000")));
        Assert.Equal(typeof(BlockHeaderBody).FullName, header.TypePath);
        CborDecodeException transaction = Assert.Throws<CborDecodeException>(() => CborSerializer.Deserialize<Transaction>(new byte[] { 0x80 }));
        Assert.Equal(typeof(Transaction).FullName, transaction.TypePath);
        Assert.Equal("registered union shape", transaction.Expected);
        byte[] block = Convert.FromHexString($"8582{BabbageHeaderWire}408080A080");
        CborDecodeException ambiguous = Assert.Throws<CborDecodeException>(() => Block.Read(block));
        Assert.Equal(typeof(Block).FullName, ambiguous.TypePath);
        Assert.Contains("use BlockWithEra.Read or a concrete block reader", ambiguous.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ContextFreeOutputDispatchNeverProducesByron()
    {
        _ = Assert.IsType<AlonzoTransactionOutput>(TransactionOutput.Read(Convert.FromHexString($"82581D{Hash29}00")).Value);
        _ = Assert.IsType<AlonzoTransactionOutput>(TransactionOutput.Read(Convert.FromHexString($"83581D{Hash29}005820{Hash32}")).Value);
        _ = Assert.IsType<PostAlonzoTransactionOutput>(TransactionOutput.Read(Convert.FromHexString($"A200581D{Hash29}0100")).Value);
        ByronTxOut byron = Assert.IsType<ByronTxOut>(ReadByronBlock().TransactionBodies.First().Outputs.First().Value);
        _ = Assert.IsType<AlonzoTransactionOutput>(TransactionOutput.Read(byron.Raw).Value);
    }

    [Fact]
    public void DirectWritersKeepByronBytes()
    {
        TransactionBody body = ReadByronBlock().TransactionBodies.First();
        ByronTx byron = Assert.IsType<ByronTx>(body.Value);
        TransactionOutput output = body.Outputs.First();
        ByronTxOut byronOut = Assert.IsType<ByronTxOut>(output.Value);
        ArrayBufferWriter<byte> writer = new();
        TransactionBody.Write(writer, body);
        Assert.Equal(byron.Raw.ToArray(), writer.WrittenSpan.ToArray());
        writer.Clear();
        TransactionOutput.Write(writer, output);
        Assert.Equal(byronOut.Raw.ToArray(), writer.WrittenSpan.ToArray());
    }

    [Fact]
    public void WritersRefuseMissingCasesAndCasesWithoutBytesExceptWitnessSets()
    {
        ArrayBufferWriter<byte> writer = new();
        _ = Assert.Throws<CborValidationException>(() => Block.Write(writer, default));
        _ = Assert.Throws<CborValidationException>(() => BlockHeaderBody.Write(writer, default));
        _ = Assert.Throws<CborValidationException>(() => Transaction.Write(writer, default));
        _ = Assert.Throws<CborValidationException>(() => TransactionBody.Write(writer, default));
        _ = Assert.Throws<CborValidationException>(() => TransactionOutput.Write(writer, default));
        _ = Assert.Throws<CborValidationException>(() => TransactionWitnessSet.Write(writer, default));
        _ = Assert.Throws<CborValidationException>(() => Block.Write(writer, default(ConwayBlock)));
        _ = Assert.Throws<CborValidationException>(() => BlockHeaderBody.Write(writer, default(BabbageHeaderBody)));
        _ = Assert.Throws<CborValidationException>(() => Transaction.Write(writer, default(PostMaryTransaction)));
        _ = Assert.Throws<CborValidationException>(() => TransactionBody.Write(writer, default(ConwayTransactionBody)));
        _ = Assert.Throws<CborValidationException>(() => TransactionOutput.Write(writer, default(AlonzoTransactionOutput)));
        TransactionWitnessSet[] selectedDefaults =
        [
            new(default(PostAlonzoTransactionWitnessSet)),
            new(default(AlonzoTransactionWitnessSet)),
            new(default(DijkstraTransactionWitnessSet)),
        ];
        Assert.All(selectedDefaults, selected =>
        {
            ArrayBufferWriter<byte> selectedWriter = new();
            TransactionWitnessSet.Write(selectedWriter, selected);
            Assert.Equal(new byte[] { 0xA0 }, selectedWriter.WrittenSpan.ToArray());
            Assert.Equal((0UL, false), Facade.Metadata(selected));
        });
    }

    [Fact]
    public void AlonzoHeaderAccessorsRefuseOnlyMembersFromLaterEras()
    {
        BlockHeaderBody header = AlonzoHeaderBody.Read(Convert.FromHexString(AlonzoHeaderWire));
        Assert.Equal(0UL, header.BlockNumber);
        Assert.Equal(0UL, header.Slot);
        Assert.Null(header.PrevHash);
        Assert.Equal(Convert.FromHexString(IssuerKey), header.IssuerVKey.ToArray());
        Assert.Equal(Convert.FromHexString(VrfKey), header.VrfKey.ToArray());
        Assert.Equal(0UL, header.BlockBodySize);
        Assert.Equal(Convert.FromHexString(Hash32), header.BlockBodyHash.ToArray());
        Assert.Equal(0UL, header.OperationalCertSequenceNumber);
        Assert.Equal(0UL, header.OperationalCertKesPeriod);
        Assert.Empty(header.OperationalCertSigma.ToArray());
        _ = Assert.Throws<NotSupportedException>(() => _ = header.VrfResult);
        Assert.Equal("845820" + Hash32 + "000040", Convert.ToHexString(header.OperationalCert.Raw.Span));
        Assert.Equal("820900", Convert.ToHexString(header.ProtocolVersion.Raw.Span));
    }

    [Fact]
    public void EveryEraAccessorRefusesADefaultUnion()
    {
        (Type Extensions, Type Union, int Count)[] accessors =
        [
            (typeof(BlockExtensions), typeof(Block), 9),
            (typeof(HeaderBodyExtensions), typeof(BlockHeaderBody), 13),
            (typeof(TransactionBodyExtensions), typeof(TransactionBody), 27),
            (typeof(OutputExtensions), typeof(TransactionOutput), 7),
            (typeof(TransactionWitnessSetExtensions), typeof(TransactionWitnessSet), 9),
        ];
        foreach ((Type extensions, Type union, int count) in accessors)
        {
            MethodInfo[] methods = [.. extensions.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(method => method.GetParameters() is [{ ParameterType: Type parameter }] && parameter == union)];
            Assert.Equal(count, methods.Length);
            object?[] arguments = [Activator.CreateInstance(union)];
            foreach (MethodInfo method in methods)
            {
                MethodInfo accessor = method.IsGenericMethodDefinition ? method.MakeGenericMethod(typeof(CborEncodedValue)) : method;
                Exception? error = Record.Exception(() =>
                {
                    if (accessor.Invoke(null, arguments) is IEnumerable values)
                    {
                        foreach (object? value in values)
                        {
                            _ = value;
                        }
                    }
                });
                Exception? reported = error is TargetInvocationException target ? target.InnerException : error;
                Assert.True(reported is CborValidationException, $"{extensions.Name}.{method.Name}: expected CborValidationException, got {reported}");
            }
        }
    }

    private static Block ReadByronBlock() => BlockWithEra.Read(Convert.FromHexString(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "byron2.block")).Trim())).Block;

    private static void AssertSameReaderFailure(CborException expected, CborException actual)
    {
        Assert.Equal(expected.Offset, actual.Offset);
        Assert.Equal(expected.Message, actual.Message);
        Assert.Null(actual.InnerException);
    }

    private static void AssertOutputError(CborDecodeException error, int offset, string expected, string actual)
    {
        Assert.Equal(offset, error.Offset);
        Assert.Equal(OutputPath, NormalizeOutputPath(error.TypePath));
        Assert.Equal(expected, NormalizeOutputPath(error.Expected));
        Assert.Equal(actual, error.Actual);
        Assert.Equal(FormattableString.Invariant($"CBOR {OutputPath} at byte {offset}: expected {expected}; actual {actual}."),
            NormalizeOutputPath(error.Message));
    }

    private static string NormalizeOutputPath(string value) => value.Replace(ParentOutputPath, OutputPath, StringComparison.Ordinal);
}
