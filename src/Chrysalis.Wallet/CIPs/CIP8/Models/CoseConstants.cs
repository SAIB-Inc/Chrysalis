namespace Chrysalis.Wallet.CIPs.CIP8.Models;

/// <summary>
/// COSE algorithm identifiers
/// </summary>
public static class AlgorithmId
{
    /// <summary>
    /// Pure EdDSA - the algorithm used for Cardano addresses
    /// </summary>
    public const int EdDSA = -8;
}

/// <summary>
/// Signature contexts for SigStructure
/// </summary>
public static class SigContext
{
    /// <summary>
    /// Context for COSE_Sign1 messages with a single signer.
    /// </summary>
    public const string Signature1 = "Signature1";
}

/// <summary>
/// Common COSE header labels
/// </summary>
public static class HeaderLabels
{
    /// <summary>
    /// Algorithm identifier label (COSE standard).
    /// </summary>
    public const int Algorithm = 1;

    /// <summary>
    /// CIP-8 custom label for address binding.
    /// </summary>
    public const string Address = "address";

    /// <summary>
    /// CIP-8 custom label indicating whether payload is hashed.
    /// </summary>
    public const string Hashed = "hashed";
}
