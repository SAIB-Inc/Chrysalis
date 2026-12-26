using System.Collections;
using System.Reflection;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Tx.Extensions;
using Xunit;
using Acceptance = AikenLang.AcceptanceTest079.Blueprint;
using Acme = AcmeContract.Blueprint;
using BlueprintAddress = CborVectors.CborVectors.Blueprint.Address;
using BlueprintCredential = CborVectors.CborVectors.Blueprint.ICredential;
using Params = Fixtures.Params.Blueprint;
using Shape = Fixtures.Shapes.Blueprint;
using WalletAddress = Chrysalis.Wallet.Models.Addresses.Address;

namespace Chrysalis.Codec.Blueprint.Test;

/// <summary>
/// Verifies that the blueprint source generator produces correct types.
/// </summary>
public class BlueprintGenerationTests
{
    /// <summary>
    /// Verifies that all seven Ticket fields have the expected types and values.
    /// </summary>
    [Fact]
    public void TicketHasSevenFields()
    {
        PlutusBoundedBytes bytes = PlutusBoundedBytes.Create(new byte[] { 1 });
        Shape.ICredential payment = new Shape.VerificationKey(Field0: bytes);
        Shape.Address owner = new(Payment: payment, Stake: None<Shape.IReferenced>.Create());
        Shape.Asset asset = new(Policy: bytes, Name: bytes);
        Some<Shape.Asset> fallback = Some<Shape.Asset>.Create(asset);
        CborList<Shape.TupleByteArrayInt> routes = CborList.Create<Shape.TupleByteArrayInt>([new(Field0: bytes, Field1: PlutusInt.Create(2))]);
        CborList<CborOption<PlutusBigInt>> limits = CborList.Create<CborOption<PlutusBigInt>>([Some<PlutusBigInt>.Create(PlutusInt.Create(3))]);
        CborList<PlutusBigInt> weights = CborList.Create<PlutusBigInt>([PlutusInt.Create(4)]);
        CborList<Shape.Asset> assets = CborList.Create([asset]);
        Shape.Ticket ticket = new(Owner: owner, Memo: None<PlutusBoundedBytes>.Create(), Fallback: fallback,
            Routes: routes, Limits: limits, Weights: weights, Assets: assets);

        Assert.Equal(owner, ticket.Owner);
        _ = Assert.IsType<None<PlutusBoundedBytes>>(GeneratedOption.Of(ticket.Memo).Value);
        Assert.Equal(fallback, GeneratedOption.Of(ticket.Fallback).Value);
        Assert.Equal(routes, ticket.Routes);
        Assert.Equal(limits, ticket.Limits);
        Assert.Equal(weights, ticket.Weights);
        Assert.Equal(assets, ticket.Assets);
        byte[] fallbackBytes = CborSerializer.Serialize<CborOption<Shape.Asset>>(fallback);
        CborOption<Shape.Asset> roundFallback = CborSerializer.Deserialize<CborOption<Shape.Asset>>(fallbackBytes);
        _ = Assert.IsType<Some<Shape.Asset>>(roundFallback.Value);
        Assert.Equal(fallbackBytes, CborSerializer.Serialize(roundFallback));
        byte[] limitsBytes = CborSerializer.Serialize(limits);
        CborList<CborOption<PlutusBigInt>>? roundLimits = CborSerializer.Deserialize<CborList<CborOption<PlutusBigInt>>?>(limitsBytes);
        Assert.NotNull(roundLimits);
        Assert.Equal(limitsBytes, CborSerializer.Serialize(roundLimits.Value));
    }

    /// <summary>
    /// Verifies that the PoolAction union includes the fieldless Pause and Resume cases.
    /// </summary>
    [Fact]
    public void PoolActionHasCasesWithoutFields()
    {
        Assert.Equal("D87980", Convert.ToHexString(CborSerializer.Serialize<Shape.IPoolAction>(new Shape.Pause())));
        Assert.Equal("D87A80", Convert.ToHexString(CborSerializer.Serialize<Shape.IPoolAction>(new Shape.Resume())));
    }

    /// <summary>
    /// Verifies validator constants are generated from the blueprint.
    /// </summary>
    [Fact]
    public void ValidatorConstantsAreGenerated() => Assert.Equal("v3", Shape.MarketMarketSpend.PlutusVersion);

    [Fact]
    public void ScriptPropertyReturnsValidPlutusV3Script()
    {
        Script script = Shape.MarketMarketSpend.Script;
        Assert.NotNull(script.Value);
        Assert.IsType<PlutusV3Script>(script.Value);
    }

    [Fact]
    public void ScriptHashMatchesConstant()
    {
        Script script = Shape.MarketMarketSpend.Script;
        Assert.Equal(Shape.MarketMarketSpend.Hash, script.HashHex(), StringComparer.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(0, "10")]
    [InlineData(1, "30")]
    public void GetAddressDelegatesToTheStakeCredentialKind(int kind, string header)
    {
        const string stakeHex = "22222222222222222222222222222222222222222222222222222222";
        byte[] expected = Convert.FromHexString(header + Shape.MarketMarketSpend.Hash + stakeHex);
        Assert.Equal(expected, Shape.MarketMarketSpend.GetAddress(NetworkType.Testnet, Credential.Create(kind, new Hash28(Convert.FromHexString(stakeHex)))).ToBytes());
    }
}

/// <summary>
/// Tests for the owned blueprint covering the generator's type shapes.
/// </summary>
public class ShapesBlueprintTests
{
    private static PlutusBoundedBytes Bytes(byte value) => PlutusBoundedBytes.Create(new byte[] { value });

