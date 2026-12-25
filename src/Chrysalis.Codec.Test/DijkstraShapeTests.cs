using Blake2Fast;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Header;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using CScript = Chrysalis.Codec.Types.Cardano.Core.Scripts.Script;

namespace Chrysalis.Codec.Test;

/// <summary>
/// The Dijkstra shapes. Shapes come from the CDDL at the ledger commit 95b369053fd3, bytes from DJ (the capture of cardano-node 11.2.1, pinned by
/// SHA-256), from the ledger's golden transaction (TXG) and from the token lists of its binary golden tests (LG), values from its example (LE) and DJ's manifest.
/// No expected value is read back from Chrysalis's own encoder.
/// </summary>
public class DijkstraShapeTests
{
    // LG's three-key transaction body (Golden.hs, goldenIsPhase2ValidFlag): inputs as an empty tag-258 set, no outputs, fee 0.
    private const string LgBody = "A300D901028001800200";

    private const string Block2Sha = "6ba8d94f7fcd9339acfeab16e08fbffc0f9a2249b8a87885f3c74115482b303f";
    private const string Block3Sha = "d74e9a18a1eb01d7503b3efb6b8a7cbad42d081fd7df85d68505ebf815cb9826";
    private const string ConwayTransactionSha = "15e35eb8559b872f6f00bafc470679ca9f2a2a9b879d6d580565589bbd902d9f";
    private const string GoldenSha = "1d5a8b413456d213ca5a4c3c93bcda106317f9fe00bd9b679a53d7b269acb38d";
    private const string GoldenPath = "UpstreamGoldens/ledger/dijkstra.cbor";

    // DJ block-2 (860 bytes): `82 08 82` envelope and block, the header [header body, KES signature] at 3 to 855, and the block body `83 80 F6 F6` at 856.
    // The header body is `8A` at 4 and its ten fields at 5 to 404; the signature is `59 01 C0` and 448 bytes at 405 to 855.
    private const int HeaderEnd = 856;
    private const int HeaderBodyFields = 5;
    private const int SignatureStart = 405;

    private static byte[] Hex(string hex) => Convert.FromHexString(hex);

    private static string Repeat(string hex, int count) => string.Concat(Enumerable.Repeat(hex, count));

    private static byte[] Golden(string file, string sha256) => EraTests.DijkstraGolden(file, sha256);

    private static byte[] LedgerGolden() => FreshReencodeTests.Verified(
        Path.Combine(FreshReencodeTests.RepositoryRoot(), "src", "Chrysalis.Codec.Test", "TestData", GoldenPath), GoldenSha);

    // A block made of DJ's block-2 envelope and header and the body given.
    private static byte[] BlockWith(string body) => [.. Golden("block-2.cbor", Block2Sha).AsSpan(0, HeaderEnd), .. Hex(body)];

    private static Transaction ReadDijkstra(byte[] bytes) => Transaction.Read(bytes, Era.Dijkstra);

    [Theory]
    [InlineData("block-2.cbor", Block2Sha, 64739UL, 1296023UL, "060b416fd53c32e94b6e45a2b03dd01dcdc914702cefe8993d4a205f471a476a")]
    [InlineData("block-3.cbor", Block3Sha, 64740UL, 1296115UL, "d2bee64317cd514bfbaa2e9b0322d6ce73c62c4a80c17f952c06b667f67e63d2")]
    public void DijkstraBlocksDecodeAndKeepTheirBytes(string file, string sha256, ulong height, ulong slot, string hash)
    {
        byte[] bytes = Golden(file, sha256);
        BlockWithEra block = CborSerializer.Deserialize<BlockWithEra>(bytes);
        Assert.Equal(8, block.EraNumber);
        Assert.Equal(Era.Dijkstra, block.Era);
        Assert.Equal(Era.Dijkstra, block.Block.Era);
        Assert.Equal(slot, block.Block.Slot);
        Assert.Equal(height, block.Block.Height);
        Assert.Equal(hash, block.Block.Hash.ToString());
        Assert.Empty(block.Block.TransactionBodies);
        Assert.Empty(block.Block.TransactionWitnessSets);
        Assert.Equal(0, block.Block.InvalidTransactions()!.Value.Count);
        Assert.Empty(block.Block.AuxiliaryDataSet());
        Assert.Equal(bytes, CborSerializer.Serialize(block));
        _ = Assert.Throws<ArgumentException>(() => BlockWithEra.ReadUnknownEra(bytes));
    }

