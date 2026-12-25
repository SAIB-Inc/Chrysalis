using Chrysalis.Codec;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Plutus.VM.Models;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Test.Cli;
using Chrysalis.Tx.Test.Providers;
using Chrysalis.Wallet.Utils;
using Xunit;
using WalletAddress = Chrysalis.Wallet.Models.Addresses.Address;

namespace Chrysalis.Tx.Test;

/// <summary>Checks ledger redeemer pointers on transactions built from templates.</summary>
public sealed class RedeemerPointerTests
{
    private static readonly string N = Convert.ToHexString([.. Enumerable.Repeat((byte)0x01, 28)]);
    private static readonly string A = new('A', 56);
    private static readonly string B = new('B', 56);
    private static readonly string C = new('C', 56);
    private static readonly string Owner = Bech32("60" + N);
    private static readonly string Other = Bech32("60" + A);
    private static readonly byte[] ScriptHash = [.. Enumerable.Repeat((byte)0x0C, 28)];
    private static readonly byte[] OtherScriptHash = [.. Enumerable.Repeat((byte)0x0D, 28)];
    private static readonly byte[] PoolHash = [.. Enumerable.Repeat((byte)0x0E, 28)];
    private static readonly string ScriptAccount = "F0" + Convert.ToHexString(ScriptHash);
    private static readonly string EarlierScriptAccount = "F0" + Convert.ToHexString([.. Enumerable.Repeat((byte)0x0B, 28)]);
    private static readonly string KeyAccount = "E0" + Convert.ToHexString([.. Enumerable.Repeat((byte)0x0F, 28)]);

    private static readonly ResolvedInput Funds = new(
        TransactionInput.Create(TxId.Parse(BlockfrostTests.Hash), 0),
        PostAlonzoTransactionOutput.Create(new AddressBytes(WalletAddress.FromBech32(BlockfrostTests.Address).ToBytes()), Lovelace.Create(1_000_000_000)));

    /// <summary>A certificate without a redeemer needs no script run, so the transaction has no collateral and no redeemers.</summary>
    [Fact]
    public async Task CertificateWithoutARedeemerBuildsWithoutCollateralOrRedeemers()
    {
        PostMaryTransaction tx = await Build(Template().AddCertificate((options, _) => options.Certificate = Delegation(new byte[28], 0)));

        Assert.Null(Assert.IsType<ConwayTransactionBody>(tx.Body.Value).Collateral);
        Assert.Null(tx.Witnesses.Redeemers);
    }

    /// <summary>A certificate with a redeemer runs a script, so the transaction has that redeemer and its collateral is the ADA-only UTxO the coin selection left, not the token-bearing input it selected.</summary>
    [Fact]
    public async Task CertificateWithARedeemerBuildsWithAnAdaOnlyCollateralAndTheRedeemer()
    {
        ResolvedInput tokens = new(Utxo(0x20, 0).Outref, PostAlonzoTransactionOutput.Create(new AddressBytes(Funds.Output.Address), LovelaceWithMultiAsset.Create(20_000_000, TestScripts.OneToken(A))));
        TransactionTemplateBuilder<int> template = Template(tokens)
            .AddOutput((options, _) =>
            {
                options.To = "change";
                options.Amount = LovelaceWithMultiAsset.Create(3_000_000, TestScripts.OneToken(A));
            })
            .AddCertificate((options, _) =>
            {
                options.Certificate = Delegation(ScriptHash);
                options.RedeemerData = PlutusInt.Create(3);
            });
        PostMaryTransaction tx = await Build(template);

        TransactionInput collateral = Assert.Single(Assert.IsType<ConwayTransactionBody>(tx.Body.Value).Collateral!.Value);
        Assert.Equal(Funds.Outref.TransactionId, collateral.TransactionId);
        RedeemerKey redeemer = Assert.Single(Assert.IsType<RedeemerMap>(tx.Witnesses.Redeemers?.Value).Value).Key;
        Assert.Equal((2, 0UL), (redeemer.Tag, redeemer.Index));
    }

    /// <summary>A party flagged as the change address receives the change, whether the builder or the parameters give it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APartyFlaggedAsChangeReceivesTheChange(bool byParameters)
    {
        TransactionTemplateBuilder<ChangeParameters> template = OwnerTemplate();
        ChangeParameters parameters = new([]);
        if (byParameters)
        {
            parameters.Parties["owner"] = (Owner, true);
        }
        else
        {
            _ = template.AddStaticParty("owner", Owner, isChange: true);
        }
        await OwnerReceivesTheChange(template, parameters);
    }

    /// <summary>A flagged party and a party named "change" with another address are refused whichever the parameters list first, and the message names both, in name order.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFlaggedPartyAndAPartyNamedChangeWithAnotherAddressAreRefusedInEitherOrder(bool flaggedFirst)
    {
        ChangeParameters parameters = new([]);
        if (flaggedFirst)
        {
            parameters.Parties["owner"] = (Owner, true);
            parameters.Parties["change"] = (Other, false);
        }
        else
        {
            parameters.Parties["change"] = (Other, false);
            parameters.Parties["owner"] = (Owner, true);
        }

        await ChangeRefused(parameters, "\"change\", \"owner\"");
    }

    /// <summary>Two flagged parties with different addresses are refused, and the message names both in name order, not in the order the parameters list them.</summary>
    [Fact]
    public async Task TwoFlaggedPartiesWithDifferentAddressesAreRefused()
    {
        ChangeParameters parameters = new([]);
        parameters.Parties["payer"] = (Other, true);
        parameters.Parties["owner"] = (Owner, true);

        await ChangeRefused(parameters, "\"owner\", \"payer\"");
    }

    /// <summary>Two flagged parties and a party named "change" that all give one address are accepted, and that address receives the change.</summary>
    [Fact]
    public async Task ChangeClaimsThatGiveOneAddressAreAccepted()
    {
        ChangeParameters parameters = new([]);
        parameters.Parties["owner"] = (Owner, true);
        parameters.Parties["payer"] = (Owner, true);
        parameters.Parties["change"] = (Owner, false);

        await OwnerReceivesTheChange(OwnerTemplate(), parameters);
    }

    /// <summary>One address given in lower case by the party named "change" and in upper case by a flagged party is one address: the build is accepted and that address receives the change.</summary>
    [Fact]
    public async Task AnAddressGivenInLowerAndUpperCaseIsOneChangeAddress()
    {
        ChangeParameters parameters = new([]);
        parameters.Parties["change"] = (Owner, false);
        parameters.Parties["owner"] = (Owner.ToUpperInvariant(), true);

        await OwnerReceivesTheChange(OwnerTemplate(), parameters);
    }

    /// <summary>A party named "change" without the flag, the parameters' only claim, still receives the change, over the builder's change address.</summary>
    [Fact]
    public async Task ALonePartyNamedChangeWithoutTheFlagReceivesTheChange()
    {
        ChangeParameters parameters = new([]);
        parameters.Parties["change"] = (Owner, false);

        await OwnerReceivesTheChange(OwnerTemplate().SetChangeAddress(BlockfrostTests.Address), parameters);
    }

    /// <summary>A party the builder flags as the change, given again by the parameters with another address and without the flag, receives the change at the parameters' address.</summary>
    [Fact]
    public async Task AFlaggedStaticPartyThatTheParametersReplaceReceivesTheChangeAtItsNewAddress()
    {
        ChangeParameters parameters = new([]);
        parameters.Parties["owner"] = (Owner, false);

        await OwnerReceivesTheChange(OwnerTemplate().AddStaticParty("owner", Other, isChange: true), parameters);
    }

    /// <summary>A change claim in the parameters, by a flagged party or by a party named "change", wins over the flagged static party the parameters replace.</summary>
    [Theory]
    [InlineData("payer", true)]
    [InlineData("change", false)]
    public async Task AClaimInTheParametersWinsOverAFlaggedStaticPartyTheyReplace(string party, bool isChange)
    {
        ChangeParameters parameters = new([]);
        parameters.Parties["owner"] = (Other, false);
        parameters.Parties[party] = (Owner, isChange);

        await OwnerReceivesTheChange(OwnerTemplate().AddStaticParty("owner", BlockfrostTests.Address, isChange: true), parameters);
    }

