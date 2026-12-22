using System.Runtime.ExceptionServices;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Network.Cbor.ChainSync;
using Chrysalis.Network.Cbor.Handshake;
using Chrysalis.Network.Cbor.LocalStateQuery;
using Xunit;

namespace Chrysalis.Network.Tests;

public sealed class X33UnionDispatchTests
{
    internal const string EncodedTxId = "58200000000000000000000000000000000000000000000000000000000000000000";
    internal delegate T Read<T>(ReadOnlyMemory<byte> data, out int consumed);
    internal static readonly Func<NetworkBlockHeader, ShelleyN2NHeader> ShelleyHeader = static value => value is ShelleyN2NHeader item ? item : throw new InvalidOperationException("Expected Shelley header.");
    internal static readonly Func<NetworkBlockHeader, ByronN2NHeader> ByronHeader = static value => value is ByronN2NHeader item ? item : throw new InvalidOperationException("Expected Byron header.");

    [Fact]
    public void NodeToClientAcceptDoesNotProbeByThrowing()
    {
        byte[] bytes = PreprodFixtures.Read("wire/c4-in-p0-001.cbor");
        N2CAcceptVersion value = CheckRead<HandshakeMessage, N2CAcceptVersion>(HandshakeMessage.Read, bytes);
        Assert.Equal(32790, value.Version.Value);
        Assert.Equal(1UL, value.VersionData.NetworkMagic);
    }

    [Fact]
    public void NodeToNodeVersionTableDoesNotProbeByThrowing()
    {
        KeyValuePair<N2NVersion, N2NVersionData> version = Assert.Single(CheckRead<VersionTable, N2NVersionTable>(
            VersionTable.Read, Convert.FromHexString("A10E84182AF500F4")).Value);
        Assert.Equal(14, version.Key.Value);
        Assert.Equal(42UL, version.Value.NetworkMagic);
    }

    [Fact]
    public void AddressQueryDoesNotProbeByThrowing()
    {
        byte[] address = Convert.FromHexString("6011111111111111111111111111111111111111111111111111111111");
        UtxoByAddressQuery query = CheckQuery<UtxoByAddressQuery>(
            Convert.FromHexString("820681581D6011111111111111111111111111111111111111111111111111111111"));
        Assert.Equal(6UL, query.Idx);
        Assert.Equal(address, Assert.Single(query.Addresses).ToArray());
    }

    [Fact]
    public void TransactionInputQueryDoesNotProbeByThrowing()
    {
        UtxoByTxInQuery query = CheckQuery<UtxoByTxInQuery>(
            Convert.FromHexString("820F81825820111111111111111111111111111111111111111111111111111111111111111100"));
        Assert.Equal(15UL, query.Idx);
        Assert.Equal(Convert.FromHexString("825820111111111111111111111111111111111111111111111111111111111111111100"),
            Assert.Single(query.TxIns).Raw.ToArray());
    }

    [Fact]
    public void TransactionInputQueryRejectsEmptyTransactionIdOnRead() =>
        Assert.Throws<CborValidationException>(() => QueryReq.Read(Convert.FromHexString("820F81824000"), out _));

    [Fact]
    public void EncodedHeaderDoesNotProbeByThrowing() =>
        Assert.Equal(new byte[] { 0x82, 0x01, 0x02 }, CheckRead(NetworkBlockHeader.Read, Convert.FromHexString("D81843820102"), ShelleyHeader).Header.Value.ToArray());