    // LG's submitted forms (Golden.hs `:296-351`); the flag's offset 12 is LG's failure offset 13 less the item read.
    [Theory]
    [InlineData("83" + LgBody + "A0F6", "DijkstraTransaction")]
    [InlineData("84" + LgBody + "A0F5F6", "DijkstraLegacyTransaction")]
    [InlineData("84" + LgBody + "A0F4F6", null)]
    public void SubmittedFormsFollowTheLedgerGolden(string hex, string? expectedCase)
    {
        byte[] bytes = Hex(hex);
        if (expectedCase is null)
        {
            CborDecodeException error = Assert.Throws<CborDecodeException>(() => ReadDijkstra(bytes));
            Assert.Equal(12, error.Offset);
            Assert.Equal("validity flag true in a submitted Dijkstra transaction", error.Expected);
            return;
        }
        Transaction transaction = ReadDijkstra(bytes);
        Assert.Equal(expectedCase, transaction.Value!.GetType().Name);
        Assert.Equal(bytes, CborSerializer.Serialize(transaction));
    }

    // The accepted transaction of the capture has four elements and the flag `true`: the legacy submitted form, here read under the Dijkstra era.
    // Claimed: the shape fits the CDDL's mempool_transaction; not claimed: that a node read it in this form (it was submitted in the Conway era).
    [Fact]
    public void ConwayTransactionOfTheCaptureReadsUnderBothEras()
    {
        byte[] bytes = Golden("conway.transaction.cbor", ConwayTransactionSha);
        _ = Transaction.Read(bytes, Era.Conway);
        Transaction transaction = ReadDijkstra(bytes);
        Assert.Equal("DijkstraLegacyTransaction", transaction.Value!.GetType().Name);
        Assert.Equal(bytes, CborSerializer.Serialize(transaction));
    }

    [Fact]
    public void LedgerGoldenTransactionReadsAndKeepsItsBytes()
    {
        byte[] bytes = LedgerGolden();
        Transaction transaction = ReadDijkstra(bytes);
        Assert.Equal("DijkstraTransaction", transaction.Value!.GetType().Name);
        Assert.Equal(bytes, CborSerializer.Serialize(transaction));
    }

    // LE's `alwaysSucceeds 3` (the bytes TXG ends with) as Plutus V4: [4, bytes]. The reference holds the same script as tag-24 bytes (reading the output alone
    // is green on the base, the reference being opaque bytes, TransactionOutput.cs:46, so the payload is read as a script too).
    [Theory]
    [InlineData("8204484701000022220011", false)]
    [InlineData("D8184B8204484701000022220011", true)]
    public void PlutusVFourIsScriptCaseFour(string hex, bool reference)
    {
        byte[] bytes = Hex(hex);
        byte[] script = reference ? CborEncodedValue.Read(bytes).Value.ToArray() : bytes;
        CScript read = reference ? CborEncodedValue.Read(bytes).Deserialize<CScript>() : CborSerializer.Deserialize<CScript>(bytes);
        Assert.Equal(Hex("8204484701000022220011"), script);
        Assert.Equal("PlutusV4Script", read.Value!.GetType().Name);
        Assert.Equal(script, CborSerializer.Serialize(read));
    }

    // CDDL `:436`: script_require_guard = (6, credential).
    [Fact]
    public void NativeScriptFormSixReads()
    {
        byte[] bytes = Hex("8206" + "8200" + "581C" + Repeat("66", 28));
        NativeScript script = CborSerializer.Deserialize<NativeScript>(bytes);
        Assert.Equal(6, script.Tag);
        Assert.Equal(bytes, CborSerializer.Serialize(script));
    }

    // The first eleven-element pool registration of TXG (its top-level body), pinned by offset, length and SHA-256 (the golden's own bytes). Its pledge, cost
    // and margin are LE's `exampleStakePoolParams` (shelley.testlib.Examples.hs:483-490): 1, 5 and 1/10.
    [Fact]
    public void PoolRegistrationWithABlsKeyReads()
    {
        const int offset = 2690;
        const int length = 377;
        byte[] slice = LedgerGolden().AsSpan(offset, length).ToArray();
        Assert.Equal("d18144820643b3f73d7a64f1ad47dd4209befb47cd5290c81dc2feb38ad4e5d8", FreshReencodeTests.Sha(slice));
        Assert.Equal(Hex("8B03581C"), slice[..4]);
        Certificate certificate = CborSerializer.Deserialize<Certificate>(slice);
        Assert.Equal(3, certificate.Tag);
        Assert.Equal(500UL, certificate.GetDeposit(2UL, 500UL));
        Assert.Equal(slice, CborSerializer.Serialize(certificate));
    }

