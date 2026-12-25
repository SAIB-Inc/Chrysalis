namespace Chrysalis.Tx.Builders;

/// <summary>A ledger rule that a builder checks without chain state: from the protocol parameters, or (<see cref="WrongNetwork"/>) from the provider's network.</summary>
public enum TransactionRule
{
    /// <summary>No rule: what <see cref="TransactionRuleException.Rule"/> holds for an exception that a builder did not make. A builder never throws it.</summary>
    None = 0,

    /// <summary>An input is also a reference input: always at protocol version 9 and 10, from 11 only when a Plutus V3 or later script runs.</summary>
    InputAlsoReferenced,

    /// <summary>An asset name in the mint or in an output is over 32 bytes.</summary>
    AssetNameTooLong,

    /// <summary>An output's value, in the ledger's encoding, is larger than the protocol's maximum value size.</summary>
    OutputValueTooLarge,

    /// <summary>The signed transaction is larger than the protocol's maximum transaction size.</summary>
    TransactionTooLarge,

    /// <summary>A parameter-change proposal sets the stake pool target to 0, which the ledger refuses from protocol version 11.</summary>
    StakePoolTargetZero,

    /// <summary>A hard-fork proposal's minor protocol version does not fit in 32 bits.</summary>
    ProtocolVersionMinorTooLarge,

    /// <summary>A Plutus V3 or later script has bytes after its program, which the ledger refuses; a V1 or V2 script keeps them.</summary>
    ScriptTrailingBytes,

    /// <summary>
    /// The body's network id, an output (the collateral return included), a withdrawal account or the change address names a different network from the provider's:
    /// id 1 for Mainnet, 0 for Testnet, Preview and Preprod. When the provider's network is Unknown they must agree with the body's network id, or with each other when it has none.
    /// A Byron address names no network and is not checked.
    /// </summary>
    WrongNetwork,

    /// <summary>A text or bytes in the metadata is over 64 bytes, a text counted in UTF-8, in a list or a map too, its keys included.</summary>
    MetadatumTooLong,

    /// <summary>The redeemers' execution units together, in memory or in steps, are more than the protocol's maximum for one transaction.</summary>
    ExecutionUnitsTooLarge,

    /// <summary>An output, the collateral return included, or the change address is a stake address, which has no payment part: the ledger cannot read it as an output's address. A Byron address goes on.</summary>
    AddressWithoutPaymentPart,

    /// <summary>A certificate registers or deregisters a stake credential without stating the deposit, which the ledger refuses from protocol version 12, the Dijkstra era.</summary>
    CertificateWithoutDeposit,

    /// <summary>A script of the witness set is also the reference script of an output, the collateral return included, which the ledger refuses from protocol version 12.</summary>
    ScriptAlsoInOutput
}

/// <summary>
/// A transaction that the ledger would refuse for a reason the protocol parameters or the provider's network decide, found while it is built.
/// It is an <see cref="InvalidOperationException"/>, so a caller that catches that around the builders still catches it.
/// </summary>
public sealed class TransactionRuleException : InvalidOperationException
{
    /// <summary>Creates an exception without a message; <see cref="Rule"/> is <see cref="TransactionRule.None"/>.</summary>
    public TransactionRuleException() { }

    /// <summary>Creates an exception with a message; <see cref="Rule"/> is <see cref="TransactionRule.None"/>.</summary>
    /// <param name="message">What is refused, and why.</param>
    public TransactionRuleException(string message) : base(message) { }

    /// <summary>Creates an exception with a message and a cause; <see cref="Rule"/> is <see cref="TransactionRule.None"/>.</summary>
    /// <param name="message">What is refused, and why.</param>
    /// <param name="innerException">The cause.</param>
    public TransactionRuleException(string message, Exception innerException) : base(message, innerException) { }

    internal TransactionRuleException(TransactionRule rule, string message) : base(message) => Rule = rule;

    /// <summary>The rule the transaction breaks.</summary>
    public TransactionRule Rule { get; }
}
