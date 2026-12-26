using Chrysalis.Plutus.Cek;
using Chrysalis.Plutus.Types;
using static Chrysalis.Plutus.Types.DefaultFunction;
using DefaultFunction = Chrysalis.Plutus.Types.DefaultFunction;

namespace Chrysalis.Plutus.VM.EvalTx;

internal static class Availability
{
    internal const int VanRossem = 11;
    internal const int Dijkstra = 12;

    // PlutusLedgerApi/Common/Versions.hs. AvailabilityTests compares every tag with both pinned releases.
    private static readonly (int Language, int ProtocolVersion, DefaultFunction First, DefaultFunction Last)[] Introductions =
    [
        (1, 5, AddInteger, MkNilPairData),
        (1, VanRossem, SerialiseData, ScaleValue),
        (1, Dijkstra, MultiIndexArray, DropPolicies),
        (2, 7, AddInteger, SerialiseData),
        (2, 8, VerifyEcdsaSecp256k1Signature, VerifySchnorrSecp256k1Signature),
        (2, 10, IntegerToByteString, ByteStringToInteger),
        (2, VanRossem, Bls12_381_G1_Add, Blake2b_224),
        (2, VanRossem, AndByteString, ScaleValue),
        (2, Dijkstra, MultiIndexArray, DropPolicies),
        (3, 9, AddInteger, ByteStringToInteger),
        (3, 10, AndByteString, Ripemd_160),
        (3, VanRossem, ExpModInteger, ScaleValue),
        (3, Dijkstra, MultiIndexArray, DropPolicies),
        (4, Dijkstra, AddInteger, DropPolicies)
    ];

    internal static void Check(int plutusVersion, int protocolVersion)
    {
        if (plutusVersion is < 1 or > 4)
        {
            throw new ArgumentOutOfRangeException(nameof(plutusVersion), plutusVersion, "Supported Plutus languages are V1, V2, V3 and V4.");
        }
        ArgumentOutOfRangeException.ThrowIfNegative(protocolVersion);
        if (protocolVersion > Dijkstra)
        {
            throw new NotSupportedException($"Protocol version {protocolVersion} is not supported; the evaluator supports up to {Dijkstra}.");
        }
        int introduced = plutusVersion switch { 1 => 5, 2 => 7, 3 => 9, _ => Dijkstra };
        if (protocolVersion < introduced)
        {
            throw new InvalidOperationException($"Plutus V{plutusVersion} is not available before protocol version {introduced}.");
        }
    }

    internal static UInt128 Builtins(int language, int pv)
    {
        UInt128 mask = 0;
        foreach ((int lang, int introduced, DefaultFunction first, DefaultFunction last) in Introductions)
        {
            if (language == lang && pv >= introduced)
            {
                for (int tag = (int)first; tag <= (int)last; tag++)
                {
                    mask |= UInt128.One << tag;
                }
            }
        }
        return mask;
    }

    internal static bool HasProgramVersion(int language, int pv, ProgramVersion version) =>
        version == new ProgramVersion(1, 0, 0) || ((language == 3 || pv >= VanRossem) && version == new ProgramVersion(1, 1, 0))
        || (pv >= Dijkstra && version == new ProgramVersion(1, 2, 0));

    internal static Variant VariantFor(int language, int pv) => language >= 3
        ? (pv < VanRossem ? Variant.C : pv < Dijkstra ? Variant.E : Variant.G)
        : pv < 9 ? Variant.A : pv < VanRossem ? Variant.B : pv < Dijkstra ? Variant.D : Variant.F;

    // PlutusLedgerApi/Common/Eval.hs:147-151 at 1.73.0.0 (defaultCaserBuiltinFor).
    internal static Caser CaserFor(int pv, ProgramVersion version) => pv < VanRossem ? Caser.Unavailable
        : pv < Dijkstra || version.Major < 1 || (version.Major == 1 && version.Minor < 2) ? Caser.NoData : Caser.Full;

    // Versions.hs at 1.71.0.0, maxBoundsByPV: from vanRossem (PV 11). 1.73.0.0 applies the limits at every version; no script submitted on chain exceeds them.
    internal static bool DecodeLimits(int pv) => pv >= VanRossem;
}
