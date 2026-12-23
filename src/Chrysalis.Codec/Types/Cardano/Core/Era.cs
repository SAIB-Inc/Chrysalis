namespace Chrysalis.Codec.Types.Cardano.Core;

/// <summary>A ledger era, Byron 0 to Dijkstra 7: not the era number a block carries on the wire.</summary>
public enum Era
{
    Byron = 0,
    Shelley = 1,
    Allegra = 2,
    Mary = 3,
    Alonzo = 4,
    Babbage = 5,
    Conway = 6,
    Dijkstra = 7
}