    [Theory]
    [InlineData("8101", typeof(BaseQuery), 2)]
    [InlineData("811A80000000", typeof(GlobalQuery), 6)]
    [InlineData("8120", typeof(BaseQuery), 2)]
    [InlineData("8201F6", typeof(BaseQuery), 3)]
    [InlineData("8201F7", typeof(BaseQuery), 3)]
    [InlineData("82018101", typeof(BaseQuery), 4)]
    [InlineData("82018220F6", typeof(BaseQuery), 5)]
    [InlineData("82018220F5", typeof(GlobalQuery), 5)]
    [InlineData("820182208220F6", typeof(BaseQuery), 7)]
    [InlineData("820182208220F5", typeof(GlobalQuery), 7)]
    [InlineData("82182200", typeof(GlobalQuery), 4)] // Pallas/Consensus: GetLedgerPeerSnapshot(All)
    [InlineData("82008200820682182200", typeof(BaseQuery), 10)] // Conway block-query envelope
    [InlineData("820680", typeof(UtxoByAddressQuery), 3)]
    [InlineData("820F80", typeof(UtxoByTxInQuery), 3)]
    [InlineData("82069FFF", typeof(UtxoByAddressQuery), 4)]
    [InlineData("820F9FFF", typeof(UtxoByTxInQuery), 4)]
    [InlineData("9F01FF", typeof(GlobalQuery), 3)]
    [InlineData("9F03F6FF", typeof(BaseQuery), 4)]
    [InlineData("9F03F7FF", typeof(BaseQuery), 4)] // Intentional: X9 omitted the break after undefined.
    [InlineData("8301810100", typeof(GlobalQuery), 5)]
    [InlineData("820681420102", typeof(UtxoByAddressQuery), 6)]
    [InlineData("820181420102", typeof(GlobalQuery), 6)]
    [InlineData("820F81825820000000000000000000000000000000000000000000000000000000000000000000", typeof(UtxoByTxInQuery), 39)]
    [InlineData("820F829F" + EncodedTxId + "00FF82" + EncodedTxId + "01", typeof(UtxoByTxInQuery), 76)] // The next TxIn requires advancing past the first TxIn break.
    [InlineData("820F8183000102", typeof(GlobalQuery), 7)] // Lazy TxIn lookalike with unread third element.
    [InlineData("9F0F8183000102FF", typeof(GlobalQuery), 8)] // Same open query in the unframed outer form.
    [InlineData("820F82830001810203", typeof(GlobalQuery), 9)] // Misaligned lazy TxIn lookalike.
    [InlineData("820F8182" + EncodedTxId + "F817", typeof(UtxoByTxInQuery), 40)] // Legacy raw TxIn with root simple-value F8 17.
    [InlineData("820F8182" + EncodedTxId + "81F817", typeof(UtxoByTxInQuery), 41)] // Legacy raw TxIn with nested simple-value F8 17.
    [InlineData("8206820F8182" + EncodedTxId + "F817", typeof(BaseQuery), 42)] // Wrapped legacy raw TxIn with F8 17.
    [InlineData("82009F0082182200FF", typeof(GlobalQuery), 9)] // Synthetic R1: indefinite level inside complete frame does not rescan.
    [InlineData("9F0082182200FF", typeof(BaseQuery), 7)] // Synthetic R1: definite child below unframed indefinite ancestor makes the one scan.
    [InlineData("8200820082069F0681420102FF", typeof(BaseQuery), 13)] // Synthetic R2: Conway wrapper around indefinite UtxoByAddressQuery.
    [InlineData("82209F0681420102FF", typeof(BaseQuery), 9)] // Synthetic R2: negative BaseQuery around indefinite UtxoByAddressQuery.
    [InlineData("82209F0F8182" + EncodedTxId + "00FF", typeof(BaseQuery), 42)] // Synthetic R2: negative BaseQuery around indefinite UtxoByTxInQuery.
    [InlineData("82009F068000FF", typeof(GlobalQuery), 7)] // Synthetic R2 control: extra item inside indefinite inner array stays Global.
    public void AListArgumentIsAUtxoQueryOnlyUnderItsSelector(string hex, Type expectedType, int expectedConsumed)
    {
        byte[] bytes = Convert.FromHexString(hex);
        QueryReq chosen = ReadWithoutDecodeThrows(QueryReq.Read, bytes, out int consumed);
        CborRecord selected = QueryCase(chosen) ?? throw new InvalidOperationException("Expected a query case.");
        Assert.IsType(expectedType, selected);
        Assert.Equal(expectedConsumed, consumed);
        Assert.Equal(bytes[..expectedConsumed], chosen.Raw.ToArray());
        Assert.Equal(bytes[0] == 0x9F, selected.IsIndefinite);
        if (hex is "8101" or "8120" or "8201F7" or "9F03F7FF")
        {
            Assert.False(Assert.IsType<BaseQuery>(selected).InnerQuery.HasValue);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DeepQueryFailsAtAnOffsetWithinTheRoot(bool complete)
    {
        byte[] bytes = new byte[complete ? 200_002 : 400_000];
        for (int offset = 0; offset < bytes.Length - (complete ? 2 : 0); offset += 2)
        {
            bytes[offset] = 0x82;
        }
        if (complete)
        {
            bytes[^2] = 0x81;
            bytes[^1] = 0x01;
        }
        CborDecodeException error = Assert.Throws<CborDecodeException>(() => QueryReq.Read(bytes, out _));
        Assert.InRange(error.Offset, 1, bytes.Length - 2);
        Assert.Equal(0x82, bytes[error.Offset]);
        Assert.Contains("query nesting", error.Expected, StringComparison.Ordinal);
    }

    [Fact]
    public void PeerSnapshotPreservesArguments()
    {
        byte[] directBytes = Convert.FromHexString("82182200");
        GlobalQuery direct = CheckQuery<GlobalQuery>(directBytes);
        Assert.Equal(34UL, direct.Query);
        Assert.Equal(directBytes, CborSerializer.Serialize(direct));

        byte[] blockBytes = Convert.FromHexString("82008200820682182200");
        BaseQuery block = CheckQuery<BaseQuery>(blockBytes);
        Assert.Equal(0, block.Query);
        BaseQuery shelley = QueryCase<BaseQuery>(block.InnerQuery);
        Assert.Equal(0, shelley.Query);
        BaseQuery conway = QueryCase<BaseQuery>(shelley.InnerQuery);
        Assert.Equal(6, conway.Query);
        GlobalQuery nested = QueryCase<GlobalQuery>(conway.InnerQuery);
        Assert.Equal(direct.Query, nested.Query);
        Assert.Equal(directBytes, nested.Raw.ToArray());
        Assert.Equal(blockBytes, CborSerializer.Serialize(block));
    }

    [Fact]
    public void NegativeSelectorAndNullNestedChildRemainReadable()
    {
        BaseQuery root = QueryCase<BaseQuery>(QueryReq.Read(Convert.FromHexString("820182208220F6")));
        Assert.Equal(1, root.Query);
        BaseQuery first = QueryCase<BaseQuery>(root.InnerQuery);
        Assert.Equal(-1, first.Query);
        Assert.Equal(Convert.FromHexString("82208220F6"), first.Raw.ToArray());
        BaseQuery second = QueryCase<BaseQuery>(first.InnerQuery);
        Assert.Equal(-1, second.Query);
        Assert.Equal(Convert.FromHexString("8220F6"), second.Raw.ToArray());
        Assert.Null(second.InnerQuery);
    }

    [Theory]
    [InlineData("8203A0", typeof(N2NQueryReply))]
    [InlineData("8203A119801782182AF4", typeof(N2CQueryReply))]
    [InlineData("8203A10E84182AF500F4", typeof(N2NQueryReply))]
    public void QueryReplyFamilyComesFromWireKeys(string hex, Type family) =>
        Assert.IsType(family, HandshakeMessage.Read(Convert.FromHexString(hex), out _));

    [Fact]
    public void BareEmptyVersionTableRetainsItsDifferentLegacyTieBreak() =>
        Assert.Empty(CheckRead<VersionTable, N2CVersionTable>(VersionTable.Read, [0xA0]).Value);

    [Fact]
    public void CapturedCliCurrentEraRequestRetainsItsNestedQueryAndBytes()
    {
        const string fixture = "wire/c4-out-p7-003.cbor";
        byte[] frame = PreprodFixtures.Read(fixture);
        Assert.Equal("68405edb339d8c64f9d87213db53255ad341ccb71c6fbcc676c3dd392b1d30f9",
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(frame)));
        Assert.Equal(new byte[] { 0x82, 0x03 }, frame[..2]);
        BaseQuery outer = CheckQuery<BaseQuery>(frame[2..]);
        Assert.Equal(0, outer.Query);
        Assert.Equal(2, QueryCase<BaseQuery>(outer.InnerQuery).Query);
    }

    [Theory]
    [InlineData("F5")]
    [InlineData("8301F5F5")]
    [InlineData("8301198017F5")]
    public async Task MalformedHandshakeIsADecodeErrorNotAPeerRefusal(string hex)
    {
        using ProtocolReplay replay = new(Chrysalis.Network.Core.ProtocolType.Handshake, Convert.FromHexString(hex));
        MiniProtocols.Handshake handshake = new(replay.Channel);
        ProposeVersions offer = HandshakeMessages.ProposeVersions(VersionTables.N2cV10AndAbove(1));
        _ = await Assert.ThrowsAnyAsync<CborDecodeException>(() =>
            handshake.SendAsync<N2CAcceptVersion>(offer, CancellationToken.None));
        Assert.False(handshake.IsDone);
    }

    [Fact]
    public async Task MalformedOutOfAgencyQueryKeepsItsDecodeError()
    {
        using ProtocolReplay replay = new(Chrysalis.Network.Core.ProtocolType.LocalStateQuery, Convert.FromHexString("8203F5"));
        await using MiniProtocols.LocalStateQuery client = new(replay.Channel);
        _ = await Assert.ThrowsAnyAsync<CborDecodeException>(() => client.AcquireAsync(null, CancellationToken.None));
        Assert.False(client.IsAcquired);
    }

    [Theory]
    [InlineData("8203A11980109F16F400FF00")]
    [InlineData("8200A119801684198010F400F5")]
    public void DirectHandshakeDecodeErrorStaysTyped(string hex) =>
        Assert.ThrowsAny<CborDecodeException>(() => HandshakeMessage.Read(Convert.FromHexString(hex), out _));

    [Theory]
    [InlineData("D8189D")]
    [InlineData("98")]
    public void DirectHeaderDecodeErrorStaysTyped(string hex) =>
        Assert.ThrowsAny<CborDecodeException>(() => NetworkBlockHeader.Read(Convert.FromHexString(hex), out _));

    [Theory]
    [InlineData("8204A0", 1)]
    [InlineData("D8188204A0", 3)]
    [InlineData("83011A000100008201F4", 2)]
    [InlineData("8203A1208201F4", 3)]
    public void HandshakeInvalidIndexOrVersionPointsToItsToken(string hex, int offset) =>
        Assert.Equal(offset, Assert.Throws<CborDecodeException>(() => HandshakeMessage.Read(Convert.FromHexString(hex), out _)).Offset);

    [Theory]
    [InlineData("A1208201F4", 1)]
    [InlineData("A11A000100008201F4", 1)]
    public void VersionTableInvalidVersionPointsToItsKey(string hex, int offset) =>
        Assert.Equal(offset, Assert.Throws<CborDecodeException>(() => VersionTable.Read(Convert.FromHexString(hex), out _)).Offset);

    [Fact]
    public void StandaloneHeaderDecodeErrorStaysTyped() =>
        _ = Assert.ThrowsAny<CborDecodeException>(() => CborSerializer.Deserialize<NetworkBlockHeader>(Convert.FromHexString("D81844")));

    [Fact]
    public async Task AcquireStillRejectsAnOutOfAgencyQuery()
    {
        byte[] message = Convert.FromHexString("82038101");
        using ProtocolReplay replay = new(Chrysalis.Network.Core.ProtocolType.LocalStateQuery, message);
        await using MiniProtocols.LocalStateQuery client = new(replay.Channel);
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => client.AcquireAsync(null, CancellationToken.None));
        Assert.StartsWith("Failed to acquire state:", error.Message, StringComparison.Ordinal);
        Assert.False(client.IsAcquired);
    }