    [Fact]
    public void PoolStateHasEightFields()
    {
        Shape.TupleByteArrayByteArrayInt deposit = new(Field0: Bytes(0x01), Field1: Bytes(0x02), Field2: PlutusInt.Create(100));
        Assert.Equal(CborSerializer.Serialize(deposit), Shape.TupleByteArrayByteArrayInt.Create(Bytes(0x01), Bytes(0x02), PlutusInt.Create(100)).Raw.ToArray());
        Shape.TupleByteArrayByteArrayInt quote = new(Field0: Bytes(0x03), Field1: Bytes(0x04), Field2: PlutusInt.Create(200));
        Shape.TupleTupleByteArrayByteArrayIntTupleByteArrayByteArrayInt reserves = new(Field0: deposit, Field1: quote);
        Shape.PoolState state = new(
            Id: Bytes(0x05),
            Reserves: reserves,
            Shares: PlutusInt.Create(300),
            FeeIn: PlutusInt.Create(3),
            FeeOut: PlutusInt.Create(4),
            Admin: Some<Shape.IPolicy>.Create(new Shape.After(Time: PlutusInt.Create(500))),
            OpensAt: PlutusInt.Create(100),
            ProtocolCut: PlutusInt.Create(1));

        Assert.Equal(reserves, state.Reserves);
        CborOption<Shape.IPolicy> admin = GeneratedOption.Of(state.Admin);
        _ = Assert.IsType<Some<Shape.IPolicy>>(admin.Value);
        byte[] adminBytes = CborSerializer.Serialize(admin);
        CborOption<Shape.IPolicy> roundAdmin = CborSerializer.Deserialize<CborOption<Shape.IPolicy>>(adminBytes);
        _ = Assert.IsType<Some<Shape.IPolicy>>(roundAdmin.Value);
        Assert.Equal(adminBytes, CborSerializer.Serialize(roundAdmin));
    }

    [Fact]
    public void OrderUnionHasSixVariants()
    {
        Shape.TupleByteArrayByteArrayInt amount = new(Field0: Bytes(0x01), Field1: Bytes(0x02), Field2: PlutusInt.Create(7));
        Shape.TupleTupleByteArrayByteArrayIntTupleByteArrayByteArrayInt amounts = new(Field0: amount, Field1: amount);
        Shape.IOrder[] orders =
        [
            new Shape.Delegate(Auth: new Shape.Signed(Policy: new Shape.Before(Time: PlutusInt.Create(100)))),
            new Shape.Exchange(Offer: amount, MinOut: amount),
            new Shape.Add(Amounts: amounts),
            new Shape.Remove(Shares: amount),
            new Shape.Gift(Amounts: amounts),
            new Shape.Note(Tag: new Shape.TupleByteArrayByteArray(Field0: Bytes(0x03), Field1: Bytes(0x04))),
        ];
        Assert.Collection(orders.Select(order => CborSerializer.Deserialize<Shape.IOrder>(CborSerializer.Serialize(order))),
            order => Assert.IsType<Shape.Delegate>(order),
            order => Assert.IsType<Shape.Exchange>(order),
            order => Assert.IsType<Shape.Add>(order),
            order => Assert.IsType<Shape.Remove>(order),
            order => Assert.IsType<Shape.Gift>(order),
            order => Assert.IsType<Shape.Note>(order));
    }

    // Hand-made bytes, not Aiken output: Note is constructor 5 (D87E) with indefinite fields (9F..FF); its tuple is an indefinite list (9F..FF) of the byte strings 03 and 04.
    [Fact]
    public void TupleMemberOfAConstructorTakesNoTag()
    {
        Assert.Equal("03", Convert.ToHexString(Shape.Note.Read(Convert.FromHexString("D87E9F9F41034104FFFF")).Tag.Field0.Value.Span));

        // Constructor 1 [03, 04] where the tuple stands: another datum, not that tuple.
        CborDecodeException refusal = Assert.Throws<CborDecodeException>(() => Shape.Note.Read(Convert.FromHexString("D87E9FD87A9F41034104FFFF")));
        Assert.Equal((3, "array", "semantic tag"), (refusal.Offset, refusal.Expected, refusal.Actual));
    }

    // Hand-made bytes, not Aiken output: All is constructor 1 (D87A) with indefinite fields (9F..FF); its policies are a definite list (81) of constructor 0 with the one-byte hash AB. conway.cddl's plutus_data has no tag 258, and plutus-core's Data decoder reads a list from a bare list header.
    [Fact]
    public void ListMemberOfAConstructorTakesNoSetTag()
    {
        _ = Assert.Single(Shape.All.Read(Convert.FromHexString("D87A9F81D8799F41ABFFFF")).Policies);

        // Set tag 258 where the list stands: a set, not Plutus data.
        CborDecodeException refusal = Assert.Throws<CborDecodeException>(() => Shape.All.Read(Convert.FromHexString("D87A9FD9010281D8799F41ABFFFF")));
        Assert.Equal((3, "array", "semantic tag"), (refusal.Offset, refusal.Expected, refusal.Actual));
    }

