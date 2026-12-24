namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    // A constructor, field or tuple item title with punctuation becomes a C# identifier, as a definition title does: "Low.v2" is Lowv2 and "amount!" is Amount.
    [Fact]
    public void BlueprintTitlesWithPunctuationAreSanitized()
    {
        const string blueprint = /*lang=json,strict*/ """
            {
              "preamble": { "title": "titles", "description": "Hand-made test data, not compiler output: titles that are not identifiers" },
              "definitions": {
                "Int": { "dataType": "integer" },
                "Pair": { "title": "Pair", "dataType": "list", "items": [{ "title": "first.one", "$ref": "#/definitions/Int" }, { "title": "second?", "$ref": "#/definitions/Int" }] },
                "Move": { "title": "Move", "anyOf": [
                  { "title": "Low.v2", "dataType": "constructor", "index": 0, "fields": [{ "title": "amount!", "$ref": "#/definitions/Int" }] },
                  { "title": "High", "dataType": "constructor", "index": 1, "fields": [{ "title": "amount", "$ref": "#/definitions/Int" }] }
                ] }
              }
            }
            """;
        const string consumer = """
            global using System;
            using Chrysalis.Codec.Types.Cardano.Core.Common;

            namespace Titles.Blueprint;
            public static class Probe
            {
                public static string[] RoundTrip()
                {
                    Lowv2 low = Lowv2.Create(PlutusInt.Create(5));
                    return [Convert.ToHexString(Lowv2.Create(low.Amount).Raw.Span)];
                }
            }
            """;

        // Hand-made expected bytes, not Aiken output: constructor 0 is the tag 121 (D879) over its one field in an indefinite list.
        string[] expected = ["D8799F05FF"];
        Assert.Equal(expected, RunBlueprintProbe("titles.json", blueprint, consumer, "Titles.Blueprint.Probe"));
    }
}
