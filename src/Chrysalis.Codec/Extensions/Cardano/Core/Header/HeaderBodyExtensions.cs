using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Header;

namespace Chrysalis.Codec;

/// <summary>
/// Extension members for <see cref="BlockHeaderBody"/> to access header fields across eras.
/// </summary>
public static class HeaderBodyExtensions
{
    extension(BlockHeaderBody self)
    {
        /// <summary>
        /// Gets the block number from the header body.
        /// </summary>
        public ulong BlockNumber => self switch
        {
            AlonzoHeaderBody alonzoHeaderBody => alonzoHeaderBody.BlockNumber,
            BabbageHeaderBody babbageHeaderBody => babbageHeaderBody.BlockNumber,
            DijkstraHeaderBody dijkstraHeaderBody => dijkstraHeaderBody.BlockNumber,
            null => UnionRefusal.Default<ulong>(nameof(BlockHeaderBody))
        };

        /// <summary>
        /// Gets the slot number from the header body.
        /// </summary>
        public ulong Slot => self switch
        {
            AlonzoHeaderBody alonzoHeaderBody => alonzoHeaderBody.Slot,
            BabbageHeaderBody babbageHeaderBody => babbageHeaderBody.Slot,
            DijkstraHeaderBody dijkstraHeaderBody => dijkstraHeaderBody.Slot,
            null => UnionRefusal.Default<ulong>(nameof(BlockHeaderBody))
        };

        /// <summary>
        /// Gets the previous block hash from the header body.
        /// </summary>
        public BlockHash? PrevHash => self switch
        {
            AlonzoHeaderBody alonzoHeaderBody => alonzoHeaderBody.PrevHash,
            BabbageHeaderBody babbageHeaderBody => babbageHeaderBody.PrevHash,
            DijkstraHeaderBody dijkstraHeaderBody => dijkstraHeaderBody.PrevHash,
            null => UnionRefusal.Default<BlockHash?>(nameof(BlockHeaderBody))
        };

        /// <summary>
        /// Gets the issuer verification key from the header body.
        /// </summary>
        public ReadOnlyMemory<byte> IssuerVkey => self switch
        {
            AlonzoHeaderBody alonzoHeaderBody => alonzoHeaderBody.IssuerVkey,
            BabbageHeaderBody babbageHeaderBody => babbageHeaderBody.IssuerVkey,
            DijkstraHeaderBody dijkstraHeaderBody => dijkstraHeaderBody.IssuerVkey,
            null => UnionRefusal.Default<ReadOnlyMemory<byte>>(nameof(BlockHeaderBody))
        };

        /// <summary>
        /// Gets the VRF verification key from the header body.
        /// </summary>
        public ReadOnlyMemory<byte> VrfVkey => self switch
        {
            AlonzoHeaderBody alonzoHeaderBody => alonzoHeaderBody.VrfVkey,
            BabbageHeaderBody babbageHeaderBody => babbageHeaderBody.VrfVkey,
            DijkstraHeaderBody dijkstraHeaderBody => dijkstraHeaderBody.VrfVkey,
            null => UnionRefusal.Default<ReadOnlyMemory<byte>>(nameof(BlockHeaderBody))
        };

        /// <summary>
        /// Gets the VRF result certificate from the header body. A Shelley-to-Alonzo header has none: it throws <see cref="NotSupportedException"/>.
        /// </summary>
        public VrfCert VrfResult => self switch
        {
            BabbageHeaderBody babbageHeaderBody => babbageHeaderBody.VrfResult,
            DijkstraHeaderBody dijkstraHeaderBody => dijkstraHeaderBody.VrfResult,
            AlonzoHeaderBody => throw new NotSupportedException("A Shelley-to-Alonzo header body has no VrfResult."),
            null => UnionRefusal.Default<VrfCert>(nameof(BlockHeaderBody))
        };

