using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types.Cardano.Core.Common;

namespace Chrysalis.Codec.Types.Plutus;

/// <summary>
/// A CIP-68 datum structure containing metadata, a version number, and extra data, always all three fields.
/// CIP-68 requires the extra data field even when there is none: then give <see cref="PlutusVoid"/>, the empty
/// constructor (<c>d87980</c>), as a <c>Cip68&lt;PlutusVoid&gt;</c>.
/// </summary>
/// <typeparam name="T">The type of the extra data field.</typeparam>
/// <param name="Metadata">The Plutus data containing the CIP-68 metadata fields.</param>
/// <param name="Version">The CIP-68 metadata version number.</param>
/// <param name="Extra">The extra data of type T; with none, a <c>PlutusVoid</c>.</param>
[CborSerializable]
[CborConstr(0)]
[CborIndefinite]
public partial record Cip68<T>(
    [CborOrder(0)] PlutusData Metadata,
    [CborOrder(1)] int Version,
    [CborOrder(2)] T Extra
) : CborRecord;
