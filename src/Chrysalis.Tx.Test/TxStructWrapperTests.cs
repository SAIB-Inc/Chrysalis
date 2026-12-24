using System.Reflection;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Plutus.Types;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models.Cbor;
using Xunit;

namespace Chrysalis.Tx.Test;

public class TxStructWrapperTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("82024101")]
    [InlineData("8200820180")]
    public void TxBuilderResolvesReferenceAndInlineScripts(string? hex)
    {
        Script? script = string.IsNullOrEmpty(hex) ? null : CborSerializer.Deserialize<Script>(Convert.FromHexString(hex));
        byte[] hash = script?.Hash().ToArray() ?? new byte[28];
        ResolvedInput reference = Input(1, hash, Encoded(hex));
        ResolvedInput spend = Input(0, hash, null);
        TxBuilder builder = new TxBuilder(new CliSnapshotProvider(ProtocolParams.Read(new byte[] { 0x80 }), [])).AddReferenceInput(reference);
        Func<List<ResolvedInput>, ScriptHash, Script?> findRef = typeof(TxBuilder).GetMethod("ResolveScriptFromOutputs", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<List<ResolvedInput>, ScriptHash, Script?>>();
        Func<ResolvedInput, List<ResolvedInput>, (Script Script, bool IsReference)> findSpend = typeof(TxBuilder).GetMethod("ResolveScriptForInput", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Func<ResolvedInput, List<ResolvedInput>, (Script Script, bool IsReference)>>(builder);
        if (hex is null)
        {
            Assert.Null(findRef([reference], new ScriptHash(hash)));
            _ = Assert.Throws<InvalidOperationException>(() => findSpend(spend, [reference]));
        }
        else if (hex.Length == 0)
        {
            _ = Assert.Throws<CborDecodeException>(() => findRef([reference], new ScriptHash(hash)));
            _ = Assert.Throws<CborDecodeException>(() => findSpend(spend, [reference]));
        }
        else
        {
            Assert.Equal(hash, findRef([reference], new ScriptHash(hash))?.Hash().ToArray());
            (Script resolved, bool isReference) = findSpend(spend, [reference]);
            Assert.True(isReference);
            Assert.Equal(hash, resolved.Hash().ToArray());
        }

        TxBuilder inlineBuilder = new(new CliSnapshotProvider(ProtocolParams.Read(new byte[] { 0x80 }), []));
        findSpend = typeof(TxBuilder).GetMethod("ResolveScriptForInput", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Func<ResolvedInput, List<ResolvedInput>, (Script Script, bool IsReference)>>(inlineBuilder);
        if (script is not null)
        {
            (Script resolved, bool isReference) = findSpend(reference, [reference]);
            Assert.True(isReference);
            Assert.Equal(hash, resolved.Hash().ToArray());
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("82024101")]
    [InlineData("8200820180")]
    public void ScriptContextAndLookupDistinguishAbsentEmptyAndValid(string? hex)
    {
        CborEncodedValue? encoded = Encoded(hex);
        Script? script = string.IsNullOrEmpty(hex) ? null : CborSerializer.Deserialize<Script>(Convert.FromHexString(hex));
        byte[] hash = script?.Hash().ToArray() ?? new byte[28];
        Func<CborEncodedValue?, UplcDataConstr> toData = typeof(ScriptContextBuilder)
            .GetMethod("ScriptRefToPlutusData", BindingFlags.Static | BindingFlags.NonPublic)!.CreateDelegate<Func<CborEncodedValue?, UplcDataConstr>>();
        UplcDataConstr data = toData(encoded);
        Assert.Equal(script is null ? 1 : 0, (int)data.Tag);
        if (script is null) { Assert.Empty(data.Fields); }
        else { Assert.Equal(hash, Assert.IsType<UplcDataByteString>(Assert.Single(data.Fields)).Value.ToArray()); }

        if (script is MultiSigScript) { return; } // Lookup's native-script behavior is out of scope.
        PostAlonzoTransactionWitnessSet witnesses = PostAlonzoTransactionWitnessSet.Read(new byte[] { 0xA0 });
        DataLookupTable lookup = DataLookupTable.FromTransaction(witnesses, [Input(0, hash, encoded)]);
        if (script is null) { Assert.Null(lookup.GetScript(new ScriptHash(hash))); }
        else
        {
            Assert.Equal(2, lookup.GetScript(new ScriptHash(hash))?.Version);
            Assert.Equal(new byte[] { 0x01 }, lookup.GetScript(new ScriptHash(hash))?.ScriptBytes);
        }
    }

    private static CborEncodedValue? Encoded(string? hex) => hex switch
    {
        null => null,
        "" => default(CborEncodedValue),
        _ => new CborEncodedValue(Convert.FromHexString(hex))
    };

    private static ResolvedInput Input(ulong index, byte[] hash, CborEncodedValue? script) => new(
        TransactionInput.Create(new TxId(new byte[32]), index),
        PostAlonzoTransactionOutput.Create(new AddressBytes((byte[])[0x70, .. hash]), Lovelace.Create(5), scriptRef: script));
}
