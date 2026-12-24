using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types.Plutus;

/// <summary>
/// An output reference in the form Plutus V1 and V2 scripts read: <c>Constr 0 [Constr 0 [id], index]</c>, with the transaction id inside a constructor of its own.
/// A Plutus V3 script reads <see cref="OutputReferenceV3"/> instead.
/// </summary>
/// <param name="TransactionId">The transaction identifier containing the referenced output.</param>
/// <param name="Index">The index of the output within the transaction.</param>
[CborSerializable]
[CborConstr(0)]
[CborIndefinite]
public partial record OutputReference(
    [CborOrder(0)] TransactionId TransactionId,
    [CborOrder(1)] ulong Index
) : CborRecord;

/// <summary>
/// A transaction identifier in the form Plutus V1 and V2 scripts read: the hash bytes inside a constructor, <c>Constr 0 [hash]</c>.
/// A Plutus V3 script reads the bare bytes, as <see cref="OutputReferenceV3"/> writes them.
/// </summary>
/// <param name="Hash">The transaction hash bytes.</param>
[CborSerializable]
[CborConstr(0)]
[CborIndefinite]
public partial record TransactionId(ReadOnlyMemory<byte> Hash) : CborRecord;

/// <summary>
/// An output reference in the form Plutus V3 scripts read: <c>Constr 0 [id, index]</c>, with the transaction id as bare bytes.
/// Plutus V1 and V2 scripts read <see cref="OutputReference"/>, which wraps the id in a constructor of its own.
/// </summary>
/// <param name="TransactionId">The bytes of the transaction identifier containing the referenced output.</param>
/// <param name="Index">The index of the output within the transaction.</param>
[CborSerializable]
[CborConstr(0)]
[CborIndefinite]
public partial record OutputReferenceV3(
    [CborOrder(0)] ReadOnlyMemory<byte> TransactionId,
    [CborOrder(1)] ulong Index
) : CborRecord;
