namespace Chrysalis.Codec.Serialization;

public interface ICborType
{
    ReadOnlyMemory<byte> Raw { get; }
    /// <summary>The constructor index; 0 for a type that is no constructor: test the type (is PlutusConstr), not the index.</summary>
    ulong ConstrIndex { get; }
    bool IsIndefinite { get; }
}
