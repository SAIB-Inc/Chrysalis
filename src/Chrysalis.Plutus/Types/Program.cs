// Contains code adapted from Blaze (Apache-2.0); changed for Chrysalis. See THIRD-PARTY-NOTICES.md.
namespace Chrysalis.Plutus.Types;

/// <summary>
/// A UPLC program: a version triple plus a term body.
/// Version is typically 1.1.0 for modern Plutus scripts.
/// </summary>
public sealed record Program<TBinder>(ProgramVersion Version, Term<TBinder> Term);

/// <summary>
/// Plutus Core version number (major.minor.patch).
/// </summary>
public readonly record struct ProgramVersion(int Major, int Minor, int Patch)
{
    internal bool SupportsConstrAndCase => Major > 1 || (Major == 1 && Minor >= 1);

    public override string ToString() => $"{Major}.{Minor}.{Patch}";
}