    // LG `:244-295`: key 23 holds one sub-transaction (an empty body, an empty witness map, no auxiliary data).
    [Fact]
    public void EraLessBodyReadSeesDijkstraKeys()
    {
        byte[] bytes = Hex("A400D901028001800200178183A200D90102800180A0F6");
        TransactionBody body = CborSerializer.Deserialize<TransactionBody>(bytes);
        Assert.IsNotType<ConwayTransactionBody>(body.Value);
        Assert.Equal(bytes, CborSerializer.Serialize(body));
    }

    // Control: the body of the ledger's Conway golden has keys 19 to 22 and still reads as Conway era-less.
    [Fact]
    public void EraLessBodyReadKeepsConwayKeys()
    {
        byte[] conway = FreshReencodeTests.Verified(
            Path.Combine(FreshReencodeTests.RepositoryRoot(), "src", "Chrysalis.Codec.Test", "TestData", "UpstreamGoldens", "ledger", "conway.cbor"),
            "af8e6ddbe10cf726dd56ffb41a92830bca723954c287413a4c1077774d5679b3");
        PostMaryTransaction transaction = Assert.IsType<PostMaryTransaction>(Transaction.Read(conway, Era.Conway).Value);
        byte[] bodyBytes = transaction.Body.Raw.ToArray();
        TransactionBody body = CborSerializer.Deserialize<TransactionBody>(bodyBytes);
        ConwayTransactionBody conwayBody = Assert.IsType<ConwayTransactionBody>(body.Value);
        Assert.True(conwayBody.VotingProcedures is not null || conwayBody.ProposalProcedures is not null || conwayBody.TreasuryValue is not null || conwayBody.Donation is not null, "The fixture has a key from 19 to 22.");
        Assert.Equal(bodyBytes, CborSerializer.Serialize(body));
    }

    // Under an explicit Dijkstra era each refusal is at the offset of the key or item (the transaction is `83`, the body from 1, its keys from 2).
    [Theory]
    [InlineData("83" + "A4" + "00D9010280" + "0180" + "0200" + "06A0" + "A0F6", 11)] // body key 6 (Conway on refuses it)
    [InlineData("83" + "A4" + "00D9010280" + "0180" + "0200" + "181C00" + "A0F6", 11)] // body key 28 (the keys end at 27)
    [InlineData("83" + LgBody + "A10980" + "F6", 12)] // witness key 9 (the keys end at 8)
    [InlineData("83" + LgBody + "A10581" + "8400000082" + "0000" + "F6", 13)] // redeemers as a list (LG: "List encoding of redeemers not supported starting with PV 12")
    [InlineData("83" + "A4" + "00D9010280" + "0180" + "0200" + "0200" + "A0F6", 11)] // body key 2 twice
    public void ExplicitDijkstraEraRefusesAtTheKey(string hex, int offset)
    {
        byte[] bytes = Hex(hex);
        CborDecodeException error = Assert.Throws<CborDecodeException>(() => ReadDijkstra(bytes));
        Assert.Equal(offset, error.Offset);
    }

    // LG `:352-412`: in a block the flag follows the auxiliary data; the mempool position (before it) is not a block transaction.
    [Theory]
    [InlineData("A0F6F5", "valid")]
    [InlineData("A0F6F4", "invalid")]
    [InlineData("A0F5F6", "legacy flag")]
    public void BlockTransactionsCarryTheFlagLast(string tail, string expectation)
    {
        BlockWithEra block = CborSerializer.Deserialize<BlockWithEra>(BlockWith("8381" + "84" + LgBody + tail + "F6F6"));
        if (expectation == "legacy flag")
        {
            _ = Assert.Throws<CborDecodeException>(() => block.Block.AuxiliaryDataSet());
            return;
        }
        _ = Assert.Single(block.Block.TransactionBodies);
        int[] invalid = expectation == "valid" ? [] : [0];
        int[] seen = [.. block.Block.InvalidTransactions()!.Value];
        Assert.Equal(invalid, seen);
    }

    // The twelve-field header body of the CDDL (ten fields of DJ's 64739 header, then `F4` and `F6`) reads as the Dijkstra case: each member read through
    // the union gives what DJ's own ten-field header gives, and the two new fields read as false and nil.
    [Fact]
    public void TwelveFieldHeaderBodyReads()
    {
        BlockHeaderBody twelve = BlockHeaderBody.Read(TwelveFieldHeaderBody());
        BlockHeaderBody ten = BlockHeaderBody.Read(Golden("block-2.cbor", Block2Sha).AsMemory(HeaderBodyFields - 1, SignatureStart - HeaderBodyFields + 1));
        DijkstraHeaderBody dijkstra = Assert.IsType<DijkstraHeaderBody>(twelve.Value);
        _ = Assert.IsType<BabbageHeaderBody>(ten.Value);
        Assert.Equal(Members(ten), Members(twelve));
        Assert.Equal((64739UL, 1296023UL, 12UL), (twelve.BlockNumber, twelve.Slot, twelve.ProtocolVersion.Major));
        Assert.False(dijkstra.BodyContainsLeiosCertificate);
        Assert.Null(dijkstra.EndorserBlockAnnouncement);
    }

