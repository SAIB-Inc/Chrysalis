using System.Diagnostics;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Serialization;
using Chrysalis.Plutus.VM.EvalTx;
using Chrysalis.Wallet.Utils;

namespace Chrysalis.Tx.Extensions;

/// <summary>
/// Extension methods for working with Cardano scripts.
/// </summary>
public static class ScriptExtensions
{
    /// <summary>
    /// Gets the version number of a script (0=MultiSig, 1=PlutusV1, 2=PlutusV2, 3=PlutusV3, 4=PlutusV4).
    /// </summary>
    /// <param name="script">The script to check.</param>
    /// <returns>The script version number.</returns>
    public static int Version(this Script script) => script switch
    {
        MultiSigScript => 0,
        PlutusV1Script => 1,
        PlutusV2Script => 2,
        PlutusV3Script => 3,
        PlutusV4Script => 4,
        null => throw CborUnionWire.Uninitialized(nameof(Script))
    };

    /// <summary>
    /// Computes the script hash (blake2b-224 of version-prefixed script bytes).
    /// </summary>
    /// <param name="script">The script to hash.</param>
    /// <returns>The script hash.</returns>
    public static ScriptHash Hash(this Script script) =>
        script is MultiSigScript multiSig ? multiSig.NativeScript.Hash() : new ScriptHash(HashPrefixed(script.Version(), script.Bytes().Span));

    /// <summary>
    /// Computes the script hash and returns it as a lowercase hex string.
    /// </summary>
    /// <param name="script">The script to hash.</param>
    /// <returns>The 56-character hex-encoded script hash.</returns>
    public static string HashHex(this Script script) =>
        script.Hash().ToString();

    /// <summary>
    /// Computes the hash of a native script (blake2b-224 of 0x00 || cbor-serialized script).
    /// </summary>
    /// <param name="script">The native script to hash.</param>
    /// <returns>The script hash.</returns>
    public static ScriptHash Hash(this NativeScript script) => new(HashPrefixed(0, CborSerializer.Serialize(script)));

    internal static byte[] HashPrefixed(int version, ReadOnlySpan<byte> scriptBytes)
    {
        byte[] prefixed = new byte[1 + scriptBytes.Length];
        prefixed[0] = (byte)version;
        scriptBytes.CopyTo(prefixed.AsSpan(1));
        return HashUtil.Blake2b224(prefixed);
    }

    /// <summary>
    /// Computes the native script hash and returns it as a lowercase hex string.
    /// </summary>
    /// <param name="script">The native script to hash.</param>
    /// <returns>The 56-character hex-encoded script hash.</returns>
    public static string HashHex(this NativeScript script) =>
        script.Hash().ToString();

    /// <summary>
    /// Gets the raw bytes of a Plutus script.
    /// </summary>
    /// <param name="script">The script to extract bytes from.</param>
    /// <returns>The script bytes.</returns>
    public static ReadOnlyMemory<byte> Bytes(this Script script) => script switch
    {
        PlutusV1Script plutusV1Script => plutusV1Script.ScriptBytes,
        PlutusV2Script plutusV2Script => plutusV2Script.ScriptBytes,
        PlutusV3Script plutusV3Script => plutusV3Script.ScriptBytes,
        PlutusV4Script plutusV4Script => plutusV4Script.ScriptBytes,
        MultiSigScript => throw new NotSupportedException($"Unsupported script type: {typeof(MultiSigScript)}"),
        null => throw CborUnionWire.Uninitialized(nameof(Script))
    };

    /// <summary>
    /// Applies a single parameter to a Plutus script.
    /// </summary>
    /// <typeparam name="T">The parameter CBOR type.</typeparam>
    /// <param name="self">The script to parameterize.</param>
    /// <param name="parameter">The parameter to apply.</param>
    /// <returns>A new script with the parameter applied.</returns>
    public static Script ApplyParameters<T>(this Script self, T parameter) where T : ICborType
    {
        ArgumentNullException.ThrowIfNull(parameter);

        if (self is MultiSigScript)
        {
            throw new NotSupportedException("MultiSig scripts do not support parameterization");
        }

        // ScriptBytes is CBOR-encoded (bytestring wrapping Flat program bytes).
        // Unwrap the CBOR bytestring to get raw Flat bytes for the applicator.
        byte[] cborWrapped = self.Bytes().ToArray();
        SAIB.Cbor.Serialization.CborReader reader = new(cborWrapped);
        byte[] flatBytes = reader.ReadByteStringToArray();

        byte[] parameterCbor = CborSerializer.Serialize(parameter);
        byte[] appliedFlat = ScriptApplicator.ApplyParameter(flatBytes, parameterCbor);

        // Re-wrap the applied Flat bytes in a CBOR bytestring for ScriptBytes storage.
        System.Buffers.ArrayBufferWriter<byte> buffer = new();
        SAIB.Cbor.Serialization.CborWriter writer = new(buffer);
        writer.WriteByteString(appliedFlat);
        byte[] appliedCbor = buffer.WrittenMemory.ToArray();

        return self switch
        {
            PlutusV1Script v1 => PlutusV1Script.Create(v1.Tag, appliedCbor),
            PlutusV2Script v2 => PlutusV2Script.Create(v2.Tag, appliedCbor),
            PlutusV3Script v3 => PlutusV3Script.Create(v3.Tag, appliedCbor),
            PlutusV4Script v4 => PlutusV4Script.Create(v4.Tag, appliedCbor),
            MultiSigScript => throw new UnreachableException(),
            null => throw CborUnionWire.Uninitialized(nameof(Script))
        };
    }

    /// <summary>
    /// Applies a list of parameters sequentially to a Plutus script.
    /// </summary>
    /// <typeparam name="T">The parameter CBOR type.</typeparam>
    /// <param name="self">The script to parameterize.</param>
    /// <param name="parameters">The parameters to apply in order.</param>
    /// <returns>A new script with all parameters applied.</returns>
    public static Script ApplyParameters<T>(this Script self, List<T> parameters) where T : ICborType
    {
        ArgumentNullException.ThrowIfNull(parameters);

        Script current = self;
        foreach (T parameter in parameters)
        {
            current = current.ApplyParameters(parameter);
        }
        return current;
    }
}