    [Fact]
    public void ByronHeaderPrefixAndEncodedBodyArePreserved()
    {
        ByronN2NHeader header = CheckRead(NetworkBlockHeader.Read,
            Convert.FromHexString("82820003D81843820102"), ByronHeader);
        Assert.Equal(new ulong[] { 0, 3 }, header.Prefix);
        Assert.Equal(Convert.FromHexString("820102"), header.Header.Value.ToArray());
    }

    [Theory]
    [InlineData("43820102", typeof(ShelleyN2NHeader))]
    [InlineData("D81943820102", typeof(ShelleyN2NHeader))]
    [InlineData("D818D81843820102", typeof(ShelleyN2NHeader))]
    public void HeaderKindDoesNotTightenAcceptedTagSpellings(string hex, Type family)
    {
        byte[] bytes = Convert.FromHexString(hex);
        NetworkBlockHeader chosen = ReadWithoutDecodeThrows(NetworkBlockHeader.Read, bytes, out int consumed);
        Assert.IsType(family, ShelleyHeader(chosen));
        Assert.Equal(bytes.Length, consumed);
        Assert.Equal(bytes, chosen.Raw.ToArray());
    }

    [Fact]
    public void EmptyUnionsHaveNoRawAndCannotBeWritten()
    {
        Assert.True(default(NetworkBlockHeader).Raw.IsEmpty);
        Assert.True(default(QueryReq).Raw.IsEmpty);
        _ = Assert.Throws<CborValidationException>(() => CborSerializer.Serialize(default(NetworkBlockHeader)));
        _ = Assert.Throws<CborValidationException>(() => CborSerializer.Serialize(default(QueryReq)));
        Assert.False(new BaseQuery(0, null).InnerQuery.HasValue);
        BaseQuery present = new(0, default(QueryReq));
        Assert.True(present.InnerQuery.HasValue);
        _ = Assert.Throws<CborValidationException>(() => CborSerializer.Serialize(present));
    }