    [Fact]
    public void PolicyRecursiveUnionIsGenerated()
    {
        Shape.IPolicy key = new Shape.PolicyKey(Hash: Bytes(0xAB));
        Shape.IPolicy policy = new Shape.All(Policies: CborList.Create([key]));

        // Constructor 1, indefinite fields, a definite one-element list containing constructor 0 and a one-byte hash.
        Assert.Equal("D87A9F81D8799F41ABFFFF", Convert.ToHexString(CborSerializer.Serialize(policy)));
    }

    [Fact]
    public void ConfigHasTwelveFields()
    {
        Shape.ICredential payment = new Shape.VerificationKey(Field0: Bytes(0x01));
        Shape.Address treasury = new(Payment: payment,
            Stake: Some<Shape.IReferenced>.Create(new Shape.Inline(Field0: payment)));
        Shape.Address payout = new(Payment: new Shape.Script(Field0: Bytes(0x02)), Stake: None<Shape.IReferenced>.Create());
        Some<CborList<PlutusBoundedBytes>> operators = Some<CborList<PlutusBoundedBytes>>.Create(CborList.Create([Bytes(0x03)]));
        Shape.Config config = new(
            Owner: new Shape.After(Time: PlutusInt.Create(100)),
            Operators: operators,
            Treasury: treasury,
            Payout: payout,
            PayoutShare: new Shape.TupleIntInt(Field0: PlutusInt.Create(1), Field1: PlutusInt.Create(10)),
            StakeKeys: CborList.Create([payment]),
            Guardian: new Shape.Before(Time: PlutusInt.Create(200)),
            FeeFloor: PlutusInt.Create(1),
            FeeStep: PlutusInt.Create(2),
            FeeCap: PlutusInt.Create(5),
            PoolFee: PlutusInt.Create(3),
            Extra: PlutusInt.Create(7));

        Assert.Equal(operators, config.Operators);
        Assert.IsType<PlutusInt>(config.Extra.Value);
    }

    [Fact]
    public void ValidatorsAreGenerated()
    {
        Assert.Equal("e5e754a077b4b728e664fed6b27d76046af1b1e5509c4c96e08b12f8", ((Script)PlutusV3Script.Create(Convert.FromHexString(Shape.PoolPoolSpend.CompiledCode))).HashHex());
        Assert.Equal("e5e754a077b4b728e664fed6b27d76046af1b1e5509c4c96e08b12f8", ((Script)PlutusV3Script.Create(Convert.FromHexString(Shape.PoolPoolMint.CompiledCode))).HashHex());
    }

    [Theory]
    [InlineData(typeof(Shape.PoolPoolSpend), Shape.PoolPoolSpend.CompiledCode)]
    [InlineData(typeof(Shape.PoolPoolMint), Shape.PoolPoolMint.CompiledCode)]
    public void ValidatorWithParametersGivesTheScriptHashAndAddressesOfItsAppliedCode(Type validator, string compiledCode)
    {
        ArgumentNullException.ThrowIfNull(validator);
        string[] unappliedMembers = ["Script", "Hash", "MainnetAddress", "TestnetAddress", "GetAddress"];
        Assert.All(unappliedMembers, name => Assert.Empty(validator.GetMember(name, BindingFlags.Public | BindingFlags.Static)));
        ConstructorInfo constructor = Assert.Single(validator.GetConstructors());
        Assert.Equal(typeof(PlutusBoundedBytes), Assert.Single(constructor.GetParameters()).ParameterType);

        PlutusBoundedBytes policy = PlutusBoundedBytes.Create(Convert.FromHexString("00112233445566778899aabbccddeeff00112233445566778899aabb"));
        dynamic created = Activator.CreateInstance(validator, policy)!;
        string hash = created.Hash;
        Script script = created.Script;
        WalletAddress testnetAddress = created.TestnetAddress;
        WalletAddress mainnetAddress = created.MainnetAddress;

        Script unapplied = PlutusV3Script.Create(Convert.FromHexString(compiledCode));
        Script applied = unapplied.ApplyParameters(policy);
        byte[] testnetBytes = [0x70, .. Convert.FromHexString(applied.HashHex())];
        byte[] mainnetBytes = [0x71, .. Convert.FromHexString(applied.HashHex())];
        Assert.Equal(applied.HashHex(), hash);
        Assert.NotEqual("e5e754a077b4b728e664fed6b27d76046af1b1e5509c4c96e08b12f8", hash);
        Assert.Equal(applied.Bytes().ToArray(), script.Bytes().ToArray());
        Assert.Equal(testnetBytes, testnetAddress.ToBytes());
        Assert.Equal(mainnetBytes, mainnetAddress.ToBytes());
    }

