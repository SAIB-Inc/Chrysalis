using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Header;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Tx.Builders;
using Xunit;

namespace Chrysalis.Tx.Test;

public class TransactionValidatorTests
{
    private static TransactionBuilder CreateBuilder() => new();

    [Fact]
    public void DetectsDuplicateInputs()
    {
        TransactionBuilder builder = CreateBuilder();
        builder.AddInput(TxId.Parse("AABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDD"), 0);
        // AddInput and SetInputs refuse a repeat; AppendInput, which a template uses, does not.
        builder.AppendInput(builder.Inputs[0]);

        List<string> issues = TransactionValidator.Validate(builder);
        Assert.Contains(issues, i => i.Contains("Duplicate input", StringComparison.Ordinal));
    }

    [Fact]
    public void NoDuplicatesWhenInputsDiffer()
    {
        TransactionBuilder builder = CreateBuilder();
        builder.AddInput(TxId.Parse("AABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDD"), 0);
        builder.AddInput(TxId.Parse("AABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDD"), 1);

        List<string> issues = TransactionValidator.Validate(builder);
        Assert.DoesNotContain(issues, i => i.Contains("Duplicate input", StringComparison.Ordinal));
    }

    [Fact]
    public void DetectsFeeNotSet()
    {
        TransactionBuilder builder = CreateBuilder();
        List<string> issues = TransactionValidator.Validate(builder);
        Assert.Contains(issues, i => i.Contains("Fee is not set", StringComparison.Ordinal));
    }

    [Fact]
    public void NoFeeIssueWhenFeeIsSet()
    {
        TransactionBuilder builder = CreateBuilder();
        builder.SetFee(200_000);
        List<string> issues = TransactionValidator.Validate(builder);
        Assert.DoesNotContain(issues, i => i.Contains("Fee is not set", StringComparison.Ordinal));
    }

    private static readonly byte[] PayAddress = [0x60, .. new byte[28]];

    private static TransactionBuilder WithParameters(Func<ProtocolParams, ProtocolParams> change) => new() { ProtocolParams = change(ProtocolParams.Read(new byte[] { 0x80 })) };

    [Fact]
    public void ReportsAnEmptyInputSet() => Assert.Contains("Transaction has no inputs", TransactionValidator.Validate(CreateBuilder()));

    // The ledger refuses every overlap below protocol version 11 (cardano-ledger 95b369053f, Babbage/Rules/Utxo.hs:214-229).
    [Fact]
    public void ReportsAnInputThatIsAlsoReferenced()
    {
        string id = new('a', 64);
        TransactionBuilder builder = WithParameters(pp => pp with { ProtocolVersion = ProtocolVersion.Create(10, 0) });
        builder.AddInput(TxId.Parse(id), 0);
        builder.AddReferenceInput(TxId.Parse(id), 0);

        List<string> issues = TransactionValidator.Validate(builder);
        Assert.Contains(issues, i => i.Contains($"{id}#0 is also a reference input", StringComparison.Ordinal));
    }

    [Fact]
    public void ReportsAnAssetNameOver32Bytes()
    {
        string policy = new('1', 56), name = new('0', 66);
        TransactionBuilder builder = CreateBuilder();
        builder.AddMint(MintBuilder.Create().AddToken(PolicyId.Parse(policy), name, 1).Build());

        List<string> issues = TransactionValidator.Validate(builder);
        Assert.Contains($"Asset name {name} of policy {policy} is 33 bytes; the ledger allows 32.", issues);
    }

    // [coin, {policy: {name: quantity}}] is 82 01 a1 581c<28 bytes> a1 4100 01: 37 bytes.
    [Fact]
    public void ReportsAnOutputValueOverTheLimit()
    {
        OutputValue value = ((OutputValue)Lovelace.Create(1)).WithToken(new string('1', 56), "00", 1);
        Assert.Equal(37, CborSerializer.Serialize(value).Length);
        TransactionBuilder builder = WithParameters(pp => pp with { MaxValueSize = 36 });
        builder.AddOutput(new OutputBuilder(PayAddress, value));

        List<string> issues = TransactionValidator.Validate(builder);
        Assert.Contains("Output 0 carries a value of 37 bytes; the protocol allows 36.", issues);
    }
}
