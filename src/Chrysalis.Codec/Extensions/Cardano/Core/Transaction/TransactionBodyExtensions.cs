using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Byron;
using Chrysalis.Codec.Serialization;
using Blake2Fast;

namespace Chrysalis.Codec;

/// <summary>
/// Extension members for <see cref="TransactionBody"/> to access fields across eras.
/// </summary>
public static class TransactionBodyExtensions
{
    /// <summary>
    /// Transaction body accessors across eras.
    /// </summary>
    /// <param name="self">The transaction body instance.</param>
    extension(TransactionBody self)
    {
        /// <summary>
        /// Gets the transaction inputs.
        /// </summary>
        /// <value>The transaction inputs, read in place. A Byron input of a variant other than 0 is skipped.</value>
        public TransactionInputList Inputs => self switch
        {
            null => UnionRefusal.Default<TransactionInputList>(nameof(TransactionBody)),
            _ => new TransactionInputList(self)
        };

        /// <summary>
        /// Gets the transaction outputs.
        /// </summary>
        /// <value>The transaction outputs, read in place.</value>
        public TransactionOutputList Outputs => self switch
        {
            null => UnionRefusal.Default<TransactionOutputList>(nameof(TransactionBody)),
            _ => new TransactionOutputList(self)
        };

        /// <summary>
        /// Gets the transaction fee in lovelace. A Byron transaction has no fee field: it gives 0, not its implicit fee (inputs less outputs).
        /// </summary>
        /// <value>The fee amount.</value>
        public ulong Fee => self switch
        {
            AlonzoTransactionBody alonzoTxBody => alonzoTxBody.Fee,
            BabbageTransactionBody babbageTxBody => babbageTxBody.Fee,
            ConwayTransactionBody conwayTxBody => conwayTxBody.Fee,
            DijkstraTransactionBody dijkstraTxBody => dijkstraTxBody.Fee,
            ByronTx => 0,
            null => UnionRefusal.Default<ulong>(nameof(TransactionBody))
        };

        /// <summary>
        /// Gets the validity interval start slot, if set.
        /// </summary>
        /// <value>The start slot, or null.</value>
        public ulong? ValidFrom => self switch
        {
            AlonzoTransactionBody alonzoTxBody => alonzoTxBody.ValidityIntervalStart,
            BabbageTransactionBody babbageTxBody => babbageTxBody.ValidityIntervalStart,
            ConwayTransactionBody conwayTxBody => conwayTxBody.ValidityIntervalStart,
            DijkstraTransactionBody dijkstraTxBody => dijkstraTxBody.ValidityIntervalStart,
            ByronTx => null,
            null => UnionRefusal.Default<ulong?>(nameof(TransactionBody))
        };

        /// <summary>
        /// Gets the time-to-live (expiry) slot, if set.
        /// </summary>
        /// <value>The TTL slot, or null.</value>
        public ulong? ValidTo => self switch
        {
            AlonzoTransactionBody alonzoTxBody => alonzoTxBody.TimeToLive,
            BabbageTransactionBody babbageTxBody => babbageTxBody.TimeToLive,
            ConwayTransactionBody conwayTxBody => conwayTxBody.TimeToLive,
            DijkstraTransactionBody dijkstraTxBody => dijkstraTxBody.TimeToLive,
            ByronTx => null,
            null => UnionRefusal.Default<ulong?>(nameof(TransactionBody))
        };

        /// <summary>
        /// Gets the certificates from the transaction body, if any.
        /// </summary>
        /// <value>The certificates, or null.</value>
        public CborList<Certificate>? Certificates => self switch
        {
            AlonzoTransactionBody alonzoTxBody => alonzoTxBody.Certificates,
            BabbageTransactionBody babbageTxBody => babbageTxBody.Certificates,
            ConwayTransactionBody conwayTxBody => conwayTxBody.Certificates,
            DijkstraTransactionBody dijkstraTxBody => dijkstraTxBody.Certificates,
            ByronTx => null,
            null => UnionRefusal.Default<CborList<Certificate>?>(nameof(TransactionBody))
        };