    /// <summary>Two change addresses in the parameters are still refused when the parameters also replace a flagged static party, and the message names only the parameters' claims.</summary>
    [Fact]
    public async Task TwoChangeAddressesInTheParametersAreStillRefusedBesideAFlaggedStaticPartyTheyReplace()
    {
        ChangeParameters parameters = new([]);
        parameters.Parties["owner"] = (Other, false);
        parameters.Parties["payer"] = (Owner, true);
        parameters.Parties["change"] = (BlockfrostTests.Address, false);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => OwnerTemplate().AddStaticParty("owner", Owner, isChange: true).Build(eval: false)(parameters, TestContext.Current.CancellationToken));
        Assert.Contains("\"change\", \"payer\".", error.Message, StringComparison.Ordinal);
    }

    /// <summary>A change claim the builder makes after flagging a party (SetChangeAddress, a party named "change", another flagged party), or that party added again without the flag, keeps the change where it was when the parameters replace the party.</summary>
    [Theory]
    [InlineData(null, false)]
    [InlineData("change", false)]
    [InlineData("payer", true)]
    [InlineData("owner", false)]
    public async Task TheChangeStaysWhenTheParametersReplaceAPartyWhoseFlagTheBuilderOverrode(string? party, bool isChange)
    {
        TransactionTemplateBuilder<ChangeParameters> template = OwnerTemplate().AddStaticParty("owner", Owner, isChange: true);
        _ = party is null ? template.SetChangeAddress(Owner) : template.AddStaticParty(party, Owner, isChange);
        ChangeParameters parameters = new([]);
        parameters.Parties["owner"] = (Other, false);

        await OwnerReceivesTheChange(template, parameters);
    }

    /// <summary>An input that names a party and no UTxO names who pays: that party's UTxO pays, though the change goes to another address that holds more.</summary>
    [Fact]
    public async Task APayerThatIsNotTheChangeAddressPays()
    {
        ResolvedInput owned = Held(Owner, 0x20, 20_000_000);
        PostMaryTransaction tx = await Build(Template(owned).AddStaticParty("owner", Owner).AddInput((options, _) => options.From = "owner"));

        SpendsOnly(tx, owned);
        byte[] change = WalletAddress.FromBech32(BlockfrostTests.Address).ToBytes();
        Assert.All(tx.Body.Outputs, output => Assert.Equal(change, output.Address.ToArray()));
    }

    /// <summary>Two inputs that name two parties and no UTxO make both pay: an output that neither party's UTxO covers alone spends both, and none of the change address's.</summary>
    [Fact]
    public async Task TwoPayersPayTogether()
    {
        ResolvedInput owned = Held(Owner, 0x20, 20_000_000), other = Held(Other, 0x30, 20_000_000);
        TransactionTemplateBuilder<int> template = Template(owned, other).AddStaticParty("owner", Owner).AddStaticParty("other", Other)
            .AddInput((options, _) => options.From = "owner")
            .AddInput((options, _) => options.From = "other")
            .AddOutput((options, _) =>
            {
                options.To = "change";
                options.Amount = Lovelace.Create(30_000_000);
            });

        SpendsOnly(await Build(template), owned, other);
    }

    /// <summary>A payer with too little is short, though the change address holds 1,000 ADA: the build counts only the payer's one UTxO.</summary>
    [Fact]
    public async Task APayerWithTooLittleIsShortThoughTheChangeAddressHoldsPlenty()
    {
        TransactionTemplateBuilder<int> template = Template(Held(Owner, 0x20, 1_000_000)).AddStaticParty("owner", Owner)
            .AddInput((options, _) => options.From = "owner");

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => template.Build(eval: false)(0, TestContext.Current.CancellationToken));
        Assert.Equal("Insufficient spending funds: short 1000000 lovelace from 1 UTxO.", error.Message); // the 2 ADA output less the payer's 1 ADA
    }

    /// <summary>A certificate is kept alongside a mint redeemer, at its body index.</summary>
    [Fact]
    public async Task CertificateRedeemerIsKeptBesideAMintRedeemer()
    {
        TransactionTemplateBuilder<int> template = Template()
            .AddMint(Mint(A, 1))
            .AddCertificate((_, _) => { })
            .AddCertificate((options, _) =>
            {
                options.Certificate = Delegation(ScriptHash);
                options.RedeemerData = PlutusInt.Create(3);
            });

        Dictionary<(int Tag, ulong Index), string> expected = new() { [(1, 0)] = Data(1), [(2, 0)] = Data(3) };
        Assert.Equal(expected, Pointers(await Build(template)));
    }

    /// <summary>Mint pointers count all policies in byte order and keep the last redeemer per policy.</summary>
    [Fact]
    public async Task MintRedeemersFollowTheSortedPoliciesOnePerPolicy()
    {
        TransactionTemplateBuilder<int> template = Template()
            .AddMint(Mint(B, 2)).AddMint(Mint(N, null)).AddMint(Mint(A, 1)).AddMint(Mint(A, 3));

        Dictionary<(int Tag, ulong Index), string> expected = new() { [(1, 1)] = Data(3), [(1, 2)] = Data(2) };
        Assert.Equal(expected, Pointers(await Build(template)));
    }

    /// <summary>A template mint whose Assets give a quantity of 0 adds nothing: a mint that comes to nothing is left out of the body (the ledger refuses a 0 in the mint), and a mint redeemer map for its policy fails the build by the policy.</summary>
    [Fact]
    public async Task ATemplateMintOfAZeroQuantityIsLeftOutOfTheBody()
    {
        TransactionTemplateBuilder<int> template = Template().AddMint((options, _) =>
        {
            options.Policy = PolicyId.Parse(A);
            options.Assets["01"] = 0;
        });

        Assert.Null((await Build(template)).Body.Mint);

        TransactionTemplateBuilder<int> mapped = Template().AddMint((options, _) =>
        {
            options.Policy = PolicyId.Parse(A);
            options.Assets["01"] = 0;
            options.Redeemer = TaggedMap(1, (0, 9));
        });
        await StaticMapRow(mapped, true, $"The mint holds nothing under the policy \"{A}\", which has a mint redeemer map: a pre-build hook removed it, or its quantities add up to 0.", (1, 0));
    }

    /// <summary>A pre-build hook can still add a redeemer to a certificate-only template.</summary>
    [Fact]
    public async Task HookCertificateRedeemerIsKeptInACertificateOnlyTemplate()
    {
        TransactionTemplateBuilder<int> template = Template()
            .AddCertificate((options, _) =>
            {
                options.Certificate = Delegation(ScriptHash);
                options.RedeemerData = PlutusInt.Create(3);
            })
            .AddPreBuildHook((builder, _, _) =>
            {
                _ = builder.AddCertificate(Delegation(OtherScriptHash));
                _ = builder.RedeemerSet.AddCert(1, PlutusInt.Create(4));
            });

        Dictionary<(int Tag, ulong Index), string> expected = new() { [(2, 0)] = Data(3), [(2, 1)] = Data(4) };
        Assert.Equal(expected, Pointers(await Build(template)));
    }

    /// <summary>A redeemer map a hook sets in a certificate-only template, empty or not, still gets the template's certificate redeemer beside the hook's entries (ledger: a script certificate needs its Cert redeemer, Alonzo/Rules/Utxow.hs:251-275).</summary>
    [Theory]
    [InlineData(false)] // the hook's map holds (1,0): both entries are kept
    [InlineData(true)] // the hook's map is empty: the certificate redeemer is still added
    public async Task HookRedeemerMapJoinsACertificateRedeemerInACertificateOnlyTemplate(bool empty)
    {
        TransactionTemplateBuilder<int> template = Template()
            .AddCertificate((options, _) =>
            {
                options.Certificate = Delegation(ScriptHash);
                options.RedeemerData = PlutusInt.Create(3);
            })
            .AddPreBuildHook((builder, _, _) => builder.SetRedeemers(empty ? HookMap() : HookMap((0, 9))));

        Dictionary<(int Tag, ulong Index), string> expected = empty ? new() { [(2, 0)] = Data(3) } : new() { [(1, 0)] = Data(9), [(2, 0)] = Data(3) };
        Assert.Equal(expected, Pointers(await Build(template)));
    }

    /// <summary>A redeemer list a hook sets stands as it is: the template adds none of its own redeemers to it (the hook's value is final).</summary>
    [Fact]
    public async Task HookRedeemerListStandsWholeBesideATemplateRedeemer()
    {
        TransactionTemplateBuilder<int> template = Template().AddMint(Mint(B, 2))
            .AddPreBuildHook((builder, _, _) => builder.SetRedeemers(RedeemerList.Create([RedeemerEntry.Create(1, 0, PlutusInt.Create(9), RedeemerBuilder.DefaultExUnits())])));

        RedeemerEntry entry = Assert.Single(Assert.IsType<RedeemerList>((await Build(template)).Witnesses.Redeemers?.Value).Value);
        Assert.Equal((1, 0UL, Data(9)), (entry.Tag, entry.Index, Convert.ToHexString(CborSerializer.Serialize(entry.Data))));
    }

    /// <summary>TxBuilder indexes withdrawal redeemers in ledger order (script accounts first) on every draft and final tx.</summary>
    [Fact]
    public async Task TxBuilderWithdrawalRedeemerPointsAtTheScriptAccountFirst()
    {
        (Transaction tx, List<Dictionary<(int Tag, ulong Index), string>> drafts) = await Complete(builder => builder
            .AddWithdrawal(KeyAccount, 0)
            .AddWithdrawal(ScriptAccount, 0, new ScriptHash(ScriptHash), PlutusInt.Create(5)));

        Dictionary<(int Tag, ulong Index), string> expected = new() { [(3, 0)] = Data(5) };
        Assert.Equal(expected, Pointers(tx));
        Assert.NotEmpty(drafts);
        Assert.All(drafts, draft => Assert.Equal(expected, draft));
    }

    /// <summary>Template withdrawal pointers follow the body's ledger order and skip empty-From configs even when an empty alias exists.</summary>
    [Fact]
    public async Task TemplateWithdrawalRedeemerPointsAtTheScriptAccountFirst()
    {
        TransactionTemplateBuilder<int> template = Template()
            .AddStaticParty("", Bech32(ScriptAccount))
            .AddStaticParty("key", Bech32(KeyAccount))
            .AddStaticParty("script", Bech32(ScriptAccount))
            .AddWithdrawal((options, _) => options.From = "key")
            .AddWithdrawal((options, _) =>
            {
                options.From = "script";
                options.SetRedeemerBuilder(_ => PlutusInt.Create(5));
            })
            .AddWithdrawal((options, _) => options.SetRedeemerBuilder(_ => PlutusInt.Create(99)));

        Dictionary<(int Tag, ulong Index), string> expected = new() { [(3, 0)] = Data(5) };
        Assert.Equal(expected, Pointers(await Build(template)));
    }

    /// <summary>A withdrawal from a party whose address is not a 29-byte reward account is refused when the template builds.</summary>
    [Fact]
    public async Task TemplateWithdrawalFromAPartyWhoseAddressIsNot29BytesIsRefused()
    {
        TransactionTemplateBuilder<int> template = Template()
            .AddStaticParty("base", Bech32("00" + A + B))
            .AddWithdrawal((options, _) => options.From = "base");

        _ = await Assert.ThrowsAsync<ArgumentException>(() => Build(template));
    }

    /// <summary>A TxBuilder withdrawal from an account that is not 29 bytes is refused when the transaction is completed.</summary>
    [Fact]
    public async Task TxBuilderWithdrawalFromAnAccountThatIsNot29BytesIsRefusedWhenTheTransactionIsCompleted()
    {
        TxBuilder builder = new TxBuilder(Provider())
            .AddUnspentOutputs([Funds])
            .SetChangeAddress(BlockfrostTests.Address)
            .AddWithdrawal(new string('E', 56), 1);

        _ = await Assert.ThrowsAsync<ArgumentException>(() => builder.CompleteAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>A policy a hook adds moves the mint redeemer to its place in the final mint (ledger: the policy's index in the sorted policy set, Conway/TxBody.hs:713-728; policy ids ascend, Mary/Value.hs:142-146).</summary>
    [Theory]
    [InlineData(false, 0UL)] // C sorts after B: B stays at index 0
    [InlineData(true, 1UL)] // A sorts before B: B moves to index 1
    public async Task MintRedeemerFollowsAPolicyAHookAdds(bool earlier, ulong index)
    {
        TransactionTemplateBuilder<int> template = Template().AddMint(Mint(B, 2))
            .AddPreBuildHook((builder, _, _) => builder.AddMint(PolicyId.Parse(earlier ? A : C), "01", 1));

        Dictionary<(int Tag, ulong Index), string> expected = new() { [(1, index)] = Data(2) };
        Assert.Equal(expected, Pointers(await Build(template)));
    }

    /// <summary>A script account a hook withdraws from moves the withdrawal redeemer (ledger: reward accounts ascend by network, then credential, script credentials first, Address.hs:183-190, Credential.hs:98-101).</summary>
    [Theory]
    [InlineData(false, 0UL)] // the key account E0 0F sorts after the script account F0 0C: it stays at 0
    [InlineData(true, 1UL)] // the script account F0 0B sorts before F0 0C: it moves to 1
    public async Task WithdrawalRedeemerFollowsAnAccountAHookAdds(bool earlier, ulong index)
    {
        TransactionTemplateBuilder<int> template = Template()
            .AddStaticParty("script", Bech32(ScriptAccount))
            .AddWithdrawal((options, _) =>
            {
                options.From = "script";
                options.SetRedeemerBuilder(_ => PlutusInt.Create(5));
            })
            .AddPreBuildHook((builder, _, _) => builder.AddWithdrawal(earlier ? EarlierScriptAccount : KeyAccount, 0));

        Dictionary<(int Tag, ulong Index), string> expected = new() { [(3, index)] = Data(5) };
        Assert.Equal(expected, Pointers(await Build(template)));
    }

    /// <summary>A redeemer map a hook sets keeps its entries, and wins on a shared key; the template adds its own redeemers and the hook sees none at first (the redeemers are built after the hooks).</summary>
    [Theory]
    [InlineData(true)] // the hook's map holds (1,1), the key of the template's redeemer: the hook's data stays
    [InlineData(false)] // the hook's map lacks (1,1): the template's redeemer, data 2 at the index of B after A, is added
    public async Task HookRedeemerMapKeepsItsEntriesAndGetsTheTemplates(bool shared)
    {
        bool? sawNone = null;
        TransactionTemplateBuilder<int> template = Template().AddMint(Mint(B, 2))
            .AddPreBuildHook((builder, _, _) =>
            {
                sawNone = builder.Redeemers is null;
                _ = builder.AddMint(PolicyId.Parse(A), "01", 1).SetRedeemers(shared ? HookMap((0, 9), (1, 8)) : HookMap((0, 9)));
            });

        Dictionary<(int Tag, ulong Index), string> expected = new() { [(1, 0)] = Data(9), [(1, 1)] = Data(shared ? 8 : 2) };
        Assert.Equal(expected, Pointers(await Build(template)));
        Assert.True(shared || sawNone is true); // the row with no shared key also asserts that the hook saw no redeemers
    }

    /// <summary>A redeemer a pre-build hook adds to RedeemerSet, by AddMint, AddInput(InputBuilderResult), AddWithdrawal or AddCertificate with a script, joins the template's own redeemers at its item's place, on every run of the template (ledger: each script purpose needs its redeemer, Alonzo/Rules/Utxow.hs:251-275).</summary>
    [Theory]
    [InlineData("mint", 1, 0UL, 0UL)] // the hook's policy is policy 0
    [InlineData("input", 0, 0UL, 1UL)] // the hook spends Funds (00…), before the template's input (20…): that is input 1
    [InlineData("withdrawal", 3, 0UL, 0UL)] // the hook's script account is account 0
    [InlineData("certificate", 2, 0UL, 0UL)] // the hook's certificate is certificate 0
    public async Task AHookRedeemerInRedeemerSetJoinsTheTemplateRedeemers(string hook, int tag, ulong index, ulong spend)
    {
        TransactionTemplateBuilder<int> template = Template()
            .AddInput((options, ignored) =>
            {
                options.Utxo = Utxo(0x20, 20_000_000);
                _ = options.SetRedeemerBuilder(_ => PlutusInt.Create(1));
            })
            .AddPreBuildHook((builder, _, _) => _ = hook switch
            {
                "mint" => builder.AddMint(PolicyId.Parse(A), "01", 1, TestScripts.ValidityRange, PlutusInt.Create(2)),
                "input" => builder.AddInput(new InputBuilder(Funds.Outref, Funds.Output).PlutusScriptInlineDatum(TestScripts.ValidityRange, PlutusInt.Create(2))),
                "withdrawal" => builder.AddWithdrawal(ScriptAccount, 0, TestScripts.ValidityRange, PlutusInt.Create(2)),
                _ => builder.AddCertificate(Delegation(ScriptHash), TestScripts.ValidityRange, PlutusInt.Create(2))
            });

        Dictionary<(int Tag, ulong Index), string> expected = new() { [(0, spend)] = Data(1), [(tag, index)] = Data(2) };
        Assert.Equal(expected, Pointers(await Build(template)));
        Assert.Equal(expected, Pointers(await Build(template))); // a second run of the same template gives the same
    }

    /// <summary>A redeemer builder reads the indices of the body the hooks leave: an input a hook adds, or a reference input a hook adds (ledger: scripts read the sorted inputs and reference inputs, Conway/TxInfo.hs:468-469, :510-511).</summary>
    [Theory]
    [InlineData(false)] // the hook spends Funds (00…), before the anchor (20…): the anchor is input 1
    [InlineData(true)] // the hook references 10…, before the oracle (40…): the oracle is reference input 1
    public async Task RedeemerDataReadsTheIndicesOfTheBodyTheHooksLeave(bool reference)
    {
        ResolvedInput anchor = Utxo(0x20, 20_000_000), oracle = Utxo(0x40, 5_000_000), earlier = Utxo(0x10, 5_000_000);
        int inputs = 0;
        ResolvedInput[] wallet = reference ? [earlier] : [];
        TransactionTemplateBuilder<int> template = Template(wallet).AddMint((options, _) =>
        {
            options.Policy = PolicyId.Parse(A);
            options.Assets["01"] = 1;
            options.SetRedeemerBuilder((mapping, _, builder) =>
            {
                inputs = builder.Inputs.Count;
                return PlutusInt.Create((int)(reference ? mapping.GetReferenceInput("oracle") : mapping.GetInput("anchor").InputIndex));
            });
        });
        template = reference
            ? template.AddReferenceInput((options, _) => { options.Utxo = oracle; options.Id = "oracle"; })
                .AddPreBuildHook((builder, _, _) => builder.AddReferenceInput(earlier.Outref))
            : template.AddInput((options, _) => { options.Utxo = anchor; options.Id = "anchor"; })
                .AddPreBuildHook((builder, _, _) => builder.AddInput(Funds.Outref));

        Dictionary<(int Tag, ulong Index), string> expected = new() { [(1, 0)] = Data(1) };
        Assert.Equal(expected, Pointers(await Build(template)));
        Assert.Equal(reference ? 1 : 2, inputs);
    }

    /// <summary>A redeemer builder that reads an input Id the template never placed fails the build with that Id, not with input index 0.</summary>
    [Fact]
    public async Task RedeemerDataForAnIdTheTemplateNeverPlacedThrowsKeyNotFound()
    {
        TransactionTemplateBuilder<int> template = Template().AddMint((options, _) =>
        {
            options.Policy = PolicyId.Parse(A);
            options.Assets["01"] = 1;
            options.SetRedeemerBuilder((mapping, _, _) => PlutusInt.Create((int)mapping.GetInput("anchr").InputIndex));
        }).AddInput((options, _) => { options.Utxo = Utxo(0x20, 20_000_000); options.Id = "anchor"; });

        KeyNotFoundException error = await Assert.ThrowsAsync<KeyNotFoundException>(() => template.Build(eval: false)(0, TestContext.Current.CancellationToken));
        Assert.Contains("anchr", error.Message, StringComparison.Ordinal);
    }

    /// <summary>The body's auxiliary data hash covers the metadata that the hooks and the redeemer builders leave: it is computed after both have run.</summary>
    [Theory]
    [InlineData(true, false, false, new[] { 674UL, 721UL })] // a hook adds 674 to the template's 721
    [InlineData(true, true, false, new[] { 674UL })] // a hook replaces the template's 721 with 674
    [InlineData(false, true, false, new[] { 674UL })] // a hook sets 674 on a template with no metadata
    [InlineData(false, false, true, new[] { 674UL })] // a mint redeemer builder adds 674 to a template with no metadata
    public async Task AuxiliaryDataHashCoversTheDataTheHooksAndRedeemerBuildersLeave(bool templateMetadata, bool replace, bool redeemerBuilder, ulong[] labels)
    {
        static Metadata Label(ulong label) => Metadata.Create(new Dictionary<ulong, TransactionMetadatum> { [label] = MetadatumText.Create("msg") });
        TransactionBuilder Change(TransactionBuilder builder) => replace ? builder.SetMetadata(Label(674)) : builder.AddMetadata(674, MetadatumText.Create("msg"));

        TransactionTemplateBuilder<int> template = redeemerBuilder
            ? Template().AddMint((options, ignored) =>
            {
                options.Policy = PolicyId.Parse(A);
                options.Assets["01"] = 1;
                options.SetRedeemerBuilder((_, _, builder) =>
                {
                    _ = Change(builder);
                    return PlutusInt.Create(1);
                });
            })
            : Template().AddPreBuildHook((builder, _, _) => Change(builder));
        if (templateMetadata)
        {
            template = template.SetMetadata(_ => Label(721));
        }

        PostMaryTransaction tx = await Build(template);
        AuxiliaryData aux = Assert.NotNull(tx.AuxiliaryData);
        Assert.Equal(labels, aux.Metadata?.Value.Keys.Order());
        Assert.Equal(new Hash32(HashUtil.Blake2b256(CborSerializer.Serialize(aux))), tx.Body.AuxiliaryDataHash);
    }

    /// <summary>An input Id with a spend redeemer builder and no UTxO is an Id the template never placed: the build fails with the missing key.</summary>
    [Fact]
    public async Task SpendRedeemerForAnIdTheTemplateNeverPlacedStillThrowsKeyNotFound()
    {
        TransactionTemplateBuilder<int> template = Template().AddInput((options, ignored) =>
        {
            options.Id = "ghost";
            _ = options.SetRedeemerBuilder(_ => PlutusInt.Create(1));
        });

        _ = await Assert.ThrowsAsync<KeyNotFoundException>(() => template.Build(eval: false)(0, TestContext.Current.CancellationToken));
    }

    /// <summary>Two input configs that each place an input under one nonempty Id fail the build before any hook or redeemer builder runs; an Id that differs by case, or a second config that places no input, builds as before.</summary>
    [Theory]
    [InlineData("shared", true)]
    [InlineData("shared", true, true, true)] // the hook would drop the second input
    [InlineData("shared", true, false)] // no redeemer builder
    [InlineData("Shared", false)] // Ids compare by ordinal: no second binding
    [InlineData("shared", false, true, false, false)] // the second config places no input: a repeated label, not a second binding
    public async Task ASpendingInputIdCannotBeBoundTwice(string secondId, bool duplicate, bool withBuilder = true, bool removeSecond = false, bool bindSecond = true)
    {
        ResolvedInput first = Utxo(0x20, 20_000_000), second = Utxo(0x30, 20_000_000);
        int factoryCalls = 0;
        bool hookRan = false;
        TransactionTemplateBuilder<int> template = Template()
            .AddInput((options, ignored) =>
            {
                options.Utxo = first;
                options.Id = "shared";
                if (withBuilder)
                {
                    _ = options.SetRedeemerBuilder(_ => { factoryCalls++; return PlutusInt.Create(9); });
                }
            })
            .AddInput((options, _) =>
            {
                options.Utxo = bindSecond ? second : null;
                options.Id = secondId;
            });
        if (removeSecond)
        {
            _ = template.AddPreBuildHook((builder, _, _) => { hookRan = true; _ = builder.SetInputs([first.Outref]); });
        }

        await StaticMapRow(template, duplicate, "The input Id \"shared\" is used by more than one input config; give each input its own Id.", (0, 0));
        Assert.False(hookRan);
        Assert.Equal(duplicate ? 0 : 1, factoryCalls);
    }

    /// <summary>Two reference input configs that each place a reference input under one nonempty Id fail the build before any redeemer builder runs; an Id that differs by case, or a second config that places no reference input, builds as before, and the Id reads as the first config's reference input.</summary>
    [Theory]
    [InlineData("oracle", true)]
    [InlineData("Oracle", false)] // Ids compare by ordinal: no second binding; the second (40…) sorts before the first (50…), so "oracle" is reference input 1
    [InlineData("oracle", false, false)] // the second config places no reference input: a repeated label, not a second binding; "oracle" is reference input 0
    public async Task AReferenceInputIdCannotBeBoundTwice(string secondId, bool duplicate, bool bindSecond = true)
    {
        ResolvedInput first = Utxo(0x50, 5_000_000), second = Utxo(0x40, 5_000_000);
        int oracle = -1;
        TransactionTemplateBuilder<int> template = Template()
            .AddReferenceInput((options, _) => { options.Utxo = first; options.Id = "oracle"; })
            .AddReferenceInput((options, _) => { options.Utxo = bindSecond ? second : null; options.Id = secondId; })
            .AddMint((options, _) =>
            {
                options.Policy = PolicyId.Parse(A);
                options.Assets["01"] = 1;
                options.SetRedeemerBuilder((mapping, _, _) => { oracle = (int)mapping.GetReferenceInput("oracle"); return PlutusInt.Create(9); });
            });

        await StaticMapRow(template, duplicate, "The reference input Id \"oracle\" is used by more than one reference input config; give each reference input its own Id.", (1, 0));
        Assert.Equal(duplicate ? -1 : bindSecond ? 1 : 0, oracle); // -1: no redeemer builder ran
    }

    /// <summary>An input config must give the same answer on every call. One that places another input under its Id once a hook has swapped the two fails the build with the missing key, as an Id the template never placed does.</summary>
    [Fact]
    public async Task AnInputConfigThatChangesItsAnswerAfterAHookFailsWithTheMissingKey()
    {
        ResolvedInput first = Utxo(0x20, 20_000_000), second = Utxo(0x30, 20_000_000), placed = first;
        TransactionTemplateBuilder<int> template = Template(second)
            .AddInput((options, ignored) =>
            {
                options.Utxo = placed;
                options.Id = "locked";
                _ = options.SetRedeemerBuilder(_ => PlutusInt.Create(9));
            })
            .AddPreBuildHook((builder, _, _) => { placed = second; _ = builder.SetInputs([second.Outref]); });

        _ = await Assert.ThrowsAsync<KeyNotFoundException>(() => template.Build(eval: false)(0, TestContext.Current.CancellationToken));
    }

    /// <summary>A callback that reads an input a pre-build hook removed fails the build with the missing key, though the output "paid" still names it: the redeemer builder, and a hook after the hook that removed it.</summary>
    [Theory]
    [InlineData(false)] // the redeemer builder: the output feed passes on no outputs for the removed input
    [InlineData(true)] // a later hook: it reads the body the hooks before it left
    public async Task ACallbackThatReadsAnInputAHookRemovedFailsWithTheMissingKey(bool inHook)
    {
        ResolvedInput anchor = Utxo(0x20, 20_000_000);
        static ulong Read(InputOutputMapping mapping) => mapping.GetInput("anchor").InputIndex;
        TransactionTemplateBuilder<int> template = Template()
            .AddInput((options, _) => { options.Utxo = anchor; options.Id = "anchor"; })
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(2_000_000); options.AssociatedInputId = "anchor"; options.Id = "paid"; })
            .AddMint((options, _) =>
            {
                options.Policy = PolicyId.Parse(A);
                options.Assets["01"] = 1;
                options.SetRedeemerBuilder((mapping, _, _) => PlutusInt.Create(inHook ? 0 : (int)Read(mapping)));
            })
            .AddPreBuildHook((builder, _, _) => builder.SetInputs([Funds.Outref]));
        if (inHook)
        {
            _ = template.AddPreBuildHook((_, mapping, _) => Read(mapping));
        }

        KeyNotFoundException error = await Assert.ThrowsAsync<KeyNotFoundException>(() => template.Build(eval: false)(0, TestContext.Current.CancellationToken));
        Assert.Equal("No input is associated with the Id \"anchor\".", error.Message);
    }

    /// <summary>A pre-build hook reads the indices of the body the hooks before it left: an input an earlier hook adds moves the anchor for the next hook (ledger: scripts read the sorted inputs, Conway/TxInfo.hs:468-469).</summary>
    [Fact]
    public async Task ALaterHookReadsTheIndicesOfTheBodyAnEarlierHookLeaves()
    {
        ResolvedInput anchor = Utxo(0x20, 20_000_000);
        int read = -1;
        TransactionTemplateBuilder<int> template = Template()
            .AddInput((options, _) => { options.Utxo = anchor; options.Id = "anchor"; })
            .AddPreBuildHook((builder, _, _) => builder.AddInput(Funds.Outref))
            .AddPreBuildHook((_, mapping, _) => read = (int)mapping.GetInput("anchor").InputIndex);

        _ = await Build(template);
        Assert.Equal(1, read); // Funds (00…) sorts before the anchor (20…)
    }

    /// <summary>A pre-build hook reads the reference inputs of the body the hooks before it left: once an earlier hook has replaced them by "backup", the next hook reads "backup" at its new index and fails with the missing key on the removed "oracle".</summary>
    [Fact]
    public async Task ALaterHookReadsTheReferenceInputsOfTheBodyAnEarlierHookLeaves()
    {
        ResolvedInput oracle = Utxo(0x40, 5_000_000), backup = Utxo(0x60, 5_000_000);
        int read = -1;
        TransactionTemplateBuilder<int> template = Template()
            .AddReferenceInput((options, _) => { options.Utxo = oracle; options.Id = "oracle"; })
            .AddReferenceInput((options, _) => { options.Utxo = backup; options.Id = "backup"; })
            .AddPreBuildHook((builder, _, _) => builder.SetReferenceInputs([backup.Outref]))
            .AddPreBuildHook((_, mapping, _) =>
            {
                read = (int)mapping.GetReferenceInput("backup");
                _ = mapping.GetReferenceInput("oracle");
            });

        KeyNotFoundException error = await Assert.ThrowsAsync<KeyNotFoundException>(() => template.Build(eval: false)(0, TestContext.Current.CancellationToken));
        Assert.Equal("No reference input is associated with the Id \"oracle\".", error.Message);
        Assert.Equal(0, read); // "backup" (60…) is the only reference input the first hook leaves; before it, "oracle" (40…) sorted first and made it 1
    }

    /// <summary>"fee" is the Id for outputs tied to no input: a redeemer builder reads the index of an output that names it.</summary>
    [Fact]
    public async Task ARedeemerBuilderReadsTheIndexOfAnOutputThatNamesFee()
    {
        TransactionTemplateBuilder<int> template = Template()
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(2_000_000); options.AssociatedInputId = "fee"; options.Id = "tip"; })
            .AddMint((options, _) =>
            {
                options.Policy = PolicyId.Parse(A);
                options.Assets["01"] = 1;
                options.SetRedeemerBuilder((mapping, _, _) => PlutusInt.Create((int)mapping.GetInput("fee").OutputIndexes["tip"]));
            });

        Dictionary<(int Tag, ulong Index), string> expected = new() { [(1, 0)] = Data(1) };
        Assert.Equal(expected, Pointers(await Build(template)));
    }

    /// <summary>An output Id follows its output through a pre-build hook. "tip" is written as the template's own output is, so it is the second of two equal outputs: a hook that puts another output first
    /// moves it to 2, one that changes it where it stands keeps it at 1, and one that removes it fails the build by its Id, also when the other output takes its place.</summary>
    [Theory]
    [InlineData("moved", 2)]
    [InlineData("changed", 1)]
    [InlineData("changed before", 1)] // the hook changes the equal output before "tip" where it stands
    [InlineData("removed", null)]
    [InlineData("replaced", null)] // as many outputs as before, and the one now at 1 was at 0
    public async Task AnOutputIdFollowsItsOutputThroughAHook(string hook, int? index)
    {
        TransactionOutput extra = PostAlonzoTransactionOutput.Create(new AddressBytes(Funds.Output.Address), Lovelace.Create(3_000_000));
        TransactionTemplateBuilder<int> template = Template()
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(2_000_000); options.AssociatedInputId = "fee"; options.Id = "tip"; })
            .AddMint((options, _) =>
            {
                options.Policy = PolicyId.Parse(A);
                options.Assets["01"] = 1;
                options.SetRedeemerBuilder((mapping, _, _) => PlutusInt.Create((int)mapping.GetInput("fee").OutputIndexes["tip"]));
            })
            .AddPreBuildHook((builder, _, _) => builder.SetOutputs(hook switch
            {
                "moved" => [extra, .. builder.Outputs],
                "changed" => [builder.Outputs[0], extra],
                "changed before" => [extra, builder.Outputs[1]],
                "removed" => [builder.Outputs[0]],
                "replaced" => [extra, builder.Outputs[0]],
                _ => throw new ArgumentOutOfRangeException(nameof(hook))
            }));

        if (index is not { } read)
        {
            InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => template.Build(eval: false)(0, TestContext.Current.CancellationToken));
            Assert.Equal("A pre-build hook removed the output \"tip\": a hook may move an output that has an Id, or change it where it stands if it leaves as many outputs.", error.Message);
            return;
        }

        Dictionary<(int Tag, ulong Index), string> expected = new() { [(1, 0)] = Data(read) };
        Assert.Equal(expected, Pointers(await Build(template)));
    }

    /// <summary>An output Id follows its own output among outputs written alike. After the template's own output stand equal outputs with the given Ids, an empty one giving none,
    /// all tied to "anchor"; a hook changes or moves some of them, and a later hook reads each Id at its own output, or the build fails by the Id of the output the hook removed.</summary>
    [Theory]
    [InlineData("changed", "first,", null, 1UL)] // the hook writes a new output in the place of "first", and the equal output after it stays at 2
    [InlineData("changed", "first,second", null, 1UL, 2UL)]
    [InlineData("shifted", "first,", null, 2UL)] // a new output after the template's own pushes the others on and the last goes: "first" moves to 2
    [InlineData("shifted", "first,second", "second")] // "second" was the last
    [InlineData("shifted", "first,second,", null, 2UL, 3UL)]
    [InlineData("swapped", "first,second", null, 2UL, 1UL)]
    [InlineData("rewritten", "first,second", null, 0UL, 1UL)] // the hook writes both anew with the same bytes, before the template's own
    [InlineData("removed", "first,second", "first")] // the hook drops "first"
    public async Task AnOutputIdFollowsItsOwnOutputAmongEqualOutputs(string hook, string ids, string? removed, params ulong[] indexes)
    {
        ArgumentNullException.ThrowIfNull(ids);
        Dictionary<string, ulong> read = [];
        TransactionOutput extra = PostAlonzoTransactionOutput.Create(new AddressBytes(Funds.Output.Address), Lovelace.Create(3_000_000));
        TransactionTemplateBuilder<int> template = Template().AddInput((options, _) => { options.Utxo = Utxo(0x20, 20_000_000); options.Id = "anchor"; });
        foreach (string id in ids.Split(','))
        {
            _ = template.AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(4_000_000); options.AssociatedInputId = "anchor"; options.Id = id; });
        }

        _ = template
            .AddPreBuildHook((builder, _, _) => builder.SetOutputs(hook switch
            {
                "changed" => [builder.Outputs[0], extra, .. builder.Outputs.Skip(2)],
                "shifted" => [builder.Outputs[0], extra, .. builder.Outputs.Skip(1).SkipLast(1)],
                "swapped" => [builder.Outputs[0], builder.Outputs[2], builder.Outputs[1]],
                "rewritten" => [.. builder.Outputs.Skip(1).Select(output => output.Detach()), builder.Outputs[0]],
                "removed" => [builder.Outputs[0], builder.Outputs[2]],
                _ => throw new ArgumentOutOfRangeException(nameof(hook))
            }))
            .AddPreBuildHook((_, mapping, _) => read = mapping.GetInput("anchor").OutputIndexes);

        if (removed is { })
        {
            InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => template.Build(eval: false)(0, TestContext.Current.CancellationToken));
            Assert.Equal($"A pre-build hook removed the output \"{removed}\": a hook may move an output that has an Id, or change it where it stands if it leaves as many outputs.", error.Message);
            return;
        }

        _ = await Build(template);
        Assert.Equal(ids.Split(',').Where(id => id.Length > 0).Zip(indexes).ToDictionary(pair => pair.First, pair => pair.Second), read);
    }

    /// <summary>A change that a pre-build hook marks leaves the transaction, and the template's own change goes last: "tip", which the hook writes after the marked output,
    /// is at 2 among the hook's outputs and at 1 in the transaction, where its redeemer points.</summary>
    [Fact]
    public async Task AnOutputIdAfterAChangeAHookMarksPointsAtItsPlaceInTheTransaction()
    {
        TransactionOutput extra = PostAlonzoTransactionOutput.Create(new AddressBytes(Funds.Output.Address), Lovelace.Create(3_000_000));
        TransactionTemplateBuilder<int> template = Template()
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(2_000_000); options.AssociatedInputId = "fee"; options.Id = "tip"; })
            .AddMint((options, _) =>
            {
                options.Policy = PolicyId.Parse(A);
                options.Assets["01"] = 1;
                options.SetRedeemerBuilder((mapping, _, _) => PlutusInt.Create((int)mapping.GetInput("fee").OutputIndexes["tip"]));
            })
            .AddPreBuildHook((builder, _, _) =>
            {
                TransactionOutput[] outputs = [.. builder.Outputs];
                _ = builder.SetOutputs([]).AddOutput(extra, isChange: true).AddOutput(outputs[0]).AddOutput(outputs[1]);
            });

        Dictionary<(int Tag, ulong Index), string> expected = new() { [(1, 0)] = Data(1) };
        Assert.Equal(expected, Pointers(await Build(template)));
    }

    /// <summary>A later pre-build hook reads the index the hook before it left an output with an Id: the first hook swaps "paid" (1) and the template's own output,
    /// which differ in amount, so the second reads 0.</summary>
    [Fact]
    public async Task ALaterHookReadsTheIndexAnEarlierHookLeftAnOutput()
    {
        int read = -1;
        TransactionTemplateBuilder<int> template = Template()
            .AddInput((options, _) => { options.Utxo = Utxo(0x20, 20_000_000); options.Id = "anchor"; })
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(3_000_000); options.AssociatedInputId = "anchor"; options.Id = "paid"; })
            .AddPreBuildHook((builder, _, _) => builder.SetOutputs([builder.Outputs[1], builder.Outputs[0]]))
            .AddPreBuildHook((_, mapping, _) => read = (int)mapping.GetInput("anchor").OutputIndexes["paid"]);

        _ = await Build(template);
        Assert.Equal(0, read);
    }

    /// <summary>A pre-build hook reads the index of an output that names "fee", as a redeemer builder does.</summary>
    [Fact]
    public async Task AHookReadsTheIndexOfAnOutputThatNamesFee()
    {
        int read = -1;
        TransactionTemplateBuilder<int> template = Template()
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(2_000_000); options.AssociatedInputId = "fee"; options.Id = "tip"; })
            .AddPreBuildHook((_, mapping, _) => read = (int)mapping.GetInput("fee").OutputIndexes["tip"]);

        _ = await Build(template);
        Assert.Equal(1, read);
    }

    /// <summary>"fee" is the template's own Id for outputs tied to no input, so an input config that takes it is refused.</summary>
    [Fact]
    public async Task AnInputConfigThatTakesTheIdFeeIsRefused()
    {
        TransactionTemplateBuilder<int> template = Template()
            .AddInput((options, _) => { options.Utxo = Utxo(0x20, 20_000_000); options.Id = "fee"; });

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => template.Build(eval: false)(0, TestContext.Current.CancellationToken));
        Assert.Equal("The input Id \"fee\" is the template's own, for outputs tied to no input; give the input another Id.", error.Message);
    }

    /// <summary>A static redeemer map on an input a hook removed fails the build by the input's Id; on an input the hooks leave, its entry is kept (ledger: a redeemer without a Spend purpose is ExtraRedeemers, Alonzo/Rules/Utxow.hs:251-275).</summary>
    [Theory]
    [InlineData(true)] // the hook drops "locked": its map would be a redeemer for a Spend purpose the body lacks
    [InlineData(false)] // the hooks leave it: the key 01… sorts first, so "locked" is input 1 and the entry (0,1) stands as written
    [InlineData(true, true)] // the hook drops "locked" and also sets a whole redeemer list: the map still fails the build by name (the checks run before anything reads the hook's redeemers)
    public async Task StaticSpendRedeemerMapOfAnInputAHookRemovedFailsByName(bool removed, bool list = false) =>
        await StaticMapRow(LockedInput(removed, true, options => options.Redeemer = TaggedMap(0, (1, 9)), list: list), removed,
            "A pre-build hook removed the spending input \"locked\", which has a spend redeemer map.", (0, 1));

    /// <summary>A spend redeemer builder on an input a hook removed fails the build by the input's Id.</summary>
    [Fact]
    public async Task SpendRedeemerBuilderOfAnInputAHookRemovedFailsByName() =>
        await StaticMapRow(LockedInput(true, true, options => options.SetRedeemerBuilder(_ => PlutusInt.Create(9))), true,
            "A pre-build hook removed the spending input \"locked\", which has a spend redeemer builder.", (0, 1));

    /// <summary>An input's own redeemer builder that returns a redeemer of another tag than Spend fails the build by the tag and the input (its Id, else its UTxO reference); the redeemer is not written under that tag at the input's place.</summary>
    [Theory]
    [InlineData(RedeemerTag.Mint, true)]
    [InlineData(RedeemerTag.Reward, false)]
    public async Task RedeemerBuilderOfAnInputThatReturnsAnotherTagThanSpendFailsByTheTagAndTheInput(RedeemerTag tag, bool named)
    {
        string input = named ? "\"locked\"" : $"{string.Concat(Enumerable.Repeat("20", 32))}#0";
        await StaticMapRow(LockedInput(false, named, options => options.RedeemerBuilder = (_, _, _) => new Redeemer<ICborType>(tag, PlutusInt.Create(9), RedeemerBuilder.DefaultExUnits())), true,
            $"The redeemer builder of the spending input {input} returned a {tag} redeemer; an input's redeemer has the Spend tag.", (0, 1));
    }

    /// <summary>A spend redeemer on an input with no Id, which a hook removed, fails the build by the UTxO reference the input was placed with, for a static map and for a builder; an input the hooks leave keeps its map entry.</summary>
    [Theory]
    [InlineData(true, false)] // the hook drops the input: the build names its reference
    [InlineData(false, false)] // the hooks leave it: the entry (0,1) stands
    [InlineData(true, true)] // a redeemer builder on a removed input names the reference too
    [InlineData(true, false, true)] // an Id of "" is no Id: a map on a removed input names the reference too
    [InlineData(true, true, true)] // and a builder
    public async Task SpendRedeemerOfAnInputWithNoIdAHookRemovedFailsByTheReference(bool removed, bool builder, bool emptyId = false)
    {
        void SetRedeemer(InputOptions<int> options)
        {
            if (builder) { _ = options.SetRedeemerBuilder(_ => PlutusInt.Create(9)); } else { options.Redeemer = TaggedMap(0, (1, 9)); }
        }

        await StaticMapRow(LockedInput(removed, false, SetRedeemer, emptyId: emptyId), removed,
            $"A pre-build hook removed the spending input {string.Concat(Enumerable.Repeat("20", 32))}#0, which has a spend redeemer {(builder ? "builder" : "map")}.", (0, 1));
    }

    /// <summary>A spend redeemer builder on an input with no Id, null or "", points at that input's own place in the body: the inputs of two other configs sort lower and make it input 2.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task ASpendRedeemerBuilderWithoutAnIdPointsAtItsOwnInput(string? id)
    {
        TransactionTemplateBuilder<int> template = Template()
            .AddInput((options, _) => options.Utxo = Utxo(0x10, 5_000_000))
            .AddInput((options, ignored) =>
            {
                options.Utxo = Utxo(0x20, 20_000_000);
                options.Id = id;
                _ = options.SetRedeemerBuilder(_ => PlutusInt.Create(9));
            })
            .AddInput((options, _) => options.Utxo = Utxo(0x01, 5_000_000));

        Dictionary<(int Tag, ulong Index), string> expected = new() { [(0, 2)] = Data(9) };
        Assert.Equal(expected, Pointers(await Build(template)));
    }

    /// <summary>A spend redeemer builder on an input with no Id and no UTxO has no input to point at: the build throws rather than leave the redeemer out.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task ASpendRedeemerBuilderWithoutAnIdOrAUtxoIsRefused(string? id)
    {
        TransactionTemplateBuilder<int> template = Template().AddInput((options, ignored) =>
        {
            options.From = "change";
            options.Id = id;
            _ = options.SetRedeemerBuilder(_ => PlutusInt.Create(9));
        });

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => template.Build(eval: false)(0, TestContext.Current.CancellationToken));
        Assert.Equal("An input config has a redeemer builder but places no input: set Utxo or UtxoRef.", error.Message);
    }

    /// <summary>A static redeemer map on a mint config whose policy a hook removed fails the build by the policy; with the policy still minted, its entry is kept.</summary>
    [Theory]
    [InlineData(true)] // the hook replaces the mint with policy C: A is gone
    [InlineData(false)] // the mint stays: A is policy 0 and the entry (1,0) stands as written
    public async Task StaticMintRedeemerMapOfAPolicyAHookRemovedFailsByName(bool removed)
    {
        TransactionTemplateBuilder<int> template = Template()
            .AddMint((options, _) =>
            {
                options.Policy = PolicyId.Parse(A);
                options.Assets["01"] = 1;
                options.Redeemer = TaggedMap(1, (0, 9));
            })
            .AddPreBuildHook((builder, _, _) =>
            {
                if (removed) { _ = builder.SetMint(MintBuilder.Create().AddToken(PolicyId.Parse(C), "01", 1).Build()); }
            });

        await StaticMapRow(template, removed, $"The mint holds nothing under the policy \"{A}\", which has a mint redeemer map: a pre-build hook removed it, or its quantities add up to 0.", (1, 0));
    }

    /// <summary>A static redeemer map on a withdrawal config whose account a hook removed fails the build by the config's party; with the account still withdrawn from, its entry is kept.</summary>
    [Theory]
    [InlineData(true)] // the hook replaces the withdrawals with the key account: the script account is gone
    [InlineData(false)] // the withdrawals stay: the script account is withdrawal 0 and the entry (3,0) stands as written
    public async Task StaticWithdrawalRedeemerMapOfAnAccountAHookRemovedFailsByName(bool removed)
    {
        TransactionTemplateBuilder<int> template = Template()
            .AddStaticParty("script", Bech32(ScriptAccount))
            .AddWithdrawal((options, _) =>
            {
                options.From = "script";
                options.Redeemer = TaggedMap(3, (0, 9));
            })
            .AddPreBuildHook((builder, _, _) =>
            {
                if (removed)
                {
                    _ = builder.SetWithdrawals(Withdrawals.Create(CborMap<RewardAccount, ulong>.Create([new(new RewardAccount(Convert.FromHexString(KeyAccount)), 0)])));
                }
            });

        await StaticMapRow(template, removed, "A pre-build hook removed the withdrawal account of party \"script\", which has a withdrawal redeemer map.", (3, 0));
    }

    /// <summary>A template adds the UTxOs it resolves itself to a copy of the provider's list: a provider that keeps its list and gives that list out finds it unchanged after two runs.</summary>
    [Fact]
    public async Task ATemplateLeavesTheProvidersOwnListAsItWas()
    {
        List<ResolvedInput> kept = [Funds];
        TransactionTemplateBuilder<int> template = TransactionTemplateBuilder.Create<int>(new KeptList(Provider(), kept))
            .SetChangeAddress(BlockfrostTests.Address)
            .AddInput((options, _) => options.Utxo = Utxo(0x20, 20_000_000))
            .AddOutput((options, _) =>
            {
                options.To = "change";
                options.Amount = Lovelace.Create(2_000_000);
            });

        _ = await Build(template);
        _ = await Build(template);

        Assert.Equal(Funds, Assert.Single(kept));
    }

    private static CliSnapshotProvider Provider(params ResolvedInput[] more) => new(CliVectors.Load(CliVectors.Root).Parameters(CliVectors.G1), [Funds, .. more]);

    private static TransactionTemplateBuilder<int> Template(params ResolvedInput[] more) => TransactionTemplateBuilder.Create<int>(Provider(more))
        .SetChangeAddress(BlockfrostTests.Address)
        .AddOutput((options, _) =>
        {
            options.To = "change";
            options.Amount = Lovelace.Create(2_000_000);
        });

    private static MintConfig<int> Mint(string policy, int? redeemer) => (options, _) =>
    {
        options.Policy = PolicyId.Parse(policy);
        options.Assets["01"] = 1;
        if (redeemer.HasValue)
        {
            options.SetRedeemerBuilder(_ => PlutusInt.Create(redeemer.Value));
        }
    };

    private static StakeDelegation Delegation(byte[] hash, int credential = 1) => StakeDelegation.Create(Credential.Create(credential, new Hash28(hash)), new PoolId(PoolHash));

    private sealed record ChangeParameters(Dictionary<string, (string address, bool isChange)> Parties) : ITransactionParameters;

    /// <summary>A template whose provider also holds a UTxO of 20 ADA at the owner's address.</summary>
    private static TransactionTemplateBuilder<ChangeParameters> OwnerTemplate() => TransactionTemplateBuilder.Create<ChangeParameters>(Provider(new ResolvedInput(Utxo(0x20, 0).Outref,
        PostAlonzoTransactionOutput.Create(new AddressBytes(WalletAddress.FromBech32(Owner).ToBytes()), Lovelace.Create(20_000_000)))));

    /// <summary>Builds the template from the parameters and checks that its one output, the change, goes to the owner.</summary>
    private static async Task OwnerReceivesTheChange(TransactionTemplateBuilder<ChangeParameters> template, ChangeParameters parameters)
    {
        PostMaryTransaction tx = Assert.IsType<PostMaryTransaction>((await template.Build(eval: false)(parameters, TestContext.Current.CancellationToken)).Value);

        Assert.Equal(WalletAddress.FromBech32(Owner).ToBytes(), Assert.Single(tx.Body.Outputs).Address.ToArray());
    }

    /// <summary>Checks that a build from the parameters throws InvalidOperationException whose message lists the claiming parties as given.</summary>
    private static async Task ChangeRefused(ChangeParameters parameters, string parties)
    {
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => OwnerTemplate().Build(eval: false)(parameters, TestContext.Current.CancellationToken));
        Assert.Contains(parties, error.Message, StringComparison.Ordinal);
    }

    private static ResolvedInput Utxo(byte id, ulong lovelace) => new(TransactionInput.Create(new TxId([.. Enumerable.Repeat(id, 32)]), 0),
        PostAlonzoTransactionOutput.Create(new AddressBytes(Funds.Output.Address), Lovelace.Create(lovelace)));

    /// <summary>A UTxO of the given lovelace at the address, under the transaction id that Utxo gives the id.</summary>
    private static ResolvedInput Held(string address, byte id, ulong lovelace) => new(Utxo(id, 0).Outref,
        PostAlonzoTransactionOutput.Create(new AddressBytes(WalletAddress.FromBech32(address).ToBytes()), Lovelace.Create(lovelace)));

    /// <summary>Checks that the transaction spends exactly the given UTxOs.</summary>
    private static void SpendsOnly(PostMaryTransaction tx, params ResolvedInput[] utxos)
    {
        Assert.Equal(utxos.Length, tx.Body.Inputs.Count());
        Assert.All(utxos, utxo => Assert.Contains(tx.Body.Inputs, input => TxBuilder.InputComparer.Compare(input, utxo.Outref) == 0));
    }

    private static RedeemerMap HookMap(params (ulong Index, int Number)[] entries) => TaggedMap(1, entries);

    private static RedeemerMap TaggedMap(int tag, params (ulong Index, int Number)[] entries) => RedeemerMap.Create(CborMap<RedeemerKey, RedeemerValue>.Create(
        entries.ToDictionary(entry => RedeemerKey.Create(tag, entry.Index), entry => RedeemerValue.Create(PlutusInt.Create(entry.Number), RedeemerBuilder.DefaultExUnits()))));

    /// <summary>A row of the static-map theories: with the item removed the build fails with the message, else the map's entry (data 9) is kept at its own key.</summary>
    private static async Task StaticMapRow(TransactionTemplateBuilder<int> template, bool removed, string message, (int Tag, ulong Index) kept)
    {
        if (removed)
        {
            InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => template.Build(eval: false)(0, TestContext.Current.CancellationToken));
            Assert.Equal(message, error.Message);
            return;
        }

        Dictionary<(int Tag, ulong Index), string> expected = new() { [kept] = Data(9) };
        Assert.Equal(expected, Pointers(await Build(template)));
    }

    /// <summary>A template of the input "locked" (20…, with the given redeemer; named by its Id or not) and a key input (01…); a hook drops "locked" when removed.</summary>
    private static TransactionTemplateBuilder<int> LockedInput(bool removed, bool named, Action<InputOptions<int>> redeemer, bool emptyId = false, bool list = false)
    {
        ResolvedInput locked = Utxo(0x20, 20_000_000), key = Utxo(0x01, 5_000_000);
        return Template()
            .AddInput((options, _) =>
            {
                options.Utxo = locked;
                options.Id = emptyId ? "" : named ? "locked" : null;
                redeemer(options);
            })
            .AddInput((options, _) => options.Utxo = key)
            .AddPreBuildHook((builder, _, _) =>
            {
                if (removed) { _ = builder.SetInputs([key.Outref]); }
                if (list) { _ = builder.SetRedeemers(RedeemerList.Create([RedeemerEntry.Create(1, 0, PlutusInt.Create(9), RedeemerBuilder.DefaultExUnits())])); }
            });
    }

    private static async Task<PostMaryTransaction> Build(TransactionTemplateBuilder<int> template) =>
        Assert.IsType<PostMaryTransaction>((await template.Build(eval: false)(0, TestContext.Current.CancellationToken)).Value);

    private static string Bech32(string account) => WalletAddress.FromBytes(Convert.FromHexString(account)).ToBech32();

    private static async Task<(Transaction Tx, List<Dictionary<(int Tag, ulong Index), string>> Drafts)> Complete(Func<TxBuilder, TxBuilder> setup)
    {
        List<Dictionary<(int Tag, ulong Index), string>> drafts = [];
        TxBuilder builder = new TxBuilder(Provider())
            .AddUnspentOutputs([Funds])
            .SetChangeAddress(BlockfrostTests.Address)
            .PayLovelace(BlockfrostTests.Address, 2_000_000)
            .UseEvaluator((draft, _, _) =>
            {
                Dictionary<(int Tag, ulong Index), string> pointers = Pointers(draft);
                drafts.Add(pointers);
                return Task.FromResult<IReadOnlyList<EvaluationResult>>([.. pointers.Keys.Select(k => new EvaluationResult(k.Tag, k.Index, new(0, 0)))]);
            });

        return (await setup(builder).CompleteAsync(TestContext.Current.CancellationToken), drafts);
    }

    private static Dictionary<(int Tag, ulong Index), string> Pointers(Transaction tx)
    {
        if (tx.Witnesses.Redeemers is not { } redeemers)
        {
            return [];
        }

        RedeemerMap map = Assert.IsType<RedeemerMap>(redeemers.Value);
        CborMap<RedeemerKey, RedeemerValue> entries = map.Value;
        // Decoding collapses duplicate keys, so check the original wire count before comparing pointers.
        Assert.Equal(0xA0 + entries.Count, CborSerializer.Serialize(map)[0]);
        return entries.ToDictionary(entry => (entry.Key.Tag, entry.Key.Index), entry => Convert.ToHexString(CborSerializer.Serialize(entry.Value.Data)));
    }

    private static string Data(int number) => Convert.ToHexString(CborSerializer.Serialize(PlutusInt.Create(number)));

    // The snapshot provider, but it keeps one UTxO list and gives that list itself out.
    private sealed class KeptList(CliSnapshotProvider snapshot, List<ResolvedInput> kept) : ICardanoDataProvider
    {
        public NetworkType NetworkType => snapshot.NetworkType;
        public Task<ProtocolParams> GetParametersAsync(CancellationToken cancellationToken = default) => snapshot.GetParametersAsync(cancellationToken);
        public Task<List<ResolvedInput>> GetUtxosAsync(List<string> address, CancellationToken cancellationToken = default) => Task.FromResult(kept);
        public Task<ResolvedInput?> GetUtxoByOutRefAsync(TxId txId, ulong index, CancellationToken cancellationToken = default) => snapshot.GetUtxoByOutRefAsync(txId, index, cancellationToken);
        public Task<TxId> SubmitTransactionAsync(Transaction tx, CancellationToken cancellationToken = default) => snapshot.SubmitTransactionAsync(tx, cancellationToken);
        public Task<Metadata?> GetTransactionMetadataAsync(TxId txId, CancellationToken cancellationToken = default) => snapshot.GetTransactionMetadataAsync(txId, cancellationToken);
    }
}
