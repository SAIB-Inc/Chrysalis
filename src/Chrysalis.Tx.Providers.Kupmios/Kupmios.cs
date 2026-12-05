using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Wallet.Models.Enums;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Tx.Models;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Header;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Tx.Utils;

namespace Chrysalis.Tx.Providers;

/// <summary>
/// Kupo and Ogmios data provider. Protocol parameters are Ogmios's answer at the ledger tip; an answer without
/// the Conway fields (a Babbage-era node) is unusable. The reference-script fee base arrives as a JSON number,
/// so a non-terminating ratio would arrive rounded. Results carry no chain point. A Kupo output whose reference
/// script is unresolved or does not match its hash is unusable.
/// </summary>
public sealed class Kupmios : ICardanoDataProvider, IDisposable
{
    private static readonly JsonSerializerOptions KupoJson = new(JsonSerializerDefaults.Web) { AllowDuplicateProperties = false };
    private readonly HttpClient _httpClient;
    private readonly HttpClient _ogmiosClient;
    private readonly ProviderHttp _kupo;
    private readonly ProviderHttp _ogmios;
    private const string Provider = nameof(Kupmios);

    /// <summary>
    /// Gets the network type for this provider.
    /// </summary>
    public NetworkType NetworkType { get; }

    /// <summary>
    /// Initializes a new Kupmios provider.
    /// </summary>
    /// <param name="kupoEndpoint">The Kupo API endpoint URL.</param>
    /// <param name="ogmiosEndpoint">The Ogmios API endpoint URL.</param>
    /// <param name="networkType">The Cardano network type.</param>
    /// <param name="handler">Optional caller-owned HTTP handler.</param>
    public Kupmios(string kupoEndpoint, string ogmiosEndpoint, NetworkType networkType = NetworkType.Preview, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(kupoEndpoint);
        ArgumentNullException.ThrowIfNull(ogmiosEndpoint);

        Uri kupoUri = new(kupoEndpoint);
        Uri ogmiosUri = new(ogmiosEndpoint);
        _httpClient = CreateHttpClient(kupoUri, handler);
        _ogmiosClient = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _ogmiosClient.BaseAddress = ogmiosUri;
        _ogmiosClient.Timeout = TimeSpan.FromSeconds(30);
        NetworkType = networkType;
        string[] secrets = [.. ProviderHttp.SecretsOf(kupoUri), .. ProviderHttp.SecretsOf(ogmiosUri)];
        _kupo = new(_httpClient, Provider, secrets, KupoJson);
        _ogmios = new(_ogmiosClient, Provider, secrets);
    }