    private static string[] Members(BlockHeaderBody body) =>
    [
        $"{body.BlockNumber} {body.Slot} {body.PrevHash} {body.BodySize} {body.BodyHash} {body.OperationalCertSequenceNumber} {body.OperationalCertKesPeriod}",
        Convert.ToHexString(body.IssuerVkey.Span), Convert.ToHexString(body.VrfVkey.Span), Convert.ToHexString(body.VrfResult.Raw.Span),
        Convert.ToHexString(body.OperationalCertSigma.Span), Convert.ToHexString(body.OperationalCert.Raw.Span), Convert.ToHexString(body.ProtocolVersion.Raw.Span)
    ];

    private static byte[] TwelveFieldHeaderBody()
    {
        byte[] block = Golden("block-2.cbor", Block2Sha);
        return [0x8C, .. block.AsSpan(HeaderBodyFields, SignatureStart - HeaderBodyFields), 0xF4, 0xF6];
    }

    // A tag-8 block whose header has twelve fields reads its header, and its slot and height come from the Dijkstra header body.
    // (862 bytes: `82 08 82`, the header `82 8C` + the ten fields + `F4 F6` + the KES signature, `83 80 F6 F6`.)
    [Fact]
    public void TwelveFieldHeaderBlockReadsItsHeader()
    {
        byte[] block = Golden("block-2.cbor", Block2Sha);
        byte[] twelve = [0x82, 0x08, 0x82, 0x82, .. TwelveFieldHeaderBody(), .. block.AsSpan(SignatureStart, HeaderEnd - SignatureStart), 0x83, 0x80, 0xF6, 0xF6];
        Assert.Equal(862, twelve.Length);
        Assert.Equal("d379ac9f10893b5fcf61330978edeeb68057eced5594792cc30a69e69d258b57", FreshReencodeTests.Sha(twelve));
        BlockWithEra decoded = CborSerializer.Deserialize<BlockWithEra>(twelve);
        Assert.Equal(8, decoded.EraNumber);
        _ = Assert.IsType<DijkstraHeaderBody>(decoded.Block.Header.HeaderBody.Value);
        Assert.Equal((64739UL, 1296023UL), (decoded.Block.Height, decoded.Block.Slot));
    }

    // The four list enumerators pick the era by hand, so a new case would give an empty foreach and no compile error. A block of two Dijkstra
    // transactions (one valid with an input and an output, one invalid and empty) is walked by foreach and through IEnumerable<T>.
    [Fact]
    public void DijkstraBlockListsEnumerateThroughBothPaths()
    {
        string input = "82" + "5820" + Repeat("11", 32) + "00";
        string output = "82" + "581D" + "61" + Repeat("22", 28) + "1A000F4240";
        string first = "A3" + "00" + "81" + input + "01" + "81" + output + "0200";
        BlockWithEra block = CborSerializer.Deserialize<BlockWithEra>(BlockWith("8382" + "84" + first + "A0F6F5" + "84" + LgBody + "A0F6F4" + "F6F6"));

        List<(string Body, string[] Inputs, string[] Outputs)> walked = [];
        foreach (TransactionBody body in block.Block.TransactionBodies)
        {
            List<string> inputs = [];
            foreach (TransactionInput each in body.Inputs) { inputs.Add(Convert.ToHexString(each.Raw.Span)); }
            List<string> outputs = [];
            foreach (TransactionOutput each in body.Outputs) { outputs.Add(Convert.ToHexString(each.Raw.Span)); }
            walked.Add((Convert.ToHexString(body.Raw.Span), [.. inputs], [.. outputs]));
        }
        List<(string Body, string[] Inputs, string[] Outputs)> linq =
        [
            .. block.Block.TransactionBodies.Select(static body => (Convert.ToHexString(body.Raw.Span),
                body.Inputs.Select(static each => Convert.ToHexString(each.Raw.Span)).ToArray(),
                body.Outputs.Select(static each => Convert.ToHexString(each.Raw.Span)).ToArray()))
        ];
        Assert.Equal(2, walked.Count);
        Assert.Equal(first, walked[0].Body);
        Assert.Equal([input], walked[0].Inputs);
        Assert.Equal([output], walked[0].Outputs);
        Assert.Equal(LgBody, walked[1].Body);
        Assert.Empty(walked[1].Inputs);
        Assert.Empty(walked[1].Outputs);
        Assert.Equal(walked, linq, static (left, right) => left.Body == right.Body && left.Inputs.SequenceEqual(right.Inputs) && left.Outputs.SequenceEqual(right.Outputs));

        List<string> sets = [];
        foreach (TransactionWitnessSet set in block.Block.TransactionWitnessSets) { sets.Add(Convert.ToHexString(set.Raw.Span)); }
        Assert.Equal(["A0", "A0"], sets);
        List<string> linqSets = [.. block.Block.TransactionWitnessSets.Select(static set => Convert.ToHexString(set.Raw.Span))];
        Assert.Equal(sets, linqSets);
    }

