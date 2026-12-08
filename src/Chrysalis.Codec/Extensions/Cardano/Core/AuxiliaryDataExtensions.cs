using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using CMetadata = Chrysalis.Codec.Types.Cardano.Core.Metadata;
using CAuxiliaryData = Chrysalis.Codec.Types.Cardano.Core.AuxiliaryData;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using SAIB.Cbor.Serialization;

namespace Chrysalis.Codec.Extensions.Cardano.Core;

/// <summary>
/// Extension methods for <see cref="CAuxiliaryData"/> to access metadata and scripts.
/// </summary>
public static class AuxiliaryDataExtensions
{
    private const int PlutusV4ScriptsKey = 5;

    /// <summary>
    /// Gets the metadata from the auxiliary data, if present.
    /// </summary>
    /// <param name="self">The auxiliary data instance.</param>
    /// <returns>The metadata, or null if not present.</returns>
    public static CMetadata? Metadata(this CAuxiliaryData self) => self switch
    {
        PostAlonzoAuxiliaryDataMap postAlonzoAuxiliaryDataMap => postAlonzoAuxiliaryDataMap.TransactionMetadata,
        CMetadata metadata => metadata,
        ShellyMaAuxiliaryData shellyMaAuxiliaryData => shellyMaAuxiliaryData.TransactionMetadata,
        null => throw CborUnionWire.Uninitialized(nameof(AuxiliaryData))
    };

    /// <summary>
    /// Gets the native script set from the auxiliary data, if present.
    /// </summary>
    /// <param name="self">The auxiliary data instance.</param>
    /// <returns>The native scripts, or null if not present.</returns>
    public static IEnumerable<NativeScript>? NativeScriptSet(this CAuxiliaryData self) => self switch
    {
        PostAlonzoAuxiliaryDataMap postAlonzoAuxiliaryDataMap => postAlonzoAuxiliaryDataMap.NativeScripts,
        ShellyMaAuxiliaryData shellyMaAuxiliaryData => shellyMaAuxiliaryData.AuxiliaryScripts,
        _ => null
    };

    /// <summary>
    /// Gets the Plutus V1 script set from the auxiliary data, if present.
    /// </summary>
    /// <param name="self">The auxiliary data instance.</param>
    /// <returns>The Plutus V1 scripts, or null if not present.</returns>
    public static IEnumerable<ReadOnlyMemory<byte>>? PlutusV1ScriptSet(this CAuxiliaryData self) => self switch
    {
        PostAlonzoAuxiliaryDataMap postAlonzoAuxiliaryDataMap => postAlonzoAuxiliaryDataMap.PlutusV1Scripts,
        _ => null
    };

    /// <summary>
    /// Gets the Plutus V2 script set from the auxiliary data, if present.
    /// </summary>
    /// <param name="self">The auxiliary data instance.</param>
    /// <returns>The Plutus V2 scripts, or null if not present.</returns>
    public static IEnumerable<ReadOnlyMemory<byte>>? PlutusV2ScriptSet(this CAuxiliaryData self) => self switch
    {
        PostAlonzoAuxiliaryDataMap postAlonzoAuxiliaryDataMap => postAlonzoAuxiliaryDataMap.PlutusV2Scripts,
        _ => null
    };

    /// <summary>
    /// Gets the Plutus V3 script set from the auxiliary data, if present.
    /// </summary>
    /// <param name="self">The auxiliary data instance.</param>
    /// <returns>The Plutus V3 scripts, or null if not present.</returns>
    public static IEnumerable<ReadOnlyMemory<byte>>? PlutusV3ScriptSet(this CAuxiliaryData self) => self switch
    {
        PostAlonzoAuxiliaryDataMap postAlonzoAuxiliaryDataMap => postAlonzoAuxiliaryDataMap.PlutusV3Scripts,
        _ => null
    };

    /// <summary>
    /// Gets the Plutus V4 script set from the auxiliary data, if present. Experimental until node 12.0.
    /// </summary>
    /// <remarks>
    /// Key 5 has no member of its own, since a member would make every auxiliary data map 16 bytes larger. The scripts stay in the map's raw bytes, which re-encode as read,
    /// and each call scans the map for the key and reads the list, so it allocates on every access: keep the result.
    /// </remarks>
    /// <param name="self">The auxiliary data instance.</param>
    /// <returns>The Plutus V4 scripts (key 5), or null if not present.</returns>
    public static IEnumerable<ReadOnlyMemory<byte>>? PlutusV4ScriptSet(this CAuxiliaryData self) => self switch
    {
        PostAlonzoAuxiliaryDataMap postAlonzoAuxiliaryDataMap => ScanForPlutusV4Scripts(postAlonzoAuxiliaryDataMap.Raw),
        _ => null
    };

    // The raw bytes are tag 259 and the map (nothing for a default value). The cursor reads each key and skips each value; the list is read only for key 5.
    private static CborList<ReadOnlyMemory<byte>>? ScanForPlutusV4Scripts(ReadOnlyMemory<byte> raw)
    {
        if (raw.IsEmpty)
        {
            return null;
        }
        CborReader reader = new(raw.Span);
        _ = reader.TryReadSemanticTag(out _);
        ReadOnlyMemory<byte> map = raw[(raw.Length - reader.Buffer.Length)..];
        CborMapCursor cursor = CborMapCursor.Open(map);
        while (cursor.HasNext)
        {
            int key = cursor.ReadItem<int>(out _);
            int start = cursor.SkipValue();
            if (key == PlutusV4ScriptsKey)
            {
                return map.Span[start] is 0xF6 or 0xF7 ? null : CborList<ReadOnlyMemory<byte>>.Read(map[start..cursor.Offset]);
            }
        }
        return null;
    }
}
