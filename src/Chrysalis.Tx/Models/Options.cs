using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Models.Cbor;
using WalletAddress = Chrysalis.Wallet.Models.Addresses.Address;


namespace Chrysalis.Tx.Models;

/// <summary>
/// Configuration options for transaction inputs.
/// </summary>
/// <remarks>An input that a key locks can also serve as collateral, one that belongs to someone else only when the payers' UTxOs do not suffice and no pre-build hook names collateral. A hook that names it with <see cref="TransactionBuilder.AddCollateral(TransactionInput)"/> must also set its return (<see cref="TransactionBuilder.SetCollateralReturn(TransactionOutput)"/>): without it a failing script takes all of it.</remarks>
/// <typeparam name="T">The transaction parameter type.</typeparam>
public record InputOptions<T>
{
    /// <summary>Gets or sets the party identifier for the input address. Optional when Utxo or UtxoRef is set. With neither set, it names who pays: coin selection and collateral draw on the UTxOs of the parties such inputs name, and on the change party's only when no input names one.</summary>
    public string? From { get; set; }

    /// <summary>Gets or sets a pre-resolved UTxO to consume directly (skips provider fetch).</summary>
    public ResolvedInput? Utxo { get; set; }

    /// <summary>Gets or sets a specific UTxO reference to consume.</summary>
    public TransactionInput? UtxoRef { get; set; }

    /// <summary>Gets or sets the identifier for this input configuration, by which outputs and callbacks find the input. A redeemer builder needs none: without an Id (null or empty) its redeemer still points at this input.</summary>
    public string? Id { get; set; }

    /// <summary>Gets or sets the redeemer map for script validation.</summary>
    public RedeemerMap? Redeemer { get; set; }

    /// <summary>Gets or sets the redeemer builder function. Its redeemer points at this input's place among the transaction's inputs, with an Id or without one; the input must set Utxo or UtxoRef. A redeemer of another tag than Spend is refused.</summary>
    public Func<InputOutputMapping, T, TransactionBuilder, Redeemer<ICborType>>? RedeemerBuilder { get; set; }

    /// <summary>
    /// Sets a typed redeemer builder for this input.
    /// </summary>
    /// <typeparam name="TData">The redeemer data type.</typeparam>
    /// <param name="factory">The factory function that builds redeemer data.</param>
    /// <returns>This options instance for chaining.</returns>
    public InputOptions<T> SetRedeemerBuilder<TData>(RedeemerDataBuilder<T, TData> factory)
        where TData : ICborType
    {
        ArgumentNullException.ThrowIfNull(factory);

        RedeemerBuilder = (mapping, context, transactionBuilder) =>
        {
            TData data = factory(mapping, context, transactionBuilder);
            return new Redeemer<ICborType>(RedeemerTag.Spend, data, TxBuilder.PlaceholderExUnits);
        };
        return this;
    }

    /// <summary>
    /// Sets a simplified redeemer builder that only needs the context parameter.
    /// </summary>
    /// <typeparam name="TData">The redeemer data type.</typeparam>
    /// <param name="factory">The factory function that builds redeemer data from the context.</param>
    /// <returns>This options instance for chaining.</returns>
    public InputOptions<T> SetRedeemerBuilder<TData>(Func<T, TData> factory)
        where TData : ICborType
    {
        ArgumentNullException.ThrowIfNull(factory);

        return SetRedeemerBuilder((_, context, _) => factory(context));
    }
}

/// <summary>
/// Configuration options for reference inputs.
/// </summary>
public record ReferenceInputOptions
{
    /// <summary>Gets or sets the party identifier for the reference input address. Optional when Utxo or UtxoRef is set.</summary>
    public string? From { get; set; }

    /// <summary>Gets or sets a pre-resolved UTxO to use directly (skips provider fetch).</summary>
    public ResolvedInput? Utxo { get; set; }

    /// <summary>Gets or sets a specific UTxO reference.</summary>
    public TransactionInput? UtxoRef { get; set; }

    /// <summary>Gets or sets the identifier for this reference input.</summary>
    public string? Id { get; set; }
}