    [Fact]
    public void ValidatorWithoutParametersKeepsItsStaticScriptHashAndAddresses()
    {
        Type validator = typeof(Shape.MarketMarketSpend);
        byte[] stakeKeyHash = Convert.FromHexString("22222222222222222222222222222222222222222222222222222222");
        byte[] hash = Convert.FromHexString(Shape.MarketMarketSpend.Hash);
        byte[] testnetBytes = [0x70, .. hash];
        byte[] mainnetBytes = [0x71, .. hash];
        byte[] delegatedBytes = [0x10, .. hash, .. stakeKeyHash];

        Assert.True(validator.IsAbstract && validator.IsSealed);
        Assert.Equal("82c15eb70b0a6dc68ee1c500c4b45f4cf08e3dd030c4dc79d24c2310", Shape.MarketMarketSpend.Hash);
        Assert.Equal(Shape.MarketMarketSpend.Hash, Shape.MarketMarketSpend.Script.HashHex());
        Assert.Equal(testnetBytes, Shape.MarketMarketSpend.TestnetAddress.ToBytes());
        Assert.Equal(mainnetBytes, Shape.MarketMarketSpend.MainnetAddress.ToBytes());
        Assert.Equal(delegatedBytes, Shape.MarketMarketSpend.GetAddress(NetworkType.Testnet, Credential.Create(0, new Hash28(stakeKeyHash))).ToBytes());
    }

    [Fact]
    public void MarketHasTenFields()
    {
        Shape.Market market = new(
            Stake: new Shape.Pointer(Slot: PlutusInt.Create(100), Tx: PlutusInt.Create(0), Cert: PlutusInt.Create(1)),
            Base: new Shape.Asset(Policy: Bytes(0x01), Name: Bytes(0x02)),
            Quote: new Shape.Asset(Policy: Bytes(0x03), Name: Bytes(0x04)),
            Supply: PlutusInt.Create(400),
            BaseReserve: PlutusInt.Create(100),
            QuoteReserve: PlutusInt.Create(300),
            BaseFee: PlutusInt.Create(2),
            QuoteFee: PlutusInt.Create(3),
            ShareFee: Some<PlutusBigInt>.Create(PlutusInt.Create(1)),
            DynamicFee: PlutusTrue.Create());

        Assert.IsType<Shape.Pointer>(market.Stake);
        PlutusBool dynamicFee = market.DynamicFee;
        Assert.IsType<PlutusTrue>(dynamicFee.Value);
    }

    [Fact]
    public void UnderscoredValidatorNameIsGenerated() => Assert.Equal("88ae52fb9f59d70cac82e73c0be647872e52d83f6d953191b204d3eb", Shape.OrderBookOrderBookSpend.Hash);

    [Fact]
    public void HopUnionHasThreeVariants()
    {
        Shape.Sibling sibling = new(Nibble: PlutusInt.Create(2), Prefix: Bytes(0xAB), Root: Bytes(0xCD));
        Shape.IHop[] hops =
        [
            new Shape.Wide(Depth: PlutusInt.Create(1), Siblings: Bytes(0x01)),
            new Shape.Narrow(Depth: PlutusInt.Create(2), Sibling: sibling),
            new Shape.Tip(Depth: PlutusInt.Create(3), Key: Bytes(0x02), Value: Bytes(0x03)),
        ];
        Assert.Collection(hops.Select(hop => CborSerializer.Deserialize<Shape.IHop>(CborSerializer.Serialize(hop))),
            hop => Assert.IsType<Shape.Wide>(hop),
            hop => Assert.IsType<Shape.Narrow>(hop),
            hop => Assert.IsType<Shape.Tip>(hop));
    }

    [Fact]
    public void CollidingConstructorsArePrefixed()
    {
        Shape.IPolicy policy = new Shape.PolicyKey(Hash: Bytes(0xAA));
        Shape.IAuth auth = new Shape.AuthKey(Hash: Bytes(0xBB));

        Assert.IsType<Shape.PolicyKey>(CborSerializer.Deserialize<Shape.IPolicy>(CborSerializer.Serialize(policy)));
        Assert.IsType<Shape.AuthKey>(CborSerializer.Deserialize<Shape.IAuth>(CborSerializer.Serialize(auth)));
    }
}

/// <summary>
/// Tests for the hand-made blueprint whose validator takes a ByteArray and an Int parameter.
/// </summary>
public class ParamsBlueprintTests
{
    [Fact]
    public void ValidatorWithTwoParametersAppliesThemInBlueprintOrder()
    {
        Type validator = typeof(Params.ParamsParamsSpend);
        ConstructorInfo constructor = Assert.Single(validator.GetConstructors());
        Assert.Collection(constructor.GetParameters().Select(parameter => parameter.ParameterType),
            type => Assert.Equal(typeof(PlutusBoundedBytes), type),
            type => Assert.Equal(typeof(PlutusBigInt), type));

        PlutusBoundedBytes bytes = PlutusBoundedBytes.Create(Convert.FromHexString("00112233445566778899aabbccddeeff00112233445566778899aabb"));
        PlutusBigInt number = PlutusInt.Create(100);
        dynamic created = Activator.CreateInstance(validator, bytes, number)!;
        string hash = created.Hash;
        Script script = created.Script;

        Script unapplied = PlutusV3Script.Create(Convert.FromHexString(Params.ParamsParamsSpend.CompiledCode));
        Script applied = unapplied.ApplyParameters(bytes).ApplyParameters(number);
        Assert.Equal(applied.HashHex(), hash);
        Assert.Equal(applied.Bytes().ToArray(), script.Bytes().ToArray());
    }
}

/// <summary>
/// Tests for the Aiken acceptance test 079 blueprint's v1.0 schema.
/// </summary>
public class Aiken079BlueprintTests
{
    [Fact]
    public void WrappedRedeemerIsConstructorOne()
    {
        Acceptance.Redeemer wrapper = new(Field0: PlutusInt.Create(42));

        Assert.Equal("D87A9F182AFF", Convert.ToHexString(CborSerializer.Serialize(wrapper)));
    }

