using System.Collections.Immutable;
using Chrysalis.Plutus.Types;
using Xunit;

namespace Chrysalis.Plutus.Test;

public sealed class DefaultArrayConstantTests
{
    [Fact]
    public void AConstantRefusesADefaultArrayWhereItTakesOne()
    {
        ImmutableArray<Constant> unsetItems = default;
        ImmutableArray<CurrencyEntry> unsetEntries = default;
        ImmutableArray<TokenEntry> unsetTokens = default;
        ListConstant list = new(ConstantType.PlutusInteger, [new IntegerConstant(1)]);
        ArrayConstant array = new(ConstantType.PlutusInteger, [new IntegerConstant(1)]);
        CurrencyEntry entry = new(new byte[] { 0xAA }, [new TokenEntry(new byte[] { 0xBB }, 1)]);
        LedgerValue value = new([entry]);

        Refused("Values", () => new ListConstant(ConstantType.PlutusInteger, unsetItems));
        Refused("Values", () => list with { Values = unsetItems });
        Refused("Values", () => new ArrayConstant(ConstantType.PlutusInteger, unsetItems));
        Refused("Values", () => array with { Values = unsetItems });
        Refused("Tokens", () => new CurrencyEntry(new byte[] { 0xAA }, unsetTokens));
        Refused("Tokens", () => entry with { Tokens = unsetTokens });
        Refused("Entries", () => new LedgerValue(unsetEntries));
        Refused("Entries", () => value with { Entries = unsetEntries });

        // An empty array is a list with no items, and stays allowed.
        Assert.True(new ListConstant(ConstantType.PlutusInteger, []).Values.IsEmpty);
        Assert.True(new ArrayConstant(ConstantType.PlutusInteger, []).Values.IsEmpty);
        Assert.True(new LedgerValue([]).Entries.IsEmpty);

        static void Refused(string parameter, Func<object> make)
        {
            ArgumentException refusal = Assert.Throws<ArgumentException>(make);
            Assert.Equal(parameter, refusal.ParamName);
        }
    }
}
