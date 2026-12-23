using System.Collections;
using System.Reflection;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Utils;
using Xunit;

namespace Chrysalis.Tx.Test;

/// <summary>Preserves the transaction callers' behavior across the switch to typed codec errors.</summary>
public class CodecErrorCompatibilityTests
{
    /// <summary>Policy lookup does not turn an invalid multi-asset value into a missing policy.</summary>
    [Fact]
    public void InvalidMultiAssetIsNotAMissingPolicy()
    {
        string present = new('A', 56);
        string absent = new('B', 56);
        MultiAssetOutput assets = MultiAssetOutput.Read(Convert.FromHexString($"A1581C{present}01"));
        MultiAssetMint mint = MultiAssetMint.Read(Convert.FromHexString($"A1581C{present}01"));
        Assert.Null(mint.SignedTokenBundleByPolicyId("not hex"));
        Assert.Null(mint.SignedTokenBundleByPolicyId(absent));
        Assert.Null(mint.SignedTokenBundleByPolicyId("AA"));
        _ = Assert.ThrowsAny<CborDecodeException>(() => mint.SignedTokenBundleByPolicyId(present));
        Assert.Null(MultiAssetExtensions.TokenBundleByPolicyId(assets, "not hex"));
        _ = Assert.ThrowsAny<CborDecodeException>(() => MultiAssetExtensions.TokenBundleByPolicyId(assets, present));
    }

    /// <summary>Hashing a datum set still rejects a non-Plutus first item.</summary>
    [Fact]
    public void ScriptDataHashRejectsInvalidFirstDatum()
    {
        PostAlonzoTransactionWitnessSet witnesses = PostAlonzoTransactionWitnessSet.Read(Convert.FromHexString("A104D9010281F6"));
        Assert.NotNull(witnesses.PlutusDataSet);
        RedeemerMap redeemers = RedeemerMap.Read(Convert.FromHexString("A0"));
        _ = Assert.ThrowsAny<CborDecodeException>(() => DataHashUtil.CalculateScriptDataHash(redeemers, witnesses.PlutusDataSet, [0xA0]));
    }

    /// <summary>A payload the CBOR codec can write but Plutus cannot read is refused, not skipped.</summary>
    [Fact]
    public void TemplateBuilderRefusesANonPlutusRedeemer()
    {
        NonPlutusPayload payload = new(new byte[] { 0x1C });
        _ = Assert.ThrowsAny<CborDecodeException>(() => CborSerializer.Deserialize<PlutusData>(CborSerializer.Serialize(payload)));
        Type builder = typeof(TransactionTemplateBuilder<int>);
        Type contextType = builder.GetNestedType("BuildContext", BindingFlags.NonPublic)!.MakeGenericType(typeof(int));
        object context = Activator.CreateInstance(contextType, nonPublic: true)!;
        MethodInfo process = builder.GetMethod("ProcessRedeemer", BindingFlags.Static | BindingFlags.NonPublic)!;
        TargetInvocationException refused = Assert.Throws<TargetInvocationException>(() => process.Invoke(null, [context, new Redeemer<ICborType>(RedeemerTag.Spend, 0, payload, ExUnits.Create(0, 0)), 0UL]));
        _ = Assert.IsAssignableFrom<CborDecodeException>(refused.InnerException);
        IDictionary redeemers = Assert.IsAssignableFrom<IDictionary>(contextType.GetProperty("Redeemers")!.GetValue(context));
        Assert.Empty(redeemers);
    }

}

/// <summary>A preserved encoded payload that cannot be decoded as Plutus data.</summary>
/// <param name="Raw">The original bytes to serialize, without invoking a writer.</param>
public sealed record NonPlutusPayload(ReadOnlyMemory<byte> Raw) : ICborType
{
    /// <inheritdoc />
    public ulong ConstrIndex => 0;

    /// <inheritdoc />
    public bool IsIndefinite => false;
}