        /// <summary>
        /// Gets the auxiliary data hash from the transaction body, if set.
        /// </summary>
        /// <value>The auxiliary data hash, or null.</value>
        public Hash32? AuxiliaryDataHash => self switch
        {
            AlonzoTransactionBody alonzoTxBody => alonzoTxBody.AuxiliaryDataHash,
            BabbageTransactionBody babbageTxBody => babbageTxBody.AuxiliaryDataHash,
            ConwayTransactionBody conwayTxBody => conwayTxBody.AuxiliaryDataHash,
            DijkstraTransactionBody dijkstraTxBody => dijkstraTxBody.AuxiliaryDataHash,
            ByronTx => null,
            null => UnionRefusal.Default<Hash32?>(nameof(TransactionBody))
        };

        /// <summary>
        /// Gets the script data hash from the transaction body, if set.
        /// </summary>
        /// <value>The script data hash, or null.</value>
        public Hash32? ScriptDataHash => self switch
        {
            AlonzoTransactionBody alonzoTxBody => alonzoTxBody.ScriptDataHash,
            BabbageTransactionBody babbageTxBody => babbageTxBody.ScriptDataHash,
            ConwayTransactionBody conwayTxBody => conwayTxBody.ScriptDataHash,
            DijkstraTransactionBody dijkstraTxBody => dijkstraTxBody.ScriptDataHash,
            ByronTx => null,
            null => UnionRefusal.Default<Hash32?>(nameof(TransactionBody))
        };

        /// <summary>
        /// Gets the collateral inputs from the transaction body, if any.
        /// </summary>
        /// <value>The collateral inputs, or null.</value>
        public CborList<TransactionInput>? Collateral => self switch
        {
            AlonzoTransactionBody alonzoTxBody => alonzoTxBody.Collateral,
            BabbageTransactionBody babbageTxBody => babbageTxBody.Collateral,
            ConwayTransactionBody conwayTxBody => conwayTxBody.Collateral,
            DijkstraTransactionBody dijkstraTxBody => dijkstraTxBody.Collateral,
            ByronTx => null,
            null => UnionRefusal.Default<CborList<TransactionInput>?>(nameof(TransactionBody))
        };

        /// <summary>
        /// Gets the required signers from the transaction body, if any.
        /// </summary>
        /// <value>The required signer key hashes, or null; null for a Dijkstra body: use <c>Guards</c>.</value>
        public CborList<KeyHash>? RequiredSigners => self switch
        {
            AlonzoTransactionBody alonzoTxBody => alonzoTxBody.RequiredSigners,
            BabbageTransactionBody babbageTxBody => babbageTxBody.RequiredSigners,
            ConwayTransactionBody conwayTxBody => conwayTxBody.RequiredSigners,
            DijkstraTransactionBody => null,
            ByronTx => null,
            null => UnionRefusal.Default<CborList<KeyHash>?>(nameof(TransactionBody))
        };

        /// <summary>
        /// Gets the network ID from the transaction body, if set.
        /// </summary>
        /// <value>The network ID, or null.</value>
        public int? NetworkId => self switch
        {
            AlonzoTransactionBody alonzoTxBody => alonzoTxBody.NetworkId,
            BabbageTransactionBody babbageTxBody => babbageTxBody.NetworkId,
            ConwayTransactionBody conwayTxBody => conwayTxBody.NetworkId,
            DijkstraTransactionBody dijkstraTxBody => dijkstraTxBody.NetworkId,
            ByronTx => null,
            null => UnionRefusal.Default<int?>(nameof(TransactionBody))
        };

        /// <summary>
        /// Gets the collateral return output from the transaction body, if set.
        /// </summary>
        /// <value>The collateral return output, or null.</value>
        public TransactionOutput? CollateralChange => self switch
        {
            BabbageTransactionBody babbageTxBody => babbageTxBody.CollateralReturn,
            ConwayTransactionBody conwayTxBody => conwayTxBody.CollateralReturn,
            DijkstraTransactionBody dijkstraTxBody => dijkstraTxBody.CollateralReturn,
            AlonzoTransactionBody or ByronTx => null,
            null => UnionRefusal.Default<TransactionOutput?>(nameof(TransactionBody))
        };