    // ---- The new types and members, by name ----

    private const string HashTxSha = "8f4b69bf93ef766bcc7aff533866878cf2ae4a52c6a27f123f7837665db232ae";

    // DJ's blocks (node 11.2.1) carry a ten-field header body, Babbage's case, where node 12.0.0 writes twelve; their headers carry protocol version (12, 0).
    [Theory]
    [InlineData("block-2.cbor", Block2Sha)]
    [InlineData("block-3.cbor", Block3Sha)]
    public void DijkstraBlocksAreTheNewCaseWithAnEmptyBody(string file, string sha256)
    {
        DijkstraBlock block = Assert.IsType<DijkstraBlock>(CborSerializer.Deserialize<BlockWithEra>(Golden(file, sha256)).Block.Value);
        BabbageHeaderBody header = Assert.IsType<BabbageHeaderBody>(block.Header.HeaderBody.Value);
        Assert.Equal(12UL, header.ProtocolVersion.Major);
        Assert.Equal(0UL, header.ProtocolVersion.Minor);
        Assert.Empty(block.Body.Transactions);
        Assert.Null(block.Body.LeiosCertificate);
        Assert.Null(block.Body.PerasCertificate);
    }

    // TXG, the ledger's golden transaction, with every key of its body read. Values are LE's (`Examples.hs:264-360`, `:483-490`) and the golden's own bytes;
    // the hashes and account bytes below are cut from the golden (SHA-256 pinned above), not produced by this code.
    [Fact]
    public void LedgerGoldenTransactionEveryField()
    {
        DijkstraTransaction transaction = Assert.IsType<DijkstraTransaction>(ReadDijkstra(LedgerGolden()).Value);
        DijkstraTransactionBody typed = transaction.Body;
        TransactionBody body = typed;

        // Keys 0 to 5, 7 to 9, 11, 13 to 23, 25 and 26: each is present and reads. Neither 24 nor 27 is there.
        object?[] present =
        [
            typed.TimeToLive, typed.Certificates, typed.Withdrawals, typed.AuxiliaryDataHash, typed.ValidityIntervalStart, typed.Mint, typed.ScriptDataHash,
            typed.Collateral, typed.NetworkId, typed.CollateralReturn, typed.TotalCollateral, typed.ReferenceInputs, typed.VotingProcedures,
            typed.ProposalProcedures, typed.TreasuryValue, typed.Donation, body.Guards, body.SubTransactions, body.DirectDeposits, body.AccountBalanceIntervals
        ];
        Assert.All(present, static item => Assert.NotNull(item));
        _ = Assert.Single(typed.Inputs);
        Assert.Equal(11, typed.Outputs.Count);
        Assert.Null(body.GetRequiredTopLevelGuards());
        Assert.Null(body.StartingAccountBalanceIntervals);
        Assert.Null(body.RequiredSigners);

        // Three guards, credential types 0, 0, 1 in this order (LE: key hashes 211 and 212, then script hash 213).
        string[] guards = [.. body.Guards!.Value.Select(static guard => Assert.IsType<Credential>(guard.Value)).Select(static each => $"{each.Type}:{each.Hash}")];
        Assert.Equal(
        [
            "0:5977959ed9df654e13c265eff44e1c8b045a531c577e777ac0dcafe2",
            "0:f81ce66e0f52da5ca48193386e7511fde5b030a307b4c3681736c6f0",
            "1:c28625280779716c698cc343cb9f247fe8f466fdfcd17274e61aeae9"
        ], guards);

        // One direct deposit of 1,000,000; three balance intervals (LE: 500 and no bound, no bound and 10,000, 100 and 5,000).
        KeyValuePair<RewardAccount, ulong> deposit = Assert.Single(body.DirectDeposits!.Value);
        Assert.Equal("E11F9D87172A78F61F248F28AE56B99C091B58236329802D8D48A909C6", Convert.ToHexString(deposit.Key.Value.Span));
        Assert.Equal(1_000_000UL, deposit.Value);
        Dictionary<string, (ulong? Lower, ulong? Upper)> intervals = body.AccountBalanceIntervals!.Value.ToDictionary(
            static entry => Convert.ToHexString(entry.Key.Value.Span),
            static entry => { AccountBalanceBounds bounds = Assert.IsType<AccountBalanceBounds>(entry.Value.Value); return (bounds.InclusiveLowerBound, bounds.ExclusiveUpperBound); });
        Assert.Equal(3, intervals.Count);
        Assert.Equal((500UL, null), intervals["E1415082A4D7A407BB3837BCA2179336D8F9FA51FC4EECBA911EAD8407"]);
        Assert.Equal((null, 10_000UL), intervals["E101A1D395ABB1BAA33C53D26889D484437301CBBA548C0FA0D28B4BD7"]);
        Assert.Equal((100UL, 5_000UL), intervals["F1A9BFEE58B8BDA1A3DF2861735BAACB11B594C51DCFE49A4F2A6EA1C4"]);

        // One sub-transaction; its body has two required top-level guards, one with nil and one with a datum (LE `:268-274`).
        DijkstraSubTransaction sub = Assert.Single(body.SubTransactions!.Value);
        (int Type, string Hash, bool HasDatum, string Datum)[] required =
        [
            .. sub.Body.RequiredTopLevelGuards!.Select(static entry => (entry.Key.Type, entry.Key.Hash.ToString(), entry.Value.Datum is not null,
                entry.Value.Datum is { } datum ? Convert.ToHexString(CborSerializer.Serialize(datum)) : ""))
                .OrderBy(static entry => entry.Type)
        ];
        Assert.Equal(
        [
            (0, "f81ce66e0f52da5ca48193386e7511fde5b030a307b4c3681736c6f0", false, ""),
            (1, "c28625280779716c698cc343cb9f247fe8f466fdfcd17274e61aeae9", true, "D8799F9F00FFA1014131FF")
        ], required);

        // The pool registration with a BLS key: pledge 1, cost 5, margin 1/10 (`sppMargin`, LE `:490`), a key of 96 bytes and a proof of 48, in a transaction whose fee is 3 (`Coin 3`, LE `:390-391`).
        PoolRegistrationWithBlsKey pool = Assert.Single(typed.Certificates!.Value.Select(static certificate => certificate.Value).OfType<PoolRegistrationWithBlsKey>());
        Assert.Equal(1UL, pool.Pledge);
        Assert.Equal(5UL, pool.Cost);
        Assert.Equal((1UL, 10UL), (pool.Margin.Numerator, pool.Margin.Denominator));
        Assert.Equal(3UL, typed.Fee);
        Assert.Equal(96, pool.BlsKey!.Value.PublicKey.Length);
        Assert.Equal(48, pool.BlsKey!.Value.PossessionProof.Length);

        // An output whose reference script is Plutus V4 (the bytes of LE's `alwaysSucceeds 3`).
        PostAlonzoTransactionOutput withV4 = Assert.Single(typed.Outputs.Select(static output => output.Value).OfType<PostAlonzoTransactionOutput>(),
            static output => output.ScriptRef is { } script && script.Deserialize<CScript>().Value is PlutusV4Script);
        Assert.Equal(Hex("4701000022220011"), withV4.ScriptRef!.Value.Deserialize<CScript>().Value is PlutusV4Script v4 ? v4.ScriptBytes.ToArray() : []);

        // The witness set: V4 scripts (key 8) and the guarding redeemer, key (6, 3), added to the example's other purposes (LE `:319-322`, `<>~`): units (5000, 5000), data `Constr 1 [[1], {2: h'32'}]` (LE `:300-305`).
        TransactionWitnessSet witnesses = transaction.Witnesses;
        Assert.Equal(Hex("4701000022220011"), Assert.Single(witnesses.PlutusV4Scripts!.Value).ToArray());
        RedeemerMap redeemers = Assert.IsType<RedeemerMap>(witnesses.Redeemers!.Value.Value);
        KeyValuePair<RedeemerKey, RedeemerValue> redeemer = Assert.Single(redeemers.Value, static entry => entry.Key.Tag == 6);
        Assert.Equal((6, 3UL), (redeemer.Key.Tag, redeemer.Key.Index));
        Assert.Equal((5000UL, 5000UL), (redeemer.Value.ExUnits.Mem, redeemer.Value.ExUnits.Steps));
        Assert.Equal(Hex("D87A9F9F01FFA1024132FF"), CborSerializer.Serialize(redeemer.Value.Data));

        // The auxiliary data: key 5, after keys 0 to 4, holds one script (the scan of the raw bytes finds it).
        Assert.Equal(Hex("4701000022220011"), Assert.Single(transaction.AuxiliaryData!.Value.PlutusV4Scripts!.Value).ToArray());
    }

