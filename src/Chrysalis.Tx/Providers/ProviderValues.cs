using System.Numerics;
using System.Text.Json;
using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Utils;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Tx.Extensions;
using SAIB.Cbor.Serialization;

namespace Chrysalis.Tx.Providers;

/// <summary>Builds immutable ledger values from decoded provider amounts.</summary>
internal static class ProviderValues
{
    /// <summary>Groups by policy, rejecting a repeated policy and asset-name pair.</summary>
    public static OutputValue Create(ulong lovelace, IEnumerable<(ReadOnlyMemory<byte> Policy, ReadOnlyMemory<byte> Name, ulong Quantity)> assets,
        string provider, string operation)
    {
        ArgumentNullException.ThrowIfNull(assets);
        Dictionary<PolicyId, Dictionary<ReadOnlyMemory<byte>, ulong>> byPolicy = [];
        foreach ((ReadOnlyMemory<byte> policy, ReadOnlyMemory<byte> name, ulong quantity) in assets)
        {
            if (policy.Length != 28 || name.Length > 32) { throw ProviderHttp.Unusable(provider, operation, "invalid asset identifier"); }
            PolicyId policyId = new(policy.Span);
            if (!byPolicy.TryGetValue(policyId, out Dictionary<ReadOnlyMemory<byte>, ulong>? bundle))
            {
                bundle = [with(ReadOnlyMemoryComparer.Instance)];
                byPolicy.Add(policyId, bundle);
            }
            if (!bundle.TryAdd(name, quantity)) { throw ProviderHttp.Unusable(provider, operation, "repeated asset"); }
        }
        return OutputValue.FromPolicyMap(lovelace, byPolicy);
    }

    /// <summary>Converts a published decimal to an exact, reduced unsigned ledger ratio.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    /// <exception cref="OverflowException">The reduced numerator or denominator does not fit in 64 bits.</exception>
    public static CborRationalNumber ExactRational(decimal value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        Span<int> bits = stackalloc int[4];
        _ = decimal.GetBits(value, bits);
        BigInteger numerator = (BigInteger)(uint)bits[0] + ((BigInteger)(uint)bits[1] << 32) + ((BigInteger)(uint)bits[2] << 64);
        BigInteger denominator = BigInteger.Pow(10, (bits[3] >> 16) & 0xff);
        BigInteger divisor = BigInteger.GreatestCommonDivisor(numerator, denominator);
        return CborRationalNumber.Create((ulong)(numerator / divisor), (ulong)(denominator / divisor));
    }

    /// <summary>Maps db-sync native script JSON to a ledger script.</summary>
    /// <param name="json">The native script JSON object.</param>
    /// <param name="ledgerLists">Whether a list of more than 23 scripts is written indefinite, as the ledger writes it.</param>
    /// <returns>The decoded ledger native script.</returns>
    /// <exception cref="FormatException">A key hash or numeric field has an invalid format.</exception>
    /// <exception cref="InvalidOperationException">A JSON value has the wrong kind or an unknown script type.</exception>
    /// <exception cref="KeyNotFoundException">A required JSON property is missing.</exception>
    public static NativeScript NativeScript(JsonElement json, bool ledgerLists = false) => json.GetProperty("type").GetString() switch
    {
        "sig" => ScriptPubKey.Create(ScriptKeyHash(json.GetProperty("keyHash").GetString())),
        "all" => ScriptAll.Create(Children(json, ledgerLists)),
        "any" => ScriptAny.Create(Children(json, ledgerLists)),
        "atLeast" => ScriptNOfK.Create(json.GetProperty("required").GetInt64(), Children(json, ledgerLists)),
        "after" => InvalidBefore.Create(json.GetProperty("slot").GetUInt64()),
        "before" => InvalidHereafter.Create(json.GetProperty("slot").GetUInt64()),
        _ => throw new InvalidOperationException("Unknown native script type.")
    };

    private static CborList<NativeScript> Children(JsonElement json, bool ledgerLists)
    {
        NativeScript[] children = [.. json.GetProperty("scripts").EnumerateArray().Select(child => NativeScript(child, ledgerLists))];
        return CborList.Create(children, isIndefinite: ledgerLists && children.Length > 23);
    }

    // Whether more than `lists` lists stand inside each other. It looks no deeper than that.
    private static bool NestsDeeper(JsonElement json, int lists) => json.TryGetProperty("scripts", out JsonElement scripts)
        && (lists == 0 || scripts.EnumerateArray().Any(child => NestsDeeper(child, lists - 1)));

    private static KeyHash ScriptKeyHash(string? hash) => hash is { Length: 56 }
        ? KeyHash.Parse(hash) : throw new FormatException("Invalid native script key hash length.");

    /// <summary>Verifies that a decoded script matches the expected hash.</summary>
    public static Script RequireScriptHash(Script script, ScriptHash expectedHash, string provider, string operation)
    {
        if (script.Hash() != expectedHash)
        {
            throw ProviderHttp.Unusable(provider, operation, "script hash differs from the requested hash");
        }
        return script;
    }

    /// <summary>Maps db-sync native script JSON to the script with the expected hash. JSON keeps no list form, so lists are written
    /// definite and, when that gives another hash, as the ledger writes them.</summary>
    /// <param name="json">The native script JSON object.</param>
    /// <param name="expectedHash">The script hash the service gave.</param>
    /// <returns>The script, or null when neither form has the expected hash or it nests more than 64 lists.</returns>
    public static Script? HashedScript(JsonElement json, ScriptHash expectedHash)
    {
        // The ledger sets no limit on nesting, and the mapping spends several calls on each list: a script of more than 64 is left to the CBOR of its transaction.
        if (NestsDeeper(json, 64)) { return null; }
        Script script = MultiSigScript.Create(NativeScript(json));
        if (script.Hash() == expectedHash) { return script; }
        script = MultiSigScript.Create(NativeScript(json, ledgerLists: true));
        return script.Hash() == expectedHash ? script : null;
    }

