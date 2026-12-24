using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types.Plutus.Address;

/// <summary>
/// A Plutus address consisting of a payment credential and an optional stake credential.
/// </summary>
/// <param name="PaymentCredential">The payment credential identifying the owner.</param>
/// <param name="StakeCredential">The optional stake credential for delegation.</param>
[CborSerializable]
[CborConstr(0)]
[CborIndefinite]
public partial record PlutusAddress(
    [CborOrder(0)] PlutusCredential PaymentCredential,
    [CborOrder(1)] CborOption<Referenced<PlutusCredential>> StakeCredential
) : CborRecord;