    // The ledger hashes a Dijkstra transaction as Blake2b-256 of the hashes of its body, its witness set and its auxiliary data, then the flag byte
    // (`src/Tx.hs:461-470`). The result is `hashtx.hex`: the three slices are the ledger's, byte for byte.
    [Fact]
    public void LedgerHashOfTheGoldenTransaction()
    {
        DijkstraTransaction transaction = Assert.IsType<DijkstraTransaction>(ReadDijkstra(LedgerGolden()).Value);
        byte[] parts =
        [
            .. Blake2b.HashData(32, transaction.Body.Raw.Span),
            .. Blake2b.HashData(32, transaction.Witnesses.Raw.Span),
            .. Blake2b.HashData(32, transaction.AuxiliaryData!.Value.Raw.Span),
            0xF5
        ];
        string expected = System.Text.Encoding.ASCII.GetString(FreshReencodeTests.Verified(
            Path.Combine(FreshReencodeTests.RepositoryRoot(), "src", "Chrysalis.Codec.Test", "TestData", "dijkstra-ledger-hashtx.hex"), HashTxSha)).Trim();
        Assert.Equal(expected, Convert.ToHexStringLower(Blake2b.HashData(32, parts)));
    }

    [Theory]
    [InlineData("A0F6F5", true)]
    [InlineData("A0F6F4", false)]
    public void BlockBodyOfOneTransactionKeepsItsFlag(string tail, bool valid)
    {
        DijkstraBlockBody body = DijkstraBlockBody.Read(Hex("8381" + "84" + LgBody + tail + "F6F6"));
        Assert.Equal(valid, Assert.Single(body.Transactions).IsValid);
    }