    [Fact]
    public void PlutusV2ValidatorsAreGenerated()
    {
        Assert.Equal("v2", Acceptance.FooSpend.PlutusVersion);
        Assert.Equal("v2", Acceptance.FooMint.PlutusVersion);
        Assert.IsType<PlutusV2Script>(Acceptance.FooSpend.Script.Value);
        Assert.IsType<PlutusV2Script>(Acceptance.FooMint.Script.Value);
    }
}

/// <summary>
/// Tests for Plinth's own golden blueprint, whose first validator has a redeemer of the builtin type "#string".
/// </summary>
public class PlinthBlueprintTests
{
    [Fact]
    public void ValidatorBesideABuiltinTypeTakesItsParameters()
    {
        Assert.Equal("582e010200322224a100149a9469040404040404040404001600690016006900260069003600029801010300a4410001", Acme.AcmeValidator1.CompiledCode);
        Acme.Params parameters = new(Field0: new Acme.Unit(), Field1: new Acme.BoolVariant1(), Field2: PlutusInt.Create(1),
            Field3: CborList.Create<PlutusBigInt>([PlutusInt.Create(2)]), Field4: PlutusInt.Create(3), Field5: PlutusBoundedBytes.Create(new byte[] { 4 }));
        Script unapplied = PlutusV3Script.Create(Convert.FromHexString(Acme.AcmeValidator1.CompiledCode));
        Assert.Equal(unapplied.ApplyParameters(parameters).HashHex(), new Acme.AcmeValidator1(parameters).Hash);
    }
}

/// <summary>
/// Tests for Crashr marketplace blueprint (Address type, Credential union).
/// </summary>
public class CrashrBlueprintTests
{
    /// <summary>
    /// Verifies that a nested blueprint map keeps every pair in order, one key twice included, and that a freshly built value writes the same bytes.
    /// </summary>
    [Fact]
    public void PayoutAmountKeepsEveryPairInOrder()
    {
        // Hand-made expected bytes, not Aiken output: a Payout of an Address (key credential, no stake) and an amount that holds the key AA twice.
        byte[] expected = Convert.FromHexString("D8799FD8799FD8799F581C" + new string('1', 56) + "FFD87A80FFA241AAA141BB0141AAA141CC02FF");
        Type? definition = typeof(PlutusMap).Assembly.GetType("Chrysalis.Codec.Types.Cardano.Core.Common.PlutusMap`2");
        Assert.NotNull(definition);
        Type inner = definition!.MakeGenericType(typeof(PlutusBoundedBytes), typeof(PlutusBigInt));
        Type outer = definition.MakeGenericType(typeof(PlutusBoundedBytes), inner);

        CrashrIo.Marketplace.Blueprint.Payout payout = CrashrIo.Marketplace.Blueprint.Payout.Read(expected);
        Assert.IsType(outer, payout.Amount);
        dynamic pairs = ((dynamic)payout.Amount).Value;
        Assert.Equal(2, (int)pairs.Count);
        Assert.Equal("41AA", Hex(pairs[0].Key));
        Assert.Equal("41BB", Hex(pairs[0].Value.Value[0].Key));
        Assert.Equal("01", Hex(pairs[0].Value.Value[0].Value));
        Assert.Equal("41AA", Hex(pairs[1].Key));
        Assert.Equal("41CC", Hex(pairs[1].Value.Value[0].Key));
        Assert.Equal("02", Hex(pairs[1].Value.Value[0].Value));

        List<KeyValuePair<PlutusBoundedBytes, PlutusBigInt>> first = [new(Bytes("BB"), PlutusInt.Create(1))];
        List<KeyValuePair<PlutusBoundedBytes, PlutusBigInt>> second = [new(Bytes("CC"), PlutusInt.Create(2))];
        Type pair = typeof(KeyValuePair<,>).MakeGenericType(typeof(PlutusBoundedBytes), inner);
        IList amount = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(pair))!;
        _ = amount.Add(Activator.CreateInstance(pair, Bytes("AA"), Build(inner, first)));
        _ = amount.Add(Activator.CreateInstance(pair, Bytes("AA"), Build(inner, second)));
        CrashrIo.Marketplace.Blueprint.Payout fresh = (CrashrIo.Marketplace.Blueprint.Payout)Activator.CreateInstance(
            typeof(CrashrIo.Marketplace.Blueprint.Payout), payout.Address, Build(outer, amount))!;
        Assert.Equal(expected, CborSerializer.Serialize(fresh));
    }

    private static string Hex(dynamic item) => Convert.ToHexString(CborSerializer.Serialize(item));

    private static PlutusBoundedBytes Bytes(string hex) => PlutusBoundedBytes.Create(Convert.FromHexString(hex));

    private static object Build(Type map, object pairs) => map.GetMethod("Create", [pairs.GetType()])!.Invoke(null, [pairs])!;

