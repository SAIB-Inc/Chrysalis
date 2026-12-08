using System.Globalization;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Test;
using Chrysalis.Wallet.Utils;

namespace Chrysalis.IntegrationTests;

/// <summary>
/// The public scripts of the RC tests (plan 5.5). Their hashes are the only credentials of a test besides the wallet's key hash, and no key is derived for them.
/// </summary>
internal static class DevnetScripts
{
    private const string Unit = "(con unit ())";

    // A V3 script. It succeeds when its redeemer is the constructor index of its script info (1 spending, 3 certifying, 4 voting, 5 proposing)
    // and the whole context equals itself, so its cost grows with the context; n only makes the hash distinct.
    internal static Script Guard(int n)
    {
        const string fields = "[ (force (force (builtin sndPair))) [ (builtin unConstrData) ctx ] ]";
        const string redeemer = "[ (force (builtin headList)) [ (force (builtin tailList)) fields ] ]";
        const string info = "[ (force (builtin headList)) [ (force (builtin tailList)) [ (force (builtin tailList)) fields ] ] ]";
        string index = "[ (builtin iData) [ (force (force (builtin fstPair))) [ (builtin unConstrData) " + info + " ] ] ]";
        return Make(3, "[ (lam n (lam ctx [ (lam fields " + If(Equal("ctx", "ctx"), If(Equal(redeemer, index), Unit)) + ") " + fields + " ])) (con integer " + n.ToString(CultureInfo.InvariantCulture) + ") ]");
    }

    // A V1 or V2 spend: the datum must equal the redeemer and the whole context must equal itself.
    internal static Script Spend(int language) => Make(language, "(lam d (lam r (lam c " + If(Equal("c", "c"), If(Equal("d", "r"), Unit)) + ")))");

    // A V1 or V2 script that always fails, so that the node shows the arguments of its failure.
    internal static Script Fail(int language) => Make(language, "(lam d (lam r (lam c (error))))");

    // The enterprise address, the reward account and the credential of a script on a testnet.
    internal static Address AddressOf(Script script) => new((byte[])[0x70, .. script.Hash().AsSpan()]);

    internal static RewardAccount AccountOf(Script script) => new((byte[])[0xf0, .. script.Hash().AsSpan()]);

    internal static Credential CredentialOf(Script script) => Credential.Create(1, new Hash28(script.Hash().AsSpan()));

    // An output with a datum, given by hash (the witness set must then carry it) or inline; with a script it is a reference output.
    internal static TransactionOutput WithDatum(Address to, ulong lovelace, PlutusData datum, bool inline, Script? reference = null)
    {
        byte[] encoded = CborSerializer.Serialize(datum);
        DatumOption option = inline ? InlineDatumOption.Create(1, new CborEncodedValue(encoded)) : DatumHashOption.Create(0, new DatumHash(HashUtil.Blake2b256(encoded)));
        return PostAlonzoTransactionOutput.Create(to, Lovelace.Create(lovelace), option, reference is { } script ? new CborEncodedValue(CborSerializer.Serialize(script)) : null);
    }

    private static string If(string condition, string then, string otherwise = "(error)") =>
        "(force [ [ [ (force (builtin ifThenElse)) " + condition + " ] (delay " + then + ") ] (delay " + otherwise + ") ])";

    private static string Equal(string left, string right) => "[ [ (builtin equalsData) " + left + " ] " + right + " ]";

    private static Script Make(int language, string term)
    {
        byte[] wrapped = TestScripts.Wrap("(program 1.0.0 " + term + ")");
        return language switch
        {
            1 => PlutusV1Script.Create(1, wrapped),
            2 => PlutusV2Script.Create(2, wrapped),
            _ => PlutusV3Script.Create(3, wrapped)
        };
    }
}