    /// <summary>
    /// Retrieves UTxOs for multiple addresses via Kupo.
    /// </summary>
    /// <param name="address">The list of addresses or patterns.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A list of resolved inputs.</returns>
    public async Task<List<ResolvedInput>> GetUtxosAsync(List<string> address, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(address);
        foreach (string item in address) { ArgumentException.ThrowIfNullOrWhiteSpace(item, nameof(address)); }
        cancellationToken.ThrowIfCancellationRequested();
        string[] patterns = [.. address.Distinct(StringComparer.Ordinal)];
        const string operation = nameof(GetUtxosAsync);
        List<KupoMatch>[] answers = await ProviderHttp.AwaitBatchAsync(
            Task.WhenAll(patterns.Select(pattern => FetchMatchesAsync(pattern, operation, cancellationToken))),
            cancellationToken).ConfigureAwait(false);
        ResolvedInputSet merged = new(Provider, operation);
        for (int i = 0; i < patterns.Length; i++)
        {
            foreach (KupoMatch match in answers[i])
            {
                cancellationToken.ThrowIfCancellationRequested();
                merged.Add(patterns[i], ProviderHttp.Map(match, item => MapMatch(item, operation), Provider, operation));
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return merged.ToList();
    }

    /// <summary>
    /// Retrieves UTxOs by payment key hash pattern.
    /// </summary>
    /// <param name="paymentKey">The payment key hash.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A list of resolved inputs.</returns>
    public Task<List<ResolvedInput>> GetUtxosByPaymentKeyAsync(string paymentKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(paymentKey);
        cancellationToken.ThrowIfCancellationRequested();

        string pattern = paymentKey.EndsWith("/*", StringComparison.Ordinal)
            ? paymentKey
            : $"{paymentKey}/*";

        return GetUtxosAsync([pattern], cancellationToken);
    }

    /// <summary>
    /// Retrieves UTxOs by multiple payment key hash patterns.
    /// </summary>
    /// <param name="paymentKeys">The payment key hashes.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A list of resolved inputs.</returns>
    public Task<List<ResolvedInput>> GetUtxosByPaymentKeysAsync(List<string> paymentKeys, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paymentKeys);
        foreach (string key in paymentKeys) { ArgumentException.ThrowIfNullOrWhiteSpace(key, nameof(paymentKeys)); }
        cancellationToken.ThrowIfCancellationRequested();

        List<string> patterns = [.. paymentKeys.Select(key => key.EndsWith("/*", StringComparison.Ordinal) ? key : $"{key}/*")];

        return GetUtxosAsync(patterns, cancellationToken);
    }

    /// <summary>
    /// Retrieves a UTxO by its output reference (transaction hash + index).
    /// </summary>
    /// <param name="txHash">The transaction hash.</param>
    /// <param name="index">The output index.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The resolved input, or null if not found.</returns>
    public async Task<ResolvedInput?> GetUtxoByOutRefAsync(string txHash, ulong index, CancellationToken cancellationToken = default)
    {
        _ = ProviderValues.TransactionHash(txHash);
        cancellationToken.ThrowIfCancellationRequested();
        const string operation = nameof(GetUtxoByOutRefAsync);
        string pattern = string.Create(CultureInfo.InvariantCulture, $"{index}@{txHash}");
        List<KupoMatch> matches = await FetchMatchesAsync(pattern, operation, cancellationToken).ConfigureAwait(false);
        if (matches.Count == 0) { return null; }
        if (matches.Count != 1) { throw ProviderHttp.Unusable(Provider, operation, "multiple output matches"); }
        ResolvedInput input = ProviderHttp.Map(matches[0], match => MapMatch(match, operation), Provider, operation);
        if (input.Outref.Index != index || !string.Equals(Convert.ToHexString(input.Outref.TransactionId.Span), txHash, StringComparison.OrdinalIgnoreCase))
        {
            throw ProviderHttp.Unusable(Provider, operation, "wrong output reference");
        }
        return input;
    }

    /// <summary>
    /// Retrieves a UTxO by its TransactionInput reference.
    /// </summary>
    /// <param name="outRef">The transaction input reference.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The resolved input, or null if not found.</returns>
    public Task<ResolvedInput?> GetUtxoByOutRefAsync(TransactionInput outRef, CancellationToken cancellationToken = default) => GetUtxoByOutRefAsync(Convert.ToHexString(outRef.TransactionId.Span), outRef.Index, cancellationToken);

    /// <summary>
    /// Retrieves UTxOs by multiple output references.
    /// </summary>
    /// <param name="outRefs">The output references as tuples.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A list of resolved inputs.</returns>
    public async Task<List<ResolvedInput>> GetUtxosByOutRefsAsync(List<(string TxHash, ulong OutputIndex)> outRefs, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(outRefs);
        foreach ((string hash, _) in outRefs) { _ = ProviderValues.TransactionHash(hash); }
        cancellationToken.ThrowIfCancellationRequested();
        (string TxHash, ulong OutputIndex)[] requests = [.. outRefs.DistinctBy(r => (r.TxHash.ToUpperInvariant(), r.OutputIndex))];
        ResolvedInput?[] results = await ProviderHttp.AwaitBatchAsync(
            Task.WhenAll(requests.Select(r => GetUtxoByOutRefAsync(r.TxHash, r.OutputIndex, cancellationToken))),
            cancellationToken).ConfigureAwait(false);
        return [.. results.OfType<ResolvedInput>()];
    }

    /// <summary>
    /// Retrieves UTxOs by multiple TransactionInput references.
    /// </summary>
    /// <param name="outRefs">The transaction input references.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A list of resolved inputs.</returns>
    public Task<List<ResolvedInput>> GetUtxosByOutRefsAsync(List<TransactionInput> outRefs, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(outRefs);
        return GetUtxosByOutRefsAsync([.. outRefs.Select(item => (Convert.ToHexString(item.TransactionId.Span), item.Index))], cancellationToken);
    }

    /// <summary>
    /// Reads the ledger tip's protocol parameters from Ogmios.
    /// </summary>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The protocol parameters.</returns>
    public async Task<ProtocolParams> GetParametersAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const string operation = nameof(GetParametersAsync);
        using JsonDocument body = await QueryOgmiosAsync("queryLedgerState/protocolParameters", operation, cancellationToken).ConfigureAwait(false);
        return ProviderHttp.Map(body.RootElement, MapParameters, Provider, operation);
    }