/// <summary>
/// Configuration options for transaction outputs.
/// </summary>
public record OutputOptions
{
    /// <summary>Gets or sets the party identifier for the output address.</summary>
    public string To { get; set; } = string.Empty;

    /// <summary>Gets or sets the output value. Left unset, the output pays 1 ADA, or its minimum if that is more. An amount below the output's minimum is raised to it.</summary>
    public OutputValue? Amount { get; set; }

    /// <summary>Gets or sets the datum option for the output.</summary>
    public DatumOption? Datum { get; set; }

    /// <summary>Gets or sets the associated input identifier for mapping.</summary>
    public string? AssociatedInputId { get; set; }

    /// <summary>Gets or sets the identifier for this output.</summary>
    public string? Id { get; set; }

    /// <summary>Gets or sets the script to attach to the output.</summary>
    public Script? Script { get; set; }

    /// <summary>
    /// Sets an inline datum on this output from a typed CBOR value.
    /// </summary>
    /// <typeparam name="TDatum">The datum type.</typeparam>
    /// <param name="datum">The datum value to serialize.</param>
    public void SetDatum<TDatum>(TDatum datum)
        where TDatum : ICborType =>
        Datum = InlineDatumOption.From(datum);

    /// <summary>
    /// Builds a transaction output from these options.
    /// </summary>
    /// <param name="parties">The party identifier to address mapping.</param>
    /// <param name="adaPerUtxoByte">The ADA per UTxO byte protocol parameter.</param>
    /// <returns>The constructed transaction output.</returns>
    public TransactionOutput BuildOutput(Dictionary<string, string> parties, ulong adaPerUtxoByte)
    {
        ArgumentNullException.ThrowIfNull(parties);

        OutputBuilder output = new(WalletAddress.FromBech32(parties[To]).BytesNoCopy, Amount ?? Lovelace.Create(1000000));
        output.SetDatumOption(Datum);
        if (Script is { } script)
        {
            _ = output.WithScriptRef(script);
        }
        return output.Build(adaPerUtxoByte);
    }
}

/// <summary>
/// Configuration options for minting operations.
/// </summary>
/// <typeparam name="T">The transaction parameter type.</typeparam>
public record MintOptions<T>
{
    /// <summary>Gets or sets the minting policy; null until it is set.</summary>
    public PolicyId? Policy { get; set; }

    /// <summary>Gets or sets the assets to mint (asset name in hex to quantity): a key is the name's bytes in hex, so "0001" is the two bytes 00 01, not the text "0001".</summary>
    public Dictionary<string, long> Assets { get; init; } = [];

    /// <summary>Gets or sets the redeemer map for script validation.</summary>
    public RedeemerMap? Redeemer { get; set; }

    /// <summary>Gets or sets the redeemer builder function.</summary>
    public Func<InputOutputMapping, T, TransactionBuilder, Redeemer<ICborType>>? RedeemerBuilder { get; set; }

    /// <summary>
    /// Sets a typed redeemer builder for this mint operation.
    /// </summary>
    /// <typeparam name="TData">The redeemer data type.</typeparam>
    /// <param name="factory">The factory function that builds redeemer data.</param>
    /// <returns>This options instance for chaining.</returns>
    public MintOptions<T> SetRedeemerBuilder<TData>(RedeemerDataBuilder<T, TData> factory)
        where TData : ICborType
    {
        ArgumentNullException.ThrowIfNull(factory);

        RedeemerBuilder = (mapping, context, transactionBuilder) =>
        {
            TData data = factory(mapping, context, transactionBuilder);
            return new Redeemer<ICborType>(RedeemerTag.Mint, data, TxBuilder.PlaceholderExUnits);
        };
        return this;
    }

    /// <summary>
    /// Sets a simplified redeemer builder that only needs the context parameter.
    /// </summary>
    /// <typeparam name="TData">The redeemer data type.</typeparam>
    /// <param name="factory">The factory function that builds redeemer data from the context.</param>
    /// <returns>This options instance for chaining.</returns>
    public MintOptions<T> SetRedeemerBuilder<TData>(Func<T, TData> factory)
        where TData : ICborType
    {
        ArgumentNullException.ThrowIfNull(factory);

        return SetRedeemerBuilder((_, context, _) => factory(context));
    }
}