        /// <summary>
        /// Gets the block body size, in bytes, from the header body.
        /// </summary>
        public ulong BodySize => self switch
        {
            AlonzoHeaderBody alonzoHeaderBody => alonzoHeaderBody.BodySize,
            BabbageHeaderBody babbageHeaderBody => babbageHeaderBody.BodySize,
            DijkstraHeaderBody dijkstraHeaderBody => dijkstraHeaderBody.BodySize,
            null => UnionRefusal.Default<ulong>(nameof(BlockHeaderBody))
        };

        /// <summary>
        /// Gets the block body hash from the header body.
        /// </summary>
        public Hash32 BodyHash => self switch
        {
            AlonzoHeaderBody alonzoHeaderBody => alonzoHeaderBody.BodyHash,
            BabbageHeaderBody babbageHeaderBody => babbageHeaderBody.BodyHash,
            DijkstraHeaderBody dijkstraHeaderBody => dijkstraHeaderBody.BodyHash,
            null => UnionRefusal.Default<Hash32>(nameof(BlockHeaderBody))
        };

        /// <summary>
        /// Gets the operational certificate sequence number from the header body.
        /// </summary>
        public ulong OperationalCertSequenceNumber => self switch
        {
            AlonzoHeaderBody alonzoHeaderBody => alonzoHeaderBody.OperationalCertSequenceNumber,
            BabbageHeaderBody babbageHeaderBody => babbageHeaderBody.OperationalCert.SequenceNumber,
            DijkstraHeaderBody dijkstraHeaderBody => dijkstraHeaderBody.OperationalCert.SequenceNumber,
            null => UnionRefusal.Default<ulong>(nameof(BlockHeaderBody))
        };

        /// <summary>
        /// Gets the operational certificate KES period from the header body.
        /// </summary>
        public ulong OperationalCertKesPeriod => self switch
        {
            AlonzoHeaderBody alonzoHeaderBody => alonzoHeaderBody.OperationalCertKesPeriod,
            BabbageHeaderBody babbageHeaderBody => babbageHeaderBody.OperationalCert.KesPeriod,
            DijkstraHeaderBody dijkstraHeaderBody => dijkstraHeaderBody.OperationalCert.KesPeriod,
            null => UnionRefusal.Default<ulong>(nameof(BlockHeaderBody))
        };

        /// <summary>
        /// Gets the operational certificate sigma (signature) from the header body.
        /// </summary>
        public ReadOnlyMemory<byte> OperationalCertSigma => self switch
        {
            AlonzoHeaderBody alonzoHeaderBody => alonzoHeaderBody.OperationalCertSigma,
            BabbageHeaderBody babbageHeaderBody => babbageHeaderBody.OperationalCert.Sigma,
            DijkstraHeaderBody dijkstraHeaderBody => dijkstraHeaderBody.OperationalCert.Sigma,
            null => UnionRefusal.Default<ReadOnlyMemory<byte>>(nameof(BlockHeaderBody))
        };

        /// <summary>
        /// Gets the operational certificate from the header body.
        /// </summary>
        public OperationalCert OperationalCert => self switch
        {
            BabbageHeaderBody babbageHeaderBody => babbageHeaderBody.OperationalCert,
            DijkstraHeaderBody dijkstraHeaderBody => dijkstraHeaderBody.OperationalCert,
            AlonzoHeaderBody a => OperationalCert.Create(a.OperationalCertHotVkey, a.OperationalCertSequenceNumber, a.OperationalCertKesPeriod, a.OperationalCertSigma),
            null => UnionRefusal.Default<OperationalCert>(nameof(BlockHeaderBody))
        };

        /// <summary>
        /// Gets the protocol version from the header body: the version the node that produced the block writes, not the network's protocol version.
        /// </summary>
        public ProtocolVersion ProtocolVersion => self switch
        {
            BabbageHeaderBody babbageHeaderBody => babbageHeaderBody.ProtocolVersion,
            DijkstraHeaderBody dijkstraHeaderBody => dijkstraHeaderBody.ProtocolVersion,
            AlonzoHeaderBody a => ProtocolVersion.Create(a.ProtocolMajor, a.ProtocolMinor),
            null => UnionRefusal.Default<ProtocolVersion>(nameof(BlockHeaderBody))
        };
    }
}
