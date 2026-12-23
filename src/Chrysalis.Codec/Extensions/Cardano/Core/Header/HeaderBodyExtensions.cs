using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Header;

namespace Chrysalis.Codec;

/// <summary>
/// Extension members for <see cref="BlockHeaderBody"/> to access header fields across eras.
/// </summary>
public static class HeaderBodyExtensions
{
    /// <summary>
    /// Header body accessors across eras.
    /// </summary>
    /// <param name="self">The block header body instance.</param>
    extension(BlockHeaderBody self)
    {
        /// <summary>
        /// Gets the block number from the header body.
        /// </summary>
        /// <value>The block number.</value>
        public ulong BlockNumber => self switch
        {
            AlonzoHeaderBody alonzoHeaderBody => alonzoHeaderBody.BlockNumber,
            BabbageHeaderBody babbageHeaderBody => babbageHeaderBody.BlockNumber,
            null => UnionRefusal.Default<ulong>(nameof(BlockHeaderBody))
        };

        /// <summary>
        /// Gets the slot number from the header body.
        /// </summary>
        /// <value>The slot number.</value>
        public ulong Slot => self switch
        {
            AlonzoHeaderBody alonzoHeaderBody => alonzoHeaderBody.Slot,
            BabbageHeaderBody babbageHeaderBody => babbageHeaderBody.Slot,
            null => UnionRefusal.Default<ulong>(nameof(BlockHeaderBody))
        };

        /// <summary>
        /// Gets the previous block hash from the header body.
        /// </summary>
        /// <value>The previous block hash.</value>
        public BlockHash? PrevHash => self switch
        {
            AlonzoHeaderBody alonzoHeaderBody => alonzoHeaderBody.PrevHash,
            BabbageHeaderBody babbageHeaderBody => babbageHeaderBody.PrevHash,
            null => UnionRefusal.Default<BlockHash?>(nameof(BlockHeaderBody))
        };

        /// <summary>
        /// Gets the issuer verification key from the header body.
        /// </summary>
        /// <value>The issuer verification key bytes.</value>
        public ReadOnlyMemory<byte> IssuerVkey => self switch
        {
            AlonzoHeaderBody alonzoHeaderBody => alonzoHeaderBody.IssuerVkey,
            BabbageHeaderBody babbageHeaderBody => babbageHeaderBody.IssuerVkey,
            null => UnionRefusal.Default<ReadOnlyMemory<byte>>(nameof(BlockHeaderBody))
        };

        /// <summary>
        /// Gets the VRF verification key from the header body.
        /// </summary>
        /// <value>The VRF verification key bytes.</value>
        public ReadOnlyMemory<byte> VrfVkey => self switch
        {
            AlonzoHeaderBody alonzoHeaderBody => alonzoHeaderBody.VrfVkey,
            BabbageHeaderBody babbageHeaderBody => babbageHeaderBody.VrfVkey,
            null => UnionRefusal.Default<ReadOnlyMemory<byte>>(nameof(BlockHeaderBody))
        };

        /// <summary>
        /// Gets the VRF result certificate from the header body. A Shelley-to-Alonzo header has none: it throws <see cref="NotSupportedException"/>.
        /// </summary>
        /// <value>The VRF certificate.</value>
        public VrfCert VrfResult => self switch
        {
            BabbageHeaderBody babbageHeaderBody => babbageHeaderBody.VrfResult,
            AlonzoHeaderBody => throw new NotSupportedException("A Shelley-to-Alonzo header body has no VrfResult."),
            null => UnionRefusal.Default<VrfCert>(nameof(BlockHeaderBody))
        };

        /// <summary>
        /// Gets the block body size from the header body.
        /// </summary>
        /// <value>The block body size in bytes.</value>
        public ulong BodySize => self switch
        {
            AlonzoHeaderBody alonzoHeaderBody => alonzoHeaderBody.BodySize,
            BabbageHeaderBody babbageHeaderBody => babbageHeaderBody.BodySize,
            null => UnionRefusal.Default<ulong>(nameof(BlockHeaderBody))
        };

        /// <summary>
        /// Gets the block body hash from the header body.
        /// </summary>
        /// <value>The block body hash.</value>
        public Hash32 BodyHash => self switch
        {
            AlonzoHeaderBody alonzoHeaderBody => alonzoHeaderBody.BodyHash,
            BabbageHeaderBody babbageHeaderBody => babbageHeaderBody.BodyHash,
            null => UnionRefusal.Default<Hash32>(nameof(BlockHeaderBody))
        };

        /// <summary>
        /// Gets the operational certificate sequence number from the header body.
        /// </summary>
        /// <value>The sequence number.</value>
        public ulong OperationalCertSequenceNumber => self switch
        {
            AlonzoHeaderBody alonzoHeaderBody => alonzoHeaderBody.OperationalCertSequenceNumber,
            BabbageHeaderBody babbageHeaderBody => babbageHeaderBody.OperationalCert.SequenceNumber,
            null => UnionRefusal.Default<ulong>(nameof(BlockHeaderBody))
        };

        /// <summary>
        /// Gets the operational certificate KES period from the header body.
        /// </summary>
        /// <value>The KES period.</value>
        public ulong OperationalCertKesPeriod => self switch
        {
            AlonzoHeaderBody alonzoHeaderBody => alonzoHeaderBody.OperationalCertKesPeriod,
            BabbageHeaderBody babbageHeaderBody => babbageHeaderBody.OperationalCert.KesPeriod,
            null => UnionRefusal.Default<ulong>(nameof(BlockHeaderBody))
        };

        /// <summary>
        /// Gets the operational certificate sigma (signature) from the header body.
        /// </summary>
        /// <value>The sigma bytes.</value>
        public ReadOnlyMemory<byte> OperationalCertSigma => self switch
        {
            AlonzoHeaderBody alonzoHeaderBody => alonzoHeaderBody.OperationalCertSigma,
            BabbageHeaderBody babbageHeaderBody => babbageHeaderBody.OperationalCert.Sigma,
            null => UnionRefusal.Default<ReadOnlyMemory<byte>>(nameof(BlockHeaderBody))
        };

        /// <summary>
        /// Gets the operational certificate from the header body.
        /// </summary>
        /// <value>The operational certificate.</value>
        public OperationalCert OperationalCert => self switch
        {
            BabbageHeaderBody babbageHeaderBody => babbageHeaderBody.OperationalCert,
            AlonzoHeaderBody a => OperationalCert.Create(a.OperationalCertHotVkey, a.OperationalCertSequenceNumber, a.OperationalCertKesPeriod, a.OperationalCertSigma),
            null => UnionRefusal.Default<OperationalCert>(nameof(BlockHeaderBody))
        };

        /// <summary>
        /// Gets the protocol version from the header body.
        /// </summary>
        /// <value>The protocol version.</value>
        public ProtocolVersion ProtocolVersion => self switch
        {
            BabbageHeaderBody babbageHeaderBody => babbageHeaderBody.ProtocolVersion,
            AlonzoHeaderBody a => ProtocolVersion.Create(a.ProtocolMajor, a.ProtocolMinor),
            null => UnionRefusal.Default<ProtocolVersion>(nameof(BlockHeaderBody))
        };
    }
}