        /// <summary>
        /// Gets the total collateral amount from the transaction body, if set.
        /// </summary>
        /// <value>The total collateral in lovelace, or null.</value>
        public ulong? TotalCollateral => self switch
        {
            BabbageTransactionBody babbageTxBody => babbageTxBody.TotalCollateral,
            ConwayTransactionBody conwayTxBody => conwayTxBody.TotalCollateral,
            DijkstraTransactionBody dijkstraTxBody => dijkstraTxBody.TotalCollateral,
            AlonzoTransactionBody or ByronTx => null,
            null => UnionRefusal.Default<ulong?>(nameof(TransactionBody))
        };

        /// <summary>
        /// Gets the reference inputs from the transaction body, if any.
        /// </summary>
        /// <value>The reference inputs, or null.</value>
        public CborList<TransactionInput>? ReferenceInputs => self switch
        {
            BabbageTransactionBody babbageTxBody => babbageTxBody.ReferenceInputs,
            ConwayTransactionBody conwayTxBody => conwayTxBody.ReferenceInputs,
            DijkstraTransactionBody dijkstraTxBody => dijkstraTxBody.ReferenceInputs,
            AlonzoTransactionBody or ByronTx => null,
            null => UnionRefusal.Default<CborList<TransactionInput>?>(nameof(TransactionBody))
        };

        /// <summary>
        /// Gets the proposal procedures from the transaction body, if any.
        /// </summary>
        /// <value>The proposal procedures, or null.</value>
        public CborList<ProposalProcedure>? ProposalProcedures => self switch
        {
            ConwayTransactionBody conwayTxBody => conwayTxBody.ProposalProcedures,
            DijkstraTransactionBody dijkstraTxBody => dijkstraTxBody.ProposalProcedures,
            BabbageTransactionBody or AlonzoTransactionBody or ByronTx => null,
            null => UnionRefusal.Default<CborList<ProposalProcedure>?>(nameof(TransactionBody))
        };

        /// <summary>
        /// Gets the treasury value from the transaction body, if set.
        /// </summary>
        /// <value>The treasury value in lovelace, or null.</value>
        public ulong? TreasuryValue => self switch
        {
            ConwayTransactionBody conwayTxBody => conwayTxBody.TreasuryValue,
            DijkstraTransactionBody dijkstraTxBody => dijkstraTxBody.TreasuryValue,
            BabbageTransactionBody or AlonzoTransactionBody or ByronTx => null,
            null => UnionRefusal.Default<ulong?>(nameof(TransactionBody))
        };

        /// <summary>
        /// Gets the donation amount from the transaction body, if set.
        /// </summary>
        /// <value>The donation in lovelace, or null.</value>
        public ulong? Donation => self switch
        {
            ConwayTransactionBody conwayTxBody => conwayTxBody.Donation,
            DijkstraTransactionBody dijkstraTxBody => dijkstraTxBody.Donation,
            BabbageTransactionBody or AlonzoTransactionBody or ByronTx => null,
            null => UnionRefusal.Default<ulong?>(nameof(TransactionBody))
        };

        /// <summary>
        /// Gets the guards (key 14, the required signers' successor) of a Dijkstra body. Experimental until node 12.0.
        /// </summary>
        /// <value>The guards, or null (always null for the other eras).</value>
        public CborList<Guard>? Guards => self switch
        {
            DijkstraTransactionBody dijkstraTxBody => dijkstraTxBody.Guards,
            ConwayTransactionBody or BabbageTransactionBody or AlonzoTransactionBody or ByronTx => null,
            null => UnionRefusal.Default<CborList<Guard>?>(nameof(TransactionBody))
        };

        /// <summary>
        /// Gets the sub-transactions (key 23) of a Dijkstra body. Experimental until node 12.0.
        /// </summary>
        /// <value>The sub-transactions, or null (always null for the other eras).</value>
        public CborList<DijkstraSubTransaction>? SubTransactions => self switch
        {
            DijkstraTransactionBody dijkstraTxBody => dijkstraTxBody.SubTransactions,
            ConwayTransactionBody or BabbageTransactionBody or AlonzoTransactionBody or ByronTx => null,
            null => UnionRefusal.Default<CborList<DijkstraSubTransaction>?>(nameof(TransactionBody))
        };

