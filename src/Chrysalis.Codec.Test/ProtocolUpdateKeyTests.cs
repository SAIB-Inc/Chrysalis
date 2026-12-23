using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;

namespace Chrysalis.Codec.Test;

public sealed class ProtocolUpdateKeyTests
{
    // SYNTHETIC: hand-assembled, not ledger-encoded, after the Shelley schema (protocol_param_update, keys 12 to 15): key 12 the unit interval 1/4,
    // key 13 a nonce holding the hash 11..11, key 14 the protocol version 9.0 and key 15 the minimum UTxO value 1,000,000.
    private static readonly byte[] Wire = Convert.FromHexString("A40CD81E8201040D82015820" + new string('1', 64) + "0E8209000F1A000F4240");

    [Fact]
    public void KeysTwelveThirteenAndFifteenAreReadAsMembers()
    {
        BabbageProtocolParamUpdate update = BabbageProtocolParamUpdate.Read(Wire);
        Assert.Equal(1UL, update.DecentralisationParam?.Numerator);
        Assert.Equal(4UL, update.DecentralisationParam?.Denominator);
        NonceWithHash entropy = update.ExtraEntropy is NonceWithHash present ? present : throw new InvalidOperationException("Expected a nonce with a hash.");
        Assert.Equal(Convert.FromHexString(new string('1', 64)), entropy.Hash.ToArray());
        Assert.Equal(9UL, update.ProtocolVersion?.Major);
        Assert.Equal(1_000_000UL, update.MinUtxoValue);
        Assert.Equal(Wire, update.Raw.ToArray());
    }

    [Fact]
    public void TheMembersWriteTheKeysTheyWereReadFrom()
    {
        BabbageProtocolParamUpdate update = BabbageProtocolParamUpdate.Read(Wire);
        BabbageProtocolParamUpdate rebuilt = BabbageProtocolParamUpdate.Create(decentralisationParam: update.DecentralisationParam,
            extraEntropy: update.ExtraEntropy, protocolVersion: update.ProtocolVersion, minUtxoValue: update.MinUtxoValue);
        Assert.Equal(Wire, rebuilt.Raw.ToArray());
    }

    [Fact]
    public void AFreshUpdateWritesKeysTwelveThirteenAndFifteenInKeyOrder()
    {
        BabbageProtocolParamUpdate fresh = BabbageProtocolParamUpdate.Create(decentralisationParam: new CborRationalNumber(1, 4),
            extraEntropy: new Nonce(NonceWithoutHash.Create()), minUtxoValue: 1_000_000);
        Assert.Equal(Convert.FromHexString("A30CD81E8201040D81000F1A000F4240"), fresh.Raw.ToArray());
    }
}