    /// <summary>
    /// Verifies crashr validator is generated.
    /// </summary>
    [Fact]
    public void CrashrValidatorIsGenerated()
    {
        Assert.Equal("a094991ec7080fb73342091a410be074bcd17eb36ea5ddaeb3cb0c56", CrashrIo.Marketplace.Blueprint.AskSpend.Hash);
        Assert.Equal(CrashrIo.Marketplace.Blueprint.AskSpend.Hash, CrashrIo.Marketplace.Blueprint.AskSpend.Script.HashHex());
    }
}

/// <summary>
/// CBOR serialization tests verifying blueprint-generated types match Aiken's cbor.serialise output.
/// Tests both construction via Create + serialization, and deserialization round-trips.
/// </summary>
public class CborSerializationTests
{
    private static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToUpperInvariant();

    private static readonly byte[] VkHash = Convert.FromHexString("AABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDD");
    private static readonly byte[] ScHash = Convert.FromHexString("11223344112233441122334411223344112233441122334411223344");

    /// <summary>
    /// Construct VerificationKeyCredential via Create and verify matches Aiken CBOR.
    /// </summary>
    [Fact]
    public void CreateVerificationKeyCredential()
    {
        CborVectors.CborVectors.Blueprint.VerificationKeyCredential val =
            CborVectors.CborVectors.Blueprint.VerificationKeyCredential.Create(
                PlutusBoundedBytes.Create(VkHash));

        Assert.Equal(
            "D8799F581CAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDFF",
            Hex(CborSerializer.Serialize(val)));
    }

    /// <summary>
    /// Construct ScriptCredential via Create and verify matches Aiken CBOR.
    /// </summary>
    [Fact]
    public void CreateScriptCredential()
    {
        CborVectors.CborVectors.Blueprint.ScriptCredential val =
            CborVectors.CborVectors.Blueprint.ScriptCredential.Create(
                PlutusBoundedBytes.Create(ScHash));

        Assert.Equal(
            "D87A9F581C11223344112233441122334411223344112233441122334411223344FF",
            Hex(CborSerializer.Serialize(val)));
    }
    [Theory]
    [InlineData(0, "F6")]
    [InlineData(1, "D87A80")]
    [InlineData(2, "D8799FD87A9F581C11223344112233441122334411223344112233441122334411223344FFFF")]
    public void BlueprintOptionFieldHasTwoWireValuesAndRefusesF6(int kind, string stakeHex)
    {
        BlueprintCredential payment = CborVectors.CborVectors.Blueprint.VerificationKeyCredential.Create(PlutusBoundedBytes.Create(VkHash));
        CborVectors.CborVectors.Blueprint.ScriptCredential script = CborVectors.CborVectors.Blueprint.ScriptCredential.Create(PlutusBoundedBytes.Create(ScHash));
        const string prefix = "D8799FD8799F581CAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDFF";
        byte[] expected = Convert.FromHexString(prefix + stakeHex + "FF");
        if (kind == 0)
        {
            // F6 is not Plutus data: an option that holds no case is refused on write, and F6 or a missing option is refused on read.
            _ = Assert.Throws<CborValidationException>(() => CborSerializer.Serialize(new BlueprintAddress(payment, default)));
            _ = Assert.ThrowsAny<CborDecodeException>(() => BlueprintAddress.Create(payment, default));
            _ = Assert.ThrowsAny<CborDecodeException>(() => BlueprintAddress.Read(expected));
            _ = Assert.ThrowsAny<CborDecodeException>(() => BlueprintAddress.Read(Convert.FromHexString(prefix + "FF")));
            return;
        }

        CborOption<BlueprintCredential> stake = kind == 1 ? None<BlueprintCredential>.Create() : Some<BlueprintCredential>.Create(script);
        byte[] fresh = CborSerializer.Serialize(new BlueprintAddress(payment, stake));
        Assert.Equal(expected, fresh);
        Assert.Equal(expected, BlueprintAddress.Create(payment, stake).Raw.ToArray());
        BlueprintAddress round = BlueprintAddress.Read(fresh);
        if (kind == 1)
        {
            _ = Assert.IsType<None<BlueprintCredential>>(GeneratedOption.Of(round.StakeCredential).Value);
        }
        else
        {
            Some<BlueprintCredential> some = Assert.IsType<Some<BlueprintCredential>>(GeneratedOption.Of(round.StakeCredential).Value);
            Assert.Equal(script.Raw.ToArray(), some.Value.Raw.ToArray());
        }
    }

    [Fact]
    public void BlueprintRegistersTheClosedNullableOption()
    {
        Assert.NotNull(CborCodecCache.GetReader<CborOption<BlueprintCredential>?>());
        Assert.NotNull(CborCodecCache.GetWriter<CborOption<BlueprintCredential>?>());
        byte[] bytes = Convert.FromHexString("D8799FD87A9F581C11223344112233441122334411223344112233441122334411223344FFFF");
        CborOption<BlueprintCredential>? round = CborSerializer.Deserialize<CborOption<BlueprintCredential>?>(bytes);
        _ = Assert.IsType<Some<BlueprintCredential>>(round?.Value);
    }