        /// <summary>
        /// Gets the required top-level guards (key 24) of a Dijkstra body. Experimental until node 12.0.
        /// </summary>
        /// <value>The guards with their datums, or null (always null for the other eras). Each access builds a new dictionary (it allocates).</value>
        public Dictionary<Credential, RequiredGuardDatum>? RequiredTopLevelGuards => self switch
        {
            DijkstraTransactionBody dijkstraTxBody => dijkstraTxBody.RequiredTopLevelGuards,
            ConwayTransactionBody or BabbageTransactionBody or AlonzoTransactionBody or ByronTx => null,
            null => UnionRefusal.Default<Dictionary<Credential, RequiredGuardDatum>?>(nameof(TransactionBody))
        };

        /// <summary>
        /// Gets the direct deposits (key 25) of a Dijkstra body. Experimental until node 12.0.
        /// </summary>
        /// <value>The deposits by reward account, or null (always null for the other eras).</value>
        public CborMap<RewardAccount, ulong>? DirectDeposits => self switch
        {
            DijkstraTransactionBody dijkstraTxBody => dijkstraTxBody.DirectDeposits,
            ConwayTransactionBody or BabbageTransactionBody or AlonzoTransactionBody or ByronTx => null,
            null => UnionRefusal.Default<CborMap<RewardAccount, ulong>?>(nameof(TransactionBody))
        };

        /// <summary>
        /// Gets the account balance intervals (key 26) of a Dijkstra body. Experimental until node 12.0.
        /// </summary>
        /// <value>The intervals by reward account, or null (always null for the other eras).</value>
        public CborMap<RewardAccount, AccountBalanceInterval>? AccountBalanceIntervals => self switch
        {
            DijkstraTransactionBody dijkstraTxBody => dijkstraTxBody.AccountBalanceIntervals,
            ConwayTransactionBody or BabbageTransactionBody or AlonzoTransactionBody or ByronTx => null,
            null => UnionRefusal.Default<CborMap<RewardAccount, AccountBalanceInterval>?>(nameof(TransactionBody))
        };

        /// <summary>
        /// Gets the starting account balance intervals (key 27) of a Dijkstra body. Experimental until node 12.0.
        /// </summary>
        /// <value>The intervals by reward account, or null (always null for the other eras).</value>
        public CborMap<RewardAccount, AccountBalanceInterval>? StartingAccountBalanceIntervals => self switch
        {
            DijkstraTransactionBody dijkstraTxBody => dijkstraTxBody.StartingAccountBalanceIntervals,
            ConwayTransactionBody or BabbageTransactionBody or AlonzoTransactionBody or ByronTx => null,
            null => UnionRefusal.Default<CborMap<RewardAccount, AccountBalanceInterval>?>(nameof(TransactionBody))
        };

        /// <summary>
        /// Computes the Blake2b-256 hash of the transaction body. Its text (<c>ToString()</c>) is lower-case hex.
        /// </summary>
        /// <value>The transaction id.</value>
        public TxId Hash
        {
            get
            {
                ReadOnlySpan<byte> source = self.Raw.Length > 0 ? self.Raw.Span : CborSerializer.Serialize(self);
                Span<byte> hash = stackalloc byte[32];
                Blake2b.HashData(32, source, hash);
                return new TxId(hash);
            }
        }
    }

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
        DijkstraTransactionBody dijkstraTxBody => dijkstraTxBody.Withdrawals?.Value.ToDictionary(),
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
            DijkstraTransactionBody dijkstraTxBody => dijkstraTxBody.Mint,
            ByronTx => null,
            null => throw CborUnionWire.Uninitialized(nameof(TransactionBody))
        };
        if (raw is not { } mint) { return null; }
        return mint.Value.ToHexKeyDictionary();
    }

    /// <summary>
    /// Gets the voting procedures from the transaction body, if any.
    /// </summary>
    /// <param name="self">The transaction body instance.</param>
    /// <returns>The voting procedures dictionary, or null.</returns>
    public static Dictionary<Voter, GovActionIdVotingProcedure>? VotingProcedures(this TransactionBody self) => self switch
    {
        ConwayTransactionBody conwayTxBody => conwayTxBody.VotingProcedures?.Value,
        DijkstraTransactionBody dijkstraTxBody => dijkstraTxBody.VotingProcedures?.Value,
        BabbageTransactionBody or AlonzoTransactionBody or ByronTx => null,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionBody))
    };
}
