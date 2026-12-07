using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types;

/// <summary>A transaction id: 32 bytes (the Blake2b-256 of a transaction body).</summary>
[CborHash(32)]
public readonly partial struct TxId;

/// <summary>A block header hash: 32 bytes.</summary>
[CborHash(32)]
public readonly partial struct BlockHash;

/// <summary>A datum hash: 32 bytes.</summary>
[CborHash(32)]
public readonly partial struct DatumHash;

/// <summary>Any other 32-byte hash of the ledger model (auxiliary data, script data, VRF key, anchor content).</summary>
[CborHash(32)]
public readonly partial struct Hash32;

/// <summary>A minting policy id: 28 bytes (the hash of the policy script).</summary>
[CborHash(28)]
public readonly partial struct PolicyId;

/// <summary>A script hash: 28 bytes.</summary>
[CborHash(28)]
public readonly partial struct ScriptHash;

/// <summary>A verification key hash: 28 bytes.</summary>
[CborHash(28)]
public readonly partial struct KeyHash;

/// <summary>A stake pool id: 28 bytes (the hash of the pool operator's verification key).</summary>
[CborHash(28)]
public readonly partial struct PoolId;

/// <summary>Any other 28-byte hash of the ledger model (a credential or voter hash, a genesis key hash).</summary>
[CborHash(28)]
public readonly partial struct Hash28;
