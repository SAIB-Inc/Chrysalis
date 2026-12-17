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
}