    [Fact]
    public void BodyWithASubTransactionReadsIt()
    {
        DijkstraTransactionBody body = DijkstraTransactionBody.Read(Hex("A400D901028001800200178183A200D90102800180A0F6"));
        DijkstraSubTransaction sub = Assert.Single(body.SubTransactions!.Value);
        Assert.Empty(sub.Body.Inputs);
        Assert.Empty(sub.Body.Outputs);
        Assert.Equal(Hex("A0"), sub.Witnesses.Raw.ToArray());
        Assert.Null(sub.AuxiliaryData);
    }

    // CDDL `:644`: a guard may be a bare key hash, and `RequiredSigners` is null for the new case; a Conway body has no guards.
    [Fact]
    public void KeyHashGuardsReadThroughGuards()
    {
        TransactionBody body = DijkstraTransactionBody.Read(Hex("A4" + LgBody[2..] + "0ED9010281581C" + Repeat("66", 28)));
        GuardKeyHash guard = Assert.IsType<GuardKeyHash>(Assert.Single(body.Guards!.Value).Value);
        Assert.Equal(Hex(Repeat("66", 28)), guard.Hash.ToArray());
        Assert.Null(body.RequiredSigners);
    }

    [Fact]
    public void ConwayBodyHasNoGuards()
    {
        TransactionBody body = ConwayTransactionBody.Read(Hex(LgBody));
        Assert.Null(body.Guards);
    }

    // CDDL `:860`, `src/Scripts.hs:684-688`: an interval that is one amount.
    [Fact]
    public void BalanceIntervalOfOneAmountReads()
    {
        byte[] bytes = Hex("A4" + LgBody[2..] + "181A" + "A1" + "581D" + "E1" + Repeat("77", 28) + "190100");
        DijkstraTransactionBody body = DijkstraTransactionBody.Read(bytes);
        KeyValuePair<RewardAccount, AccountBalanceInterval> entry = Assert.Single(body.AccountBalanceIntervals!.Value);
        Assert.Equal(Hex("E1" + Repeat("77", 28)), entry.Key.Value.ToArray());
        Assert.Equal(256UL, Assert.IsType<AccountBalanceExact>(entry.Value.Value).Amount);
        Assert.Equal(bytes, CborSerializer.Serialize(body));
    }

    [Fact]
    public void DijkstraWitnessSetGivesItsPlutusV4Scripts()
    {
        TransactionWitnessSet set = DijkstraTransactionWitnessSet.Read(Hex("A108D9010281484701000022220011"));
        Assert.Equal(Hex("4701000022220011"), Assert.Single(set.PlutusV4Scripts!.Value).ToArray());
    }

    [Fact]
    public void ConwayWitnessSetHasNoPlutusV4Scripts()
    {
        TransactionWitnessSet set = PostAlonzoTransactionWitnessSet.Read(Hex("A0"));
        Assert.Null(set.PlutusV4Scripts);
    }