    /// <summary>
    /// Construct Address{VK, None} via Create and verify matches Aiken CBOR.
    /// </summary>
    [Fact]
    public void CreateAddressNoStake()
    {
        BlueprintAddress val =
            BlueprintAddress.Create(
                CborVectors.CborVectors.Blueprint.VerificationKeyCredential.Create(
                    PlutusBoundedBytes.Create(VkHash)),
                None<BlueprintCredential>.Create());

        Assert.Equal(
            "D8799FD8799F581CAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDFFD87A80FF",
            Hex(CborSerializer.Serialize(val)));
    }

    /// <summary>
    /// Construct Address{VK, Some(Script)} via Create and verify matches Aiken CBOR.
    /// </summary>
    [Fact]
    public void CreateAddressWithStake()
    {
        BlueprintAddress val =
            BlueprintAddress.Create(
                CborVectors.CborVectors.Blueprint.VerificationKeyCredential.Create(
                    PlutusBoundedBytes.Create(VkHash)),
                Some<BlueprintCredential>.Create(
                    CborVectors.CborVectors.Blueprint.ScriptCredential.Create(
                        PlutusBoundedBytes.Create(ScHash))));

        Assert.Equal(
            "D8799FD8799F581CAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDFFD8799FD87A9F581C11223344112233441122334411223344112233441122334411223344FFFFFF",
            Hex(CborSerializer.Serialize(val)));
        byte[] stakeBytes = CborSerializer.Serialize(GeneratedOption.Of(val.StakeCredential));
        CborOption<BlueprintCredential> roundStake =
            CborSerializer.Deserialize<CborOption<BlueprintCredential>>(stakeBytes);
        _ = Assert.IsType<Some<BlueprintCredential>>(roundStake.Value);
        Assert.Equal(stakeBytes, CborSerializer.Serialize(roundStake));
    }

    /// <summary>
    /// Construct SimpleDatum{Address{VK,None}, 1000000, #"cafe", True} via Create and verify matches Aiken.
    /// </summary>
    [Fact]
    public void CreateSimpleDatum()
    {
        CborVectors.CborVectors.Blueprint.SimpleDatum val =
            CborVectors.CborVectors.Blueprint.SimpleDatum.Create(
                BlueprintAddress.Create(
                    CborVectors.CborVectors.Blueprint.VerificationKeyCredential.Create(
                        PlutusBoundedBytes.Create(VkHash)),
                    None<BlueprintCredential>.Create()),
                PlutusInt.Create(1000000),
                PlutusBoundedBytes.Create(Convert.FromHexString("CAFE")),
                PlutusTrue.Create());

        Assert.Equal(
            "D8799FD8799FD8799F581CAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDFFD87A80FF1A000F424042CAFED87A80FF",
            Hex(CborSerializer.Serialize(val)));
    }

    /// <summary>
    /// Construct SimpleDatum{Address{Script,Some(VK)}, 0, #"", False} via Create and verify matches Aiken.
    /// </summary>
    [Fact]
    public void CreateSimpleDatumInactive()
    {
        CborVectors.CborVectors.Blueprint.SimpleDatum val =
            CborVectors.CborVectors.Blueprint.SimpleDatum.Create(
                BlueprintAddress.Create(
                    CborVectors.CborVectors.Blueprint.ScriptCredential.Create(
                        PlutusBoundedBytes.Create(ScHash)),
                    Some<BlueprintCredential>.Create(
                        CborVectors.CborVectors.Blueprint.VerificationKeyCredential.Create(
                            PlutusBoundedBytes.Create(VkHash)))),
                PlutusInt.Create(0),
                PlutusBoundedBytes.Create(ReadOnlyMemory<byte>.Empty),
                PlutusFalse.Create());

        Assert.Equal(
            "D8799FD8799FD87A9F581C11223344112233441122334411223344112233441122334411223344FFD8799FD8799F581CAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDFFFFFF0040D87980FF",
            Hex(CborSerializer.Serialize(val)));
    }

    /// <summary>
    /// Deserialization round-trip: Aiken CBOR → generated type → re-serialize matches.
    /// </summary>
    [Fact]
    public void DeserializeSimpleDatumRoundTrip()
    {
        const string aikenHex = "D8799FD8799FD8799F581CAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDFFD87A80FF1A000F424042CAFED87A80FF";
        byte[] original = Convert.FromHexString(aikenHex);

        CborVectors.CborVectors.Blueprint.SimpleDatum val =
            CborSerializer.Deserialize<CborVectors.CborVectors.Blueprint.SimpleDatum>(original);

        Assert.Equal("CAFE", Convert.ToHexString(val.Tag.Value.Span).ToUpperInvariant());
        Assert.IsType<PlutusTrue>(val.Active.Value);
        Assert.Equal(aikenHex, Hex(CborSerializer.Serialize(val)));
    }

    /// <summary>
    /// Aiken CBOR round-trip for primitive Plutus data vectors.
    /// </summary>
    [Theory]
    [InlineData("D87980")]
    [InlineData("D87A80")]
    [InlineData("D8799F0304FF")]
    [InlineData("D8799F1A000F424007FF")]
    public void AikenCborRoundTrip(string aikenHex)
    {
        byte[] original = Convert.FromHexString(aikenHex);
        PlutusData val = CborSerializer.Deserialize<PlutusData>(original);
        Assert.Equal(aikenHex, Hex(CborSerializer.Serialize(val)));
    }
}

