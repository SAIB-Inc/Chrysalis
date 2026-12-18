using Chrysalis.Tx.Models;
using Xunit;

namespace Chrysalis.Tx.Test;

public sealed class InputOutputMappingTests
{
    [Fact]
    public void GetInputRefusesAnIdItNeverReceived()
    {
        InputOutputMapping mapping = new();
        mapping.AddInput("anchor", 1);
        KeyNotFoundException error = Assert.Throws<KeyNotFoundException>(() => mapping.GetInput("ancor"));
        Assert.Contains("ancor", error.Message, StringComparison.Ordinal);
    }

    // An id that only has outputs, such as a template's "fee" id, still answers them.
    [Fact]
    public void AnAssociationOnlyIdStillAnswersItsOutputs()
    {
        InputOutputMapping mapping = new();
        mapping.AddOutput("fee", "out", 2);
        Assert.Equal(2UL, mapping.GetInput("fee").OutputIndexes["out"]);
    }

    // L1-T8 (D:4691): a reference input never added is refused by Id, as GetInput does, not answered with index 0.
    [Fact]
    public void GetReferenceInputRefusesAnIdItNeverReceived()
    {
        InputOutputMapping mapping = new();
        mapping.AddReferenceInput("oracle", 3);
        Assert.Equal(3UL, mapping.GetReferenceInput("oracle"));
        KeyNotFoundException error = Assert.Throws<KeyNotFoundException>(() => mapping.GetReferenceInput("orakle"));
        Assert.Contains("orakle", error.Message, StringComparison.Ordinal);
    }
}