    // Key 5 of the auxiliary data has no generated member, so it stays in the map's raw bytes: the map re-encodes exactly and PlutusV4Scripts() scans the scripts out.
    // Keys 4 and 5 hold different scripts in the hand-written rows, so a scan of the wrong key fails; the row with `nil` at key 5 reads as no scripts, as a member did.
    [Theory]
    [InlineData("D90103A2" + "04" + "8141AA" + "05" + "8141BB", "BB")]
    [InlineData("D90103BF" + "05" + "8141BB" + "04" + "8141AA" + "FF", "BB")]
    [InlineData("D90103A3" + "00" + "A1016161" + "05" + "8241014102" + "03" + "8141AA", "01,02")]
    [InlineData("D90103A1" + "04" + "8141AA", null)]
    [InlineData("D90103A1" + "05" + "F6", null)]
    public void KeyFiveOfAuxiliaryDataStaysInItsBytes(string hex, string? scripts)
    {
        byte[] bytes = Hex(hex);
        AuxiliaryData data = AuxiliaryData.Read(bytes);
        Assert.True(data is PostAlonzoAuxiliaryDataMap);
        Assert.Equal(bytes, CborSerializer.Serialize(data));
        Assert.Equal(scripts, data.PlutusV4Scripts is { } set ? string.Join(',', set.Select(static script => Convert.ToHexString(script.Span))) : null);
    }

    // A repeated key 5 is refused, as a repeated key of a member is.
    [Fact]
    public void RepeatedKeyFiveOfAuxiliaryDataIsRefused() => _ = Assert.Throws<CborDecodeException>(() => AuxiliaryData.Read(Hex("D90103A205800580")));

    // Index 3 keeps its ten-element case (the TXG certificate without its key) and reads the eleven-element form with `nil` as no key (`core.State.StakePool.hs:754-756`).
    [Fact]
    public void PoolRegistrationWithoutAKeyKeepsTheTenElementCase()
    {
        byte[] slice = TxgBlsCertificate();
        byte[] ten = [0x8A, .. slice.AsSpan(1, 65), .. slice.AsSpan(215)];
        Certificate certificate = CborSerializer.Deserialize<Certificate>(ten);
        PoolRegistration pool = Assert.IsType<PoolRegistration>(certificate.Value);
        Assert.Equal(1UL, pool.Pledge);
        Assert.Equal(ten, CborSerializer.Serialize(certificate));
    }

    [Fact]
    public void PoolRegistrationWithANilKeyReadsWithNoKey()
    {
        byte[] slice = TxgBlsCertificate();
        byte[] nil = [0x8B, .. slice.AsSpan(1, 65), 0xF6, .. slice.AsSpan(215)];
        Certificate certificate = CborSerializer.Deserialize<Certificate>(nil);
        PoolRegistrationWithBlsKey pool = Assert.IsType<PoolRegistrationWithBlsKey>(certificate.Value);
        Assert.Null(pool.BlsKey);
        Assert.Equal(1UL, pool.Pledge);
        Assert.Equal(nil, CborSerializer.Serialize(certificate));
    }

    // The first eleven-element pool registration of TXG: `8B 03 581C`, the operator (28 bytes), `5820`, the VRF hash (32), then the key `82 5860`+96 `5830`+48 at 66 to 214.
    private static byte[] TxgBlsCertificate()
    {
        byte[] slice = LedgerGolden().AsSpan(2690, 377).ToArray();
        Assert.Equal(Hex("825860"), slice[66..69]);
        Assert.Equal(Hex("5830"), slice[165..167]);
        return slice;
    }

    // A freshly made V4 script serialises to the ledger's bytes, bare and as a reference, and reads back as case 4 of `Script`.
    [Theory]
    [InlineData(false, "8204484701000022220011")]
    [InlineData(true, "D8184B8204484701000022220011")]
    public void FreshPlutusVFourScriptSerialisesToTheLedgersBytes(bool reference, string expected)
    {
        PlutusV4Script script = PlutusV4Script.Create(Hex("4701000022220011"));
        byte[] bare = CborSerializer.Serialize(script);
        byte[] fresh = reference ? CborSerializer.Serialize(CborEncodedValue.Create(bare)) : bare;
        Assert.Equal(Hex(expected), fresh);
        CScript read = reference ? CborEncodedValue.Read(fresh).Deserialize<CScript>() : CborSerializer.Deserialize<CScript>(fresh);
        PlutusV4Script v4 = Assert.IsType<PlutusV4Script>(read.Value);
        Assert.Equal(4, v4.Tag);
        Assert.Equal(script.ScriptBytes.ToArray(), v4.ScriptBytes.ToArray());
    }
}