/// <summary>
/// Configuration options for withdrawal operations.
/// </summary>
/// <typeparam name="T">The transaction parameter type.</typeparam>
public record WithdrawalOptions<T>
{
    /// <summary>Gets or sets the party identifier for the withdrawal address.</summary>
    public string From { get; set; } = string.Empty;

    /// <summary>Gets or sets the withdrawal amount.</summary>
    public ulong Amount { get; set; }

    /// <summary>
    /// Gets or sets an inline witness script for this withdrawal. When set, the
    /// script is embedded in the transaction's witness set instead of being
    /// supplied via a reference input — useful when a reference input would
    /// perturb ordering that a co-spent script depends on (e.g. a DEX that reads
    /// its settings as the first reference input).
    /// </summary>
    public Script? Script { get; set; }

    /// <summary>Gets or sets the redeemer map for script validation.</summary>
    public RedeemerMap? Redeemer { get; set; }

    /// <summary>Gets or sets the redeemer builder function.</summary>
    public Func<InputOutputMapping, T, TransactionBuilder, Redeemer<ICborType>>? RedeemerBuilder { get; set; }

    /// <summary>
    /// Sets a typed redeemer builder for this withdrawal.
    /// </summary>
    /// <typeparam name="TData">The redeemer data type.</typeparam>
    /// <param name="factory">The factory function that builds redeemer data.</param>
    /// <returns>This options instance for chaining.</returns>
    public WithdrawalOptions<T> SetRedeemerBuilder<TData>(RedeemerDataBuilder<T, TData> factory)
        where TData : ICborType
    {
        ArgumentNullException.ThrowIfNull(factory);

        RedeemerBuilder = (mapping, context, transactionBuilder) =>
        {
            TData data = factory(mapping, context, transactionBuilder);
            return new Redeemer<ICborType>(RedeemerTag.Reward, data, TxBuilder.PlaceholderExUnits);
        };
        return this;
    }

    /// <summary>
    /// Sets a simplified redeemer builder that only needs the context parameter.
    /// </summary>
    /// <typeparam name="TData">The redeemer data type.</typeparam>
    /// <param name="factory">The factory function that builds redeemer data from the context.</param>
    /// <returns>This options instance for chaining.</returns>
    public WithdrawalOptions<T> SetRedeemerBuilder<TData>(Func<T, TData> factory)
        where TData : ICborType
    {
        ArgumentNullException.ThrowIfNull(factory);

        return SetRedeemerBuilder((_, context, _) => factory(context));
    }
}

/// <summary>
/// Configuration options for certificate operations.
/// </summary>
/// <typeparam name="T">The transaction parameter type.</typeparam>
public record CertificateOptions<T>
{
    /// <summary>Gets or sets the certificate to publish.</summary>
    public Certificate? Certificate { get; set; }

    /// <summary>Gets or sets the redeemer as PlutusData for script-witnessed certificates.
    /// When set, the certificate requires a script witness (resolved via reference inputs).</summary>
    public PlutusData? RedeemerData { get; set; }

    /// <summary>
    /// Gets or sets whether the certificate, a <see cref="PoolRegistration"/> or <see cref="PoolRegistrationWithBlsKey"/>, updates a pool that is already registered: the balance then takes no deposit for it,
    /// as for <see cref="TxBuilder.AddUpdatePool(PoolRegistration)"/>. Left false, a pool registration pays <c>PoolDeposit</c>; any other certificate ignores the flag.
    /// </summary>
    public bool UpdatesRegisteredPool { get; set; }

    /// <summary>
    /// Sets a typed redeemer for this certificate. Serializes at call time using the concrete type.
    /// </summary>
    /// <typeparam name="TData">The redeemer data type.</typeparam>
    /// <param name="data">The redeemer data.</param>
    /// <returns>This options instance for chaining.</returns>
    public CertificateOptions<T> SetRedeemer<TData>(TData data)
        where TData : ICborType
    {
        RedeemerData = CborSerializer.Deserialize<PlutusData>(CborSerializer.Serialize(data));
        return this;
    }
}