    /// <summary>
    /// Reads the network's system start and era summaries from Ogmios.
    /// </summary>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The network's <see cref="SlotNetworkConfig"/>; it ends where Ogmios's era summaries end.</returns>
    public async Task<SlotNetworkConfig> GetSlotNetworkConfigAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const string operation = nameof(GetSlotNetworkConfigAsync);
        using JsonDocument start = await QueryOgmiosAsync("queryNetwork/startTime", operation, cancellationToken).ConfigureAwait(false);
        using JsonDocument eras = await QueryOgmiosAsync("queryLedgerState/eraSummaries", operation, cancellationToken).ConfigureAwait(false);
        return ProviderHttp.Map((Start: start.RootElement, Eras: eras.RootElement), MapSlots, Provider, operation);
    }

    private static SlotNetworkConfig MapSlots((JsonElement Start, JsonElement Eras) answer)
    {
        JsonElement[] eras = [.. answer.Eras.GetProperty("result").EnumerateArray()];
        return new(answer.Start.GetProperty("result").GetDateTimeOffset(),
            [.. eras.Select(era => new SlotEra(era.GetProperty("start").GetProperty("slot").GetUInt64(),
                era.GetProperty("parameters").GetProperty("slotLength").GetProperty("milliseconds").GetUInt64()))],
            eras[^1].TryGetProperty("end", out JsonElement end) ? end.GetProperty("slot").GetUInt64() : null);
    }

    private static ProtocolParams MapParameters(JsonElement root)
    {
        JsonElement p = root.GetProperty("result");
        CborList<long>?[] models = new CborList<long>?[3];
        foreach (JsonProperty entry in p.GetProperty("plutusCostModels").EnumerateObject())
        {
            int idx = entry.Name switch
            {
                "plutus:v1" => 0,
                "plutus:v2" => 1,
                "plutus:v3" => 2,
                _ => throw new InvalidOperationException("Unknown cost model key.")
            };
            models[idx] = CborList.Create(entry.Value.EnumerateArray().Select(item => item.GetInt64()));
        }
        JsonElement version = p.GetProperty("version");
        JsonElement prices = p.GetProperty("scriptExecutionPrices");
        JsonElement txUnits = p.GetProperty("maxExecutionUnitsPerTransaction");
        JsonElement blockUnits = p.GetProperty("maxExecutionUnitsPerBlock");
        JsonElement pool = p.GetProperty("stakePoolVotingThresholds");
        JsonElement poolCc = pool.GetProperty("constitutionalCommittee");
        JsonElement poolPp = pool.GetProperty("protocolParametersUpdate");
        JsonElement drep = p.GetProperty("delegateRepresentativeVotingThresholds");
        JsonElement drepCc = drep.GetProperty("constitutionalCommittee");
        JsonElement drepPp = drep.GetProperty("protocolParametersUpdate");
        return new ProtocolParams(
            U(p, "minFeeCoefficient"), Lovelace(p, "minFeeConstant"), Bytes(p, "maxBlockBodySize"), Bytes(p, "maxTransactionSize"),
            Bytes(p, "maxBlockHeaderSize"), Lovelace(p, "stakeCredentialDeposit"), Lovelace(p, "stakePoolDeposit"),
            U(p, "stakePoolRetirementEpochBound"), U(p, "desiredNumberOfStakePools"),
            Ratio(p, "stakePoolPledgeInfluence"), Ratio(p, "monetaryExpansion"), Ratio(p, "treasuryExpansion"),
            ProtocolVersion.Create(U(version, "major"), U(version, "minor")),
            Lovelace(p, "minStakePoolCost"), U(p, "minUtxoDepositCoefficient"),
            new CostMdls(models[0], models[1], models[2]),
            ExUnitPrices.Create(Ratio(prices, "memory"), Ratio(prices, "cpu")),
            ExUnits.Create(U(txUnits, "memory"), U(txUnits, "cpu")),
            ExUnits.Create(U(blockUnits, "memory"), U(blockUnits, "cpu")),
            Bytes(p, "maxValueSize"), U(p, "collateralPercentage"), U(p, "maxCollateralInputs"),
            PoolVotingThresholds.Create(
                Ratio(pool, "noConfidence"), Ratio(poolCc, "default"), Ratio(poolCc, "stateOfNoConfidence"),
                Ratio(pool, "hardForkInitiation"), Ratio(poolPp, "security")),
            DRepVotingThresholds.Create(
                Ratio(drep, "noConfidence"), Ratio(drepCc, "default"), Ratio(drepCc, "stateOfNoConfidence"),
                Ratio(drep, "constitution"), Ratio(drep, "hardForkInitiation"),
                Ratio(drepPp, "network"), Ratio(drepPp, "economic"), Ratio(drepPp, "technical"), Ratio(drepPp, "governance"),
                Ratio(drep, "treasuryWithdrawals")),
            U(p, "constitutionalCommitteeMinSize"), U(p, "constitutionalCommitteeMaxTermLength"), U(p, "governanceActionLifetime"),
            Lovelace(p, "governanceActionDeposit"), Lovelace(p, "delegateRepresentativeDeposit"), U(p, "delegateRepresentativeMaxIdleTime"),
            ProviderValues.ExactRational(p.GetProperty("minFeeReferenceScripts").GetProperty("base").GetDecimal()));

        static ulong U(JsonElement e, string name) => e.GetProperty(name).GetUInt64();
        static ulong Lovelace(JsonElement e, string name) => U(e.GetProperty(name).GetProperty("ada"), "lovelace");
        static ulong Bytes(JsonElement e, string name) => U(e.GetProperty(name), "bytes");
        static CborRationalNumber Ratio(JsonElement e, string name) => ParseRatio(e.GetProperty(name));
    }

    private static CborRationalNumber ParseRatio(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.String) { throw new InvalidOperationException("Invalid rational value."); }
        // The raw value keeps its quotes; an escape fails the digit parse.
        ReadOnlySpan<byte> text = JsonMarshal.GetRawUtf8Value(element)[1..^1];
        int slash = text.IndexOf((byte)'/');
        ulong numerator = ulong.Parse(text[..slash], NumberStyles.None, CultureInfo.InvariantCulture);
        ulong denominator = ulong.Parse(text[(slash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture);
        return denominator == 0
            ? throw new ArgumentOutOfRangeException(nameof(element), "Zero denominator.")
            : CborRationalNumber.Create(numerator, denominator);
    }

    private static HttpRequestMessage RpcRequest(object payload) => new(HttpMethod.Post, (Uri?)null)
    {
        Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
    };

    private async Task<JsonDocument> QueryOgmiosAsync(string method, string operation, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = RpcRequest(new { jsonrpc = "2.0", method, id = Guid.NewGuid().ToString() });
        using HttpResponseMessage response = await _ogmios.SendJsonRpcAsync(request, operation, cancellationToken).ConfigureAwait(false);
        return await _ogmios.ReadJsonAsync<JsonDocument>(response, operation, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Submits a signed transaction via Ogmios.
    /// </summary>
    /// <param name="tx">The signed transaction.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The transaction hash.</returns>
    public async Task<string> SubmitTransactionAsync(ITransaction tx, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tx);
        cancellationToken.ThrowIfCancellationRequested();
        const string operation = nameof(SubmitTransactionAsync);
        using HttpRequestMessage request = RpcRequest(new
        {
            jsonrpc = "2.0",
            method = "submitTransaction",
            @params = new { transaction = new { cbor = Convert.ToHexString(CborSerializer.Serialize(tx)) } },
            id = Guid.NewGuid().ToString()
        });
        (string hash, ProviderException? rejection) = await _ogmios.SubmitAsync(request, operation, async (response, ct) =>
        {
            using JsonDocument body = await _ogmios.ReadJsonAsync<JsonDocument>(response, operation, ct).ConfigureAwait(false);
            return ProviderHttp.Map(body.RootElement, MapSubmission, Provider, operation);
        }, jsonRpc: true, cancellationToken).ConfigureAwait(false);
        if (rejection is not null) { throw rejection; }
        return hash;
    }

    private (string Hash, ProviderException? Rejection) MapSubmission(JsonElement root)
    {
        const string operation = nameof(SubmitTransactionAsync);
        if (root.TryGetProperty("error", out JsonElement error))
        {
            long code = error.GetProperty("code").GetInt64();
            string? detail = error.TryGetProperty("message", out JsonElement message) ? message.GetString() : null;
            return ("", new ProviderException(string.Create(CultureInfo.InvariantCulture, $"{Provider} {operation}: JSON-RPC error {code}"),
                isTransient: false, _ogmios.RedactDetail(detail)));
        }
        string hash = root.GetProperty("result").GetProperty("transaction").GetProperty("id").GetString()
            ?? throw ProviderHttp.Unusable(Provider, operation, "missing transaction id");
        return (hash, null);
    }

    /// <summary>Transaction metadata lookup by hash is not supported by Kupo.</summary>
    /// <param name="txHash">The transaction hash.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>Always throws.</returns>
    public Task<Metadata?> GetTransactionMetadataAsync(string txHash, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(txHash);
        cancellationToken.ThrowIfCancellationRequested();
        throw new NotSupportedException("Kupo does not support metadata lookup by transaction hash.");
    }

    private static HttpClient CreateHttpClient(Uri endpoint, HttpMessageHandler? handler)
    {
        UriBuilder address = new(endpoint) { Path = endpoint.AbsolutePath.TrimEnd('/') + "/" };
        HttpClient client = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        client.BaseAddress = address.Uri;
        client.Timeout = TimeSpan.FromSeconds(120);
        client.DefaultRequestHeaders.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }

    private async Task<List<KupoMatch>> FetchMatchesAsync(string pattern, string operation, CancellationToken cancellationToken)
    {
        // Slash separates the two Kupo pattern parts; escapes protect query delimiters.
        string path = string.Join('/', pattern.Split('/').Select(Uri.EscapeDataString)).Replace("%40", "@", StringComparison.Ordinal)
            .Replace("%2A", "*", StringComparison.Ordinal);
        return (await _kupo.GetJsonAsync<List<KupoMatch>>($"matches/{path}?unspent&resolve_hashes", operation, null, cancellationToken).ConfigureAwait(false))!;
    }

    private static ResolvedInput MapMatch(KupoMatch? match, string operation)
    {
        if (match is not { TransactionId.Length: 64, OutputIndex: >= 0, Value: not null } || string.IsNullOrEmpty(match.Address))
        {
            throw ProviderHttp.Unusable(Provider, operation, "missing or invalid output fields");
        }
        IEnumerable<(ReadOnlyMemory<byte> Policy, ReadOnlyMemory<byte> Name, ulong Quantity)> assets = (match.Value.Assets ?? []).Select(pair =>
        {
            string[] parts = pair.Key.Split('.', 2);
            byte[] policy = HexStringCache.FromHexString(parts[0]);
            byte[] name = parts.Length == 2 ? HexStringCache.FromHexString(parts[1]) : [];
            return ((ReadOnlyMemory<byte>)policy, (ReadOnlyMemory<byte>)name, pair.Value);
        });
        TransactionInput outref = TransactionInput.Create(HexStringCache.FromHexString(match.TransactionId), (ulong)match.OutputIndex);
        OutputValue value = ProviderValues.Create(match.Value.Coins, assets, Provider, operation);
        DatumOption? datum = CreateDatumOption(match, operation);
        CborEncodedValue? script = CreateScriptReference(match, operation);
        return new(outref, PostAlonzoTransactionOutput.Create(CreateAddress(match.Address), value, datum, script));
    }

    private static DatumOption? CreateDatumOption(KupoMatch match, string operation)
    {
        if (match.DatumHash is { Length: not 64 }) { throw ProviderHttp.Unusable(Provider, operation, "invalid datum hash"); }
        if (match.DatumType == "hash" && string.IsNullOrEmpty(match.DatumHash))
        {
            throw ProviderHttp.Unusable(Provider, operation, "missing datum hash");
        }
        if (match.DatumType == "inline")
        {
            if (string.IsNullOrEmpty(match.Datum)) { throw ProviderHttp.Unusable(Provider, operation, "missing inline datum"); }
            return InlineDatumOption.Create(1, new CborEncodedValue(HexStringCache.FromHexString(match.Datum)));
        }
        return string.IsNullOrEmpty(match.DatumHash) ? null : DatumHashOption.Create(0, HexStringCache.FromHexString(match.DatumHash));
    }

    private static CborEncodedValue? CreateScriptReference(KupoMatch match, string operation)
    {
        KupoScript? script = match.IScript;
        if (script is null && match.ScriptHash is null) { return null; }
        if (script is null || string.IsNullOrEmpty(match.ScriptHash))
        {
            throw ProviderHttp.Unusable(Provider, operation, "unresolved reference script");
        }
        if (string.IsNullOrEmpty(script.IScript) || string.IsNullOrEmpty(script.Language))
        {
            throw ProviderHttp.Unusable(Provider, operation, "missing script language or bytes");
        }
        byte[] bytes = HexStringCache.FromHexString(script.IScript);
        Script value = script.Language switch
        {
            "native" => MultiSigScript.Create(0, CborSerializer.Deserialize<NativeScript>(bytes)),
            "plutus:v1" => PlutusV1Script.Create(1, bytes),
            "plutus:v2" => PlutusV2Script.Create(2, bytes),
            "plutus:v3" => PlutusV3Script.Create(3, bytes),
            _ => throw ProviderHttp.Unusable(Provider, operation, "unknown script language")
        };
        return new(CborSerializer.Serialize(ProviderValues.RequireScriptHash(value, match.ScriptHash, Provider, operation)));
    }

    private static Address CreateAddress(string bech32Address) => new(Wallet.Models.Addresses.Address.FromBech32(bech32Address).ToBytes());

    /// <summary>
    /// Disposes the underlying HTTP clients.
    /// </summary>
    public void Dispose()
    {
        _httpClient.Dispose();
        _ogmiosClient.Dispose();
    }
}