    private static readonly Func<QueryReq, CborRecord?>[] QueryCases =
    [
        static query => query is BaseQuery item ? item : null,
        static query => query is GlobalQuery item ? item : null,
        static query => query is UtxoByAddressQuery item ? item : null,
        static query => query is UtxoByTxInQuery item ? item : null
    ];
    internal static CborRecord? QueryCase(QueryReq? value) => value.HasValue
        ? QueryCases.Select(project => project(value.GetValueOrDefault())).FirstOrDefault(static item => item is not null) : null;

    internal static TCase QueryCase<TCase>(QueryReq? value) => Assert.IsType<TCase>(QueryCase(value));

    internal static TCase CheckQuery<TCase>(byte[] original) where TCase : CborRecord =>
        CheckRead(QueryReq.Read, original, static value => QueryCase<TCase>(value));

    internal static TCase CheckRead<TUnion, TCase>(Read<TUnion> read, byte[] original)
        where TUnion : ICborType
        where TCase : TUnion => CheckRead(read, original, static value => Assert.IsType<TCase>(value));

    internal static TCase CheckRead<TUnion, TCase>(Read<TUnion> read, byte[] original, Func<TUnion, TCase> project)
        where TUnion : ICborType
        where TCase : ICborType
    {
        byte[] framed = [.. original, 0];
        TUnion result = ReadWithoutDecodeThrows(read, framed, out int consumed);
        Assert.Equal(original.Length, consumed);
        TUnion generic = CborSerializer.Deserialize<TUnion>(framed, out int genericConsumed);
        Assert.Equal(consumed, genericConsumed);
        Assert.Equal(original, generic.Raw.ToArray());
        TCase selected = project(result);
        Assert.Equal(original, selected.Raw.ToArray());
        return selected;
    }

    internal static T ReadWithoutDecodeThrows<T>(Read<T> read, byte[] data, out int consumed)
    {
        _ = read(data, out _);
        int thread = Environment.CurrentManagedThreadId;
        int throws = 0;
        void Observe(object? sender, FirstChanceExceptionEventArgs args)
        {
            if (Environment.CurrentManagedThreadId == thread && CborError.IsDecodeFailure(args.Exception))
            {
                throws++;
            }
        }
        T result;
        AppDomain.CurrentDomain.FirstChanceException += Observe;
        try
        {
            result = read(data, out consumed);
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= Observe;
        }
        Assert.Equal(0, throws);
        return result;
    }
}