/// <summary>
/// Tests that generated Option members are the non-nullable option and that an option keeps its bytes as a tuple item and a list item.
/// </summary>
public class BlueprintOptionTests
{
    [Fact]
    public void GeneratedOptionMembersAreTheNonNullableOption()
    {
        (Type Owner, string Property, string Parameter, Type Option)[] members =
        [
            (typeof(Shape.Address), "Stake", "stake", typeof(CborOption<Shape.IReferenced>)),
            (typeof(Shape.Config), "Operators", "operators", typeof(CborOption<CborList<PlutusBoundedBytes>>)),
            (typeof(Shape.Market), "ShareFee", "shareFee", typeof(CborOption<PlutusBigInt>)),
            (typeof(Shape.Ticket), "Memo", "memo", typeof(CborOption<PlutusBoundedBytes>)),
            (typeof(Shape.Ticket), "Fallback", "fallback", typeof(CborOption<Shape.Asset>)),
            (typeof(Shape.Settle), "Window", "window", typeof(CborOption<Shape.TupleIntInt>)),
            (typeof(Shape.PoolState), "Admin", "admin", typeof(CborOption<Shape.IPolicy>)),
            (typeof(Shape.TupleIntOptionIntInt), "Field1", "field1", typeof(CborOption<PlutusBigInt>)),
            (typeof(CrashrIo.Marketplace.Blueprint.Address), "StakeCredential", "stakeCredential", typeof(CborOption<CrashrIo.Marketplace.Blueprint.IReferenced>)),
            (typeof(BlueprintAddress), "StakeCredential", "stakeCredential", typeof(CborOption<BlueprintCredential>)),
        ];
        Assert.All(members, member =>
        {
            Assert.Equal(member.Option, member.Owner.GetProperty(member.Property)!.PropertyType);
            Assert.Equal(member.Option, Assert.Single(member.Owner.GetConstructors().SelectMany(constructor => constructor.GetParameters()), parameter => parameter.Name == member.Property).ParameterType);
            Assert.Equal(member.Option, Assert.Single(member.Owner.GetMethod("Create")!.GetParameters(), parameter => parameter.Name == member.Parameter).ParameterType);
            Assert.Equal(member.Option.MakeByRefType(), Assert.Single(member.Owner.GetMethod("Deconstruct")!.GetParameters(), parameter => parameter.Name == member.Property).ParameterType);
        });
        string[] order = ["field0", "field1", "field2"];
        Assert.Equal(order, typeof(Shape.TupleIntOptionIntInt).GetMethod("Create")!.GetParameters().Select(parameter => parameter.Name));
    }

    // Hand-made expected bytes, not Aiken output: Plutus data framing, Some = constructor 0 (D879) with indefinite fields (9F..FF), None = constructor 1 with no fields (D87A80).
    [Theory]
    [InlineData(true, "9F01D8799F02FF03FF")]
    [InlineData(false, "9F01D87A8003FF")]
    public void OptionTupleItemKeepsItsBytes(bool some, string hex)
    {
        byte[] expected = Convert.FromHexString(hex);
        CborOption<PlutusBigInt> item = some ? Some<PlutusBigInt>.Create(PlutusInt.Create(2)) : None<PlutusBigInt>.Create();
        Shape.TupleIntOptionIntInt fresh = new(Field0: PlutusInt.Create(1), Field1: item, Field2: PlutusInt.Create(3));
        Assert.Equal(expected, CborSerializer.Serialize(fresh));
        Assert.Equal(expected, Shape.TupleIntOptionIntInt.Create(field0: PlutusInt.Create(1), field1: item, field2: PlutusInt.Create(3)).Raw.ToArray());
        Shape.TupleIntOptionIntInt read = Shape.TupleIntOptionIntInt.Read(expected);
        if (some)
        {
            Some<PlutusBigInt> value = Assert.IsType<Some<PlutusBigInt>>(GeneratedOption.Of(read.Field1).Value);
            Assert.Equal("02", Convert.ToHexString(CborSerializer.Serialize(value.Value)));
        }
        else
        {
            _ = Assert.IsType<None<PlutusBigInt>>(GeneratedOption.Of(read.Field1).Value);
        }
    }

    // Hand-made expected bytes, not Aiken output: a definite two-item list (82) of Some 3 (D8799F03FF) and None (D87A80).
    [Fact]
    public void OptionListItemKeepsItsBytes()
    {
        byte[] expected = Convert.FromHexString("82D8799F03FFD87A80");
        CborList<CborOption<PlutusBigInt>> items = CborList.Create<CborOption<PlutusBigInt>>([Some<PlutusBigInt>.Create(PlutusInt.Create(3)), None<PlutusBigInt>.Create()]);
        Assert.Equal(expected, CborSerializer.Serialize(items));
        CborList<CborOption<PlutusBigInt>> read = CborSerializer.Deserialize<CborList<CborOption<PlutusBigInt>>>(expected);
        Assert.Collection(read,
            item => Assert.Equal("03", Convert.ToHexString(CborSerializer.Serialize(Assert.IsType<Some<PlutusBigInt>>(item.Value).Value))),
            item => Assert.IsType<None<PlutusBigInt>>(item.Value));
    }
}

/// <summary>
/// Gives a generated Option member as the option itself.
/// </summary>
internal static class GeneratedOption
{
    public static CborOption<T> Of<T>(CborOption<T> member) => member;
}
