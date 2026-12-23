using Chrysalis.Plutus.Flat;
using Chrysalis.Plutus.Types;

namespace Chrysalis.Plutus.VM.EvalTx;

/// <summary>
/// Applies parameters to parameterized Plutus scripts.
/// Flat-decodes the script, wraps the program body in Apply(body, param), and re-encodes.
/// </summary>
public static class ScriptApplicator
{
    /// <summary>
    /// Applies a single CBOR-encoded PlutusData parameter to a Flat-encoded Plutus script.
    /// </summary>
    /// <param name="scriptBytes">The Flat-encoded script bytes.</param>
    /// <param name="parameterCbor">CBOR-encoded PlutusData parameter.</param>
    /// <returns>The Flat-encoded script with the parameter applied.</returns>
    /// <exception cref="InvalidOperationException">The script's Flat bytes are malformed, or the parameter is not one PlutusData item with nothing after it.</exception>
    public static byte[] ApplyParameter(byte[] scriptBytes, byte[] parameterCbor)
    {
        ArgumentNullException.ThrowIfNull(scriptBytes);
        ArgumentNullException.ThrowIfNull(parameterCbor);

        return ApplyParameters(scriptBytes, [parameterCbor]);
    }

    /// <summary>
    /// Applies multiple CBOR-encoded PlutusData parameters to a Flat-encoded Plutus script sequentially.
    /// </summary>
    /// <param name="scriptBytes">The Flat-encoded script bytes.</param>
    /// <param name="parametersCbor">CBOR-encoded PlutusData parameters to apply in order.</param>
    /// <returns>The Flat-encoded script with all parameters applied.</returns>
    /// <exception cref="InvalidOperationException">A parameter is given and the script's Flat bytes are malformed, or a parameter is not one PlutusData item with nothing after it.</exception>
    public static byte[] ApplyParameters(byte[] scriptBytes, IReadOnlyList<byte[]> parametersCbor)
    {
        ArgumentNullException.ThrowIfNull(scriptBytes);
        ArgumentNullException.ThrowIfNull(parametersCbor);

        if (parametersCbor.Count == 0)
        {
            return scriptBytes;
        }

        Program<DeBruijn> program = FlatDecoder.DecodeProgram(scriptBytes);
        Term<DeBruijn> applied = program.Term;
        foreach (byte[] parameterCbor in parametersCbor)
        {
            ArgumentNullException.ThrowIfNull(parameterCbor);

            UplcData vmData = UplcData.FromCbor(parameterCbor);
            applied = new ApplyTerm<DeBruijn>(
                applied,
                new ConstTerm<DeBruijn>(new DataConstant(vmData)));
        }
        return FlatEncoder.EncodeProgram(new Program<DeBruijn>(program.Version, applied));
    }
}