    /// <summary>Takes an output whose native reference script its JSON cannot rebuild from the CBOR of the transaction that made it:
    /// the body's hash proves the transaction, and the script's hash the output.</summary>
    /// <param name="transaction">The transaction's CBOR, or null when the service has none.</param>
    /// <param name="outref">The output's reference.</param>
    /// <param name="scriptHash">The hash of the output's reference script.</param>
    /// <param name="provider">The fixed provider name.</param>
    /// <param name="operation">The fixed operation name.</param>
    /// <returns>The output as the transaction wrote it.</returns>
    public static TransactionOutput ScriptOutput(byte[]? transaction, TransactionInput outref, ScriptHash scriptHash, string provider, string operation) =>
        transaction is null
            ? throw ProviderHttp.Unusable(provider, operation,
                FormattableString.Invariant($"native script cannot be rebuilt from its JSON for output {outref.TransactionId}#{outref.Index}"))
            : ProviderHttp.Map(transaction, bytes =>
            {
                // Only the body is read, by its own keys: a whole read takes Conway's rules, which refuse an older transaction's empty witness lists.
                CborReader reader = new(bytes);
                reader.ReadBeginArray();
                _ = reader.ReadSize();
                TransactionBody body = CborSerializer.Deserialize<TransactionBody>(bytes.AsMemory(bytes.Length - reader.Buffer.Length));
                _ = reader.ReadDataItem();
                _ = reader.ReadDataItem();
                bool failed = !reader.Buffer.IsEmpty && reader.Buffer[0] == 0xf4;
                if (body.Hash != outref.TransactionId) { throw ProviderHttp.Unusable(provider, operation, "wrong transaction hash"); }
                TransactionOutput[] outputs = [.. body.Outputs];
                // A failed transaction made only its collateral return, numbered after its outputs.
                TransactionOutput? output = (failed, outref.Index.CompareTo((ulong)outputs.Length)) switch
                {
                    (false, < 0) => outputs[outref.Index],
                    (true, 0) => body.CollateralReturn,
                    _ => null
                };
                if (output is not { } found || found.ScriptRef is not { } script)
                {
                    throw ProviderHttp.Unusable(provider, operation, "missing output or reference script");
                }
                _ = RequireScriptHash(CborSerializer.Deserialize<Script>(script), scriptHash, provider, operation);
                return CheckedOutput(found);
            }, provider, operation);

    /// <summary>Extracts transaction metadata from CBOR transaction bytes without decoding the body.</summary>
    public static Metadata? TransactionMetadata(ReadOnlyMemory<byte> transaction) =>
        AuxiliaryData(transaction) is { } data ? CborSerializer.Deserialize<AuxiliaryData>(data).Metadata : null;

    private static ReadOnlyMemory<byte>? AuxiliaryData(ReadOnlyMemory<byte> tx)
    {
        CborReader reader = new(tx.Span);
        reader.ReadBeginArray();
        bool indefinite = tx.Span[0] == 0x9f;
        int count = reader.ReadSize() switch
        {
            _ when indefinite => -1,
            2 => 2,
            3 => 3,
            4 => 4,
            _ => throw new InvalidDataException("Invalid transaction array length.")
        };
        _ = reader.ReadDataItem();
        _ = reader.ReadDataItem();
        ReadOnlyMemory<byte>? auxiliary = null;
        bool ended = indefinite && !reader.Buffer.IsEmpty && reader.Buffer[0] == 0xff;
        if (count != 2 && !ended)
        {
            if (reader.Buffer.IsEmpty) { throw new InvalidDataException("Truncated transaction array."); }
            bool validityFlag = reader.Buffer[0] is 0xf4 or 0xf5;
            if (validityFlag)
            {
                if (!indefinite && count != 4) { throw new InvalidDataException("A validity flag requires four transaction items."); }
                _ = reader.ReadDataItem();
            }
            else if (count == 4) { throw new InvalidDataException("Missing transaction validity flag."); }

            if (reader.Buffer.IsEmpty || reader.Buffer[0] == 0xff) { throw new InvalidDataException("Missing transaction auxiliary item."); }
            bool absent = reader.Buffer[0] == 0xf6;
            int start = tx.Length - reader.Buffer.Length;
            _ = reader.ReadDataItem();
            if (!absent) { auxiliary = tx[start..(tx.Length - reader.Buffer.Length)]; }
        }

        if (indefinite ? reader.Buffer.Length != 1 || reader.Buffer[0] != 0xff : !reader.Buffer.IsEmpty)
        {
            throw new InvalidDataException("Unterminated transaction array or trailing bytes.");
        }
        return auxiliary;
    }

    /// <summary>Reads each field of a lazily decoded output once, so a malformed field fails here rather than in the caller.</summary>
    /// <param name="output">The decoded output.</param>
    /// <returns>The same output.</returns>
    public static TransactionOutput CheckedOutput(TransactionOutput output)
    {
        _ = (output.Address, output.Amount, output.DatumHash, output.ScriptRef);
        return output;
    }

    /// <summary>Reads an output's address as a service sends it: Bech32, or Base58 for a Byron address.</summary>
    public static AddressBytes OutputAddress(string address) => new((address.StartsWith("addr", StringComparison.Ordinal)
        ? Wallet.Models.Addresses.Address.FromBech32(address) : Wallet.Models.Addresses.Address.FromBase58(address)).ToBytes());
}
