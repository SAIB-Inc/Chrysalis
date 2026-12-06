using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using CProposalProcedure = Chrysalis.Codec.Types.Cardano.Core.Governance.ProposalProcedure;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using CCertificate = Chrysalis.Codec.Types.Cardano.Core.Certificates.Certificate;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Byron;
using Chrysalis.Codec.Extensions.Cardano.Core.Byron;
using Chrysalis.Codec.Serialization;
using Blake2Fast;

namespace Chrysalis.Codec.Extensions.Cardano.Core.Transaction;

/// <summary>
/// Extension methods for <see cref="TransactionBody"/> to access fields across eras.
/// </summary>
public static class TransactionBodyExtensions
{
    /// <summary>
    /// Gets the transaction inputs.
    /// </summary>
    /// <param name="self">The transaction body instance.</param>
    /// <returns>The transaction inputs.</returns>
    public static IEnumerable<TransactionInput> Inputs(this TransactionBody self) => self switch
    {
        ByronTx byron => byron.Inputs
            .Select(i => (ok: i.TryToTransactionInput(out TransactionInput input), input))
            .Where(x => x.ok)
            .Select(x => x.input),
        AlonzoTransactionBody alonzoTxBody => alonzoTxBody.Inputs,
        BabbageTransactionBody babbageTxBody => babbageTxBody.Inputs,
        ConwayTransactionBody conwayTxBody => conwayTxBody.Inputs,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionBody))
    };

    /// <summary>
    /// Gets the transaction outputs.
    /// </summary>
    /// <param name="self">The transaction body instance.</param>
    /// <returns>The transaction outputs.</returns>
    public static IEnumerable<TransactionOutput> Outputs(this TransactionBody self) => self switch
    {
        ByronTx byron => byron.Outputs.Select(static o => (TransactionOutput)o),
        AlonzoTransactionBody alonzoTxBody => alonzoTxBody.Outputs,
        BabbageTransactionBody babbageTxBody => babbageTxBody.Outputs,
        ConwayTransactionBody conwayTxBody => conwayTxBody.Outputs,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionBody))
    };

    /// <summary>
    /// Gets the transaction fee in lovelace.
    /// </summary>
    /// <param name="self">The transaction body instance.</param>
    /// <returns>The fee amount.</returns>
    public static ulong Fee(this TransactionBody self) => self switch
    {
        AlonzoTransactionBody alonzoTxBody => alonzoTxBody.Fee,
        BabbageTransactionBody babbageTxBody => babbageTxBody.Fee,
        ConwayTransactionBody conwayTxBody => conwayTxBody.Fee,
        ByronTx => 0,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionBody))
    };

    /// <summary>
    /// Gets the validity interval start slot, if set.
    /// </summary>
    /// <param name="self">The transaction body instance.</param>
    /// <returns>The start slot, or null.</returns>
    public static ulong? ValidFrom(this TransactionBody self) => self switch
    {
        AlonzoTransactionBody alonzoTxBody => alonzoTxBody.ValidityIntervalStart,
        BabbageTransactionBody babbageTxBody => babbageTxBody.ValidityIntervalStart,
        ConwayTransactionBody conwayTxBody => conwayTxBody.ValidityIntervalStart,
        ByronTx => null,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionBody))
    };

    /// <summary>
    /// Gets the time-to-live (expiry) slot, if set.
    /// </summary>
    /// <param name="self">The transaction body instance.</param>
    /// <returns>The TTL slot, or null.</returns>
    public static ulong? ValidTo(this TransactionBody self) => self switch
    {
        AlonzoTransactionBody alonzoTxBody => alonzoTxBody.TimeToLive,
        BabbageTransactionBody babbageTxBody => babbageTxBody.TimeToLive,
        ConwayTransactionBody conwayTxBody => conwayTxBody.TimeToLive,
        ByronTx => null,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionBody))
    };

    /// <summary>
    /// Gets the certificates from the transaction body, if any.
    /// </summary>
    /// <param name="self">The transaction body instance.</param>
    /// <returns>The certificates, or null.</returns>
    public static IEnumerable<CCertificate>? Certificates(this TransactionBody self) => self switch
    {
        AlonzoTransactionBody alonzoTxBody => alonzoTxBody.Certificates,
        BabbageTransactionBody babbageTxBody => babbageTxBody.Certificates,
        ConwayTransactionBody conwayTxBody => conwayTxBody.Certificates,
        ByronTx => null,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionBody))
    };

    /// <summary>
    /// Gets the withdrawals from the transaction body, if any.
    /// </summary>
    /// <param name="self">The transaction body instance.</param>
    /// <returns>The withdrawals dictionary, or null.</returns>
    public static Dictionary<RewardAccount, ulong>? Withdrawals(this TransactionBody self) => self switch
    {
        AlonzoTransactionBody alonzoTxBody => alonzoTxBody.Withdrawals?.Value.ToDictionary(),
        BabbageTransactionBody babbageTxBody => babbageTxBody.Withdrawals?.Value.ToDictionary(),
        ConwayTransactionBody conwayTxBody => conwayTxBody.Withdrawals?.Value.ToDictionary(),
        ByronTx => null,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionBody))
    };

    /// <summary>
    /// Gets the auxiliary data hash from the transaction body, if set.
    /// </summary>
    /// <param name="self">The transaction body instance.</param>
    /// <returns>The auxiliary data hash bytes, or null.</returns>
    public static ReadOnlyMemory<byte>? AuxiliaryDataHash(this TransactionBody self) => self switch
    {
        AlonzoTransactionBody alonzoTxBody => alonzoTxBody.AuxiliaryDataHash,
        BabbageTransactionBody babbageTxBody => babbageTxBody.AuxiliaryDataHash,
        ConwayTransactionBody conwayTxBody => conwayTxBody.AuxiliaryDataHash,
        ByronTx => null,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionBody))
    };

    /// <summary>
    /// Gets the mint field from the transaction body, if any.
    /// </summary>
    /// <param name="self">The transaction body instance.</param>
    /// <returns>The mint dictionary, or null.</returns>
    public static Dictionary<string, TokenBundleMint>? Mint(this TransactionBody self)
    {
        MultiAssetMint? raw = self switch
        {
            AlonzoTransactionBody alonzoTxBody => alonzoTxBody.Mint,
            BabbageTransactionBody babbageTxBody => babbageTxBody.Mint,
            ConwayTransactionBody conwayTxBody => conwayTxBody.Mint,
            ByronTx => null,
            null => throw CborUnionWire.Uninitialized(nameof(TransactionBody))
        };
        if (raw is not { } mint) { return null; }
        return mint.Value.ToHexKeyDictionary();
    }

    /// <summary>
    /// Gets the script data hash from the transaction body, if set.
    /// </summary>
    /// <param name="self">The transaction body instance.</param>
    /// <returns>The script data hash bytes, or null.</returns>
    public static ReadOnlyMemory<byte>? ScriptDataHash(this TransactionBody self) => self switch
    {
        AlonzoTransactionBody alonzoTxBody => alonzoTxBody.ScriptDataHash,
        BabbageTransactionBody babbageTxBody => babbageTxBody.ScriptDataHash,
        ConwayTransactionBody conwayTxBody => conwayTxBody.ScriptDataHash,
        ByronTx => null,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionBody))
    };

    /// <summary>
    /// Gets the collateral inputs from the transaction body, if any.
    /// </summary>
    /// <param name="self">The transaction body instance.</param>
    /// <returns>The collateral inputs, or null.</returns>
    public static IEnumerable<TransactionInput>? Collateral(this TransactionBody self) => self switch
    {
        AlonzoTransactionBody alonzoTxBody => alonzoTxBody.Collateral,
        BabbageTransactionBody babbageTxBody => babbageTxBody.Collateral,
        ConwayTransactionBody conwayTxBody => conwayTxBody.Collateral,
        ByronTx => null,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionBody))
    };

    /// <summary>
    /// Gets the required signers from the transaction body, if any.
    /// </summary>
    /// <param name="self">The transaction body instance.</param>
    /// <returns>The required signer key hashes, or null.</returns>
    public static IEnumerable<ReadOnlyMemory<byte>>? RequiredSigners(this TransactionBody self) => self switch
    {
        AlonzoTransactionBody alonzoTxBody => alonzoTxBody.RequiredSigners,
        BabbageTransactionBody babbageTxBody => babbageTxBody.RequiredSigners,
        ConwayTransactionBody conwayTxBody => conwayTxBody.RequiredSigners,
        ByronTx => null,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionBody))
    };

    /// <summary>
    /// Gets the network ID from the transaction body, if set.
    /// </summary>
    /// <param name="self">The transaction body instance.</param>
    /// <returns>The network ID, or null.</returns>
    public static int? NetworkId(this TransactionBody self) => self switch
    {
        AlonzoTransactionBody alonzoTxBody => alonzoTxBody.NetworkId,
        BabbageTransactionBody babbageTxBody => babbageTxBody.NetworkId,
        ConwayTransactionBody conwayTxBody => conwayTxBody.NetworkId,
        ByronTx => null,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionBody))
    };

    /// <summary>
    /// Gets the collateral return output from the transaction body, if set.
    /// </summary>
    /// <param name="self">The transaction body instance.</param>
    /// <returns>The collateral return output, or null.</returns>
    public static TransactionOutput? CollateralChange(this TransactionBody self) => self switch
    {
        BabbageTransactionBody babbageTxBody => babbageTxBody.CollateralReturn,
        ConwayTransactionBody conwayTxBody => conwayTxBody.CollateralReturn,
        AlonzoTransactionBody or ByronTx => null,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionBody))
    };

    /// <summary>
    /// Gets the total collateral amount from the transaction body, if set.
    /// </summary>
    /// <param name="self">The transaction body instance.</param>
    /// <returns>The total collateral in lovelace, or null.</returns>
    public static ulong? TotalCollateral(this TransactionBody self) => self switch
    {
        BabbageTransactionBody babbageTxBody => babbageTxBody.TotalCollateral,
        ConwayTransactionBody conwayTxBody => conwayTxBody.TotalCollateral,
        AlonzoTransactionBody or ByronTx => null,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionBody))
    };

    /// <summary>
    /// Gets the reference inputs from the transaction body, if any.
    /// </summary>
    /// <param name="self">The transaction body instance.</param>
    /// <returns>The reference inputs, or null.</returns>
    public static IEnumerable<TransactionInput>? ReferenceInputs(this TransactionBody self) => self switch
    {
        BabbageTransactionBody babbageTxBody => babbageTxBody.ReferenceInputs,
        ConwayTransactionBody conwayTxBody => conwayTxBody.ReferenceInputs,
        AlonzoTransactionBody or ByronTx => null,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionBody))
    };

    /// <summary>
    /// Gets the voting procedures from the transaction body, if any.
    /// </summary>
    /// <param name="self">The transaction body instance.</param>
    /// <returns>The voting procedures dictionary, or null.</returns>
    public static Dictionary<Voter, GovActionIdVotingProcedure>? VotingProcedures(this TransactionBody self) => self switch
    {
        ConwayTransactionBody conwayTxBody => conwayTxBody.VotingProcedures?.Value,
        BabbageTransactionBody or AlonzoTransactionBody or ByronTx => null,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionBody))
    };

    /// <summary>
    /// Gets the proposal procedures from the transaction body, if any.
    /// </summary>
    /// <param name="self">The transaction body instance.</param>
    /// <returns>The proposal procedures, or null.</returns>
    public static IEnumerable<CProposalProcedure>? ProposalProcedures(this TransactionBody self) => self switch
    {
        ConwayTransactionBody conwayTxBody => conwayTxBody.ProposalProcedures,
        BabbageTransactionBody or AlonzoTransactionBody or ByronTx => null,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionBody))
    };

    /// <summary>
    /// Gets the treasury value from the transaction body, if set.
    /// </summary>
    /// <param name="self">The transaction body instance.</param>
    /// <returns>The treasury value in lovelace, or null.</returns>
    public static ulong? TreasuryValue(this TransactionBody self) => self switch
    {
        ConwayTransactionBody conwayTxBody => conwayTxBody.TreasuryValue,
        BabbageTransactionBody or AlonzoTransactionBody or ByronTx => null,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionBody))
    };

    /// <summary>
    /// Gets the donation amount from the transaction body, if set.
    /// </summary>
    /// <param name="self">The transaction body instance.</param>
    /// <returns>The donation in lovelace, or null.</returns>
    public static ulong? Donation(this TransactionBody self) => self switch
    {
        ConwayTransactionBody conwayTxBody => conwayTxBody.Donation,
        BabbageTransactionBody or AlonzoTransactionBody or ByronTx => null,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionBody))
    };

    /// <summary>
    /// Computes the Blake2b-256 hash of the transaction body as a hex string.
    /// </summary>
    /// <param name="self">The transaction body instance.</param>
    /// <returns>The hex-encoded transaction hash.</returns>
    public static string Hash(this TransactionBody self)
    {
        ReadOnlySpan<byte> source = self.Raw.Length > 0 ? self.Raw.Span : CborSerializer.Serialize(self);
        Span<byte> hash = stackalloc byte[32];
        Blake2b.HashData(32, source, hash);
        return Convert.ToHexString(hash);
    }
}
