using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Tx.Extensions;
using Xunit;

namespace Chrysalis.Tx.Test;

public sealed class AikenApplyParametersTests
{
    // Printed by aiken v1.0.29-alpha for "aiken blueprint apply 182a" on this validator:
    //
    // /// Passes when the redeemer reaches the threshold, which is the
    // /// validator's parameter and is applied after the build.
    // fn reaches(value: Int, limit: Int) -> Bool {
    //   value >= limit
    // }
    //
    // validator(threshold: Int) {
    //   fn spend(_datum: Data, redeemer: Int, _context: Data) -> Bool {
    //     reaches(redeemer, threshold)
    //   }
    // }
    private const string UnappliedCode = "581e010000322322232253330073371200a00429309b2b1bad001375a002ae69";
    private const string AppliedCode = "58250100003322322232253330073371200a00429309b2b1bad001375a002ae6930102182a0001";
    private const string HashBefore = "4e25bdd933cdfbe7712210bdfeb1ae6955780a420ed83ccafeb91f77";
    private const string HashAfter = "afcb45a6af58e5cca0be7e2f4e7d4d7d9748a196a3736c2c69792743";

    private static readonly Script Threshold = PlutusV2Script.Create(Convert.FromHexString(UnappliedCode));
    private static readonly PlutusData FortyTwo = CborSerializer.Deserialize<PlutusData>(Convert.FromHexString("182a"));

    [Fact]
    public void ApplyingFortyTwoToTheThresholdValidatorGivesTheProgramAikenPrinted()
    {
        Script applied = Threshold.ApplyParameters(FortyTwo);
        Assert.Equal(AppliedCode, Convert.ToHexStringLower(applied.Bytes().Span));
    }

    [Fact]
    public void TheThresholdValidatorHasTheHashesAikenPrintedBeforeAndAfterTheApplication()
    {
        Assert.Equal(HashBefore, Threshold.HashHex());
        Assert.Equal(HashAfter, Threshold.ApplyParameters(FortyTwo).HashHex());
    }
}
