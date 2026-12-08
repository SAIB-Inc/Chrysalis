using System.Collections;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core.Byron;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;

namespace Chrysalis.Codec;

/// <summary>
/// The inputs of a transaction body, read in place. <c>foreach</c> walks them without a list or an enumerator on the heap and allocates nothing.
/// A Byron input of a variant other than 0 is skipped. The list is also an <see cref="IEnumerable{T}"/>, for LINQ.
/// </summary>
public readonly record struct TransactionInputList : IEnumerable<TransactionInput>
{
    private readonly TransactionBody _body;

    internal TransactionInputList(TransactionBody body) => _body = body;

    /// <summary>Returns the allocation-free enumerator that <c>foreach</c> uses.</summary>
    /// <returns>The enumerator.</returns>
    public TransactionInputListEnumerator GetEnumerator() => new(_body);

    IEnumerator<TransactionInput> IEnumerable<TransactionInput>.GetEnumerator() => Lazy(_body).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => ((IEnumerable<TransactionInput>)this).GetEnumerator();

    internal static IEnumerable<TransactionInput> Lazy(TransactionBody body) => body switch
    {
        ByronTx byron => byron.Inputs
            .Select(i => (ok: i.TryToTransactionInput(out TransactionInput input), input))
            .Where(x => x.ok)
            .Select(x => x.input),
        AlonzoTransactionBody alonzoTxBody => alonzoTxBody.Inputs,
        BabbageTransactionBody babbageTxBody => babbageTxBody.Inputs,
        ConwayTransactionBody conwayTxBody => conwayTxBody.Inputs,
        DijkstraTransactionBody dijkstraTxBody => dijkstraTxBody.Inputs,
        null => []
    };
}

/// <summary>Walks the inputs of a transaction body; a default body has none to walk.</summary>
public ref struct TransactionInputListEnumerator
{
    private CborListEnumerator<TransactionInput> _list;
    private CborListEnumerator<ByronTxIn> _byron;
    private readonly bool _isByron;

    internal TransactionInputListEnumerator(TransactionBody body)
    {
        _isByron = body is ByronTx;
        _byron = body is ByronTx byron ? byron.Inputs.GetEnumerator() : default;

        // One arm per case and no discard arm: a new case of the body union does not compile until it is given its arm here.
        _list = body switch
        {
            AlonzoTransactionBody alonzo => alonzo.Inputs.GetEnumerator(),
            BabbageTransactionBody babbage => babbage.Inputs.GetEnumerator(),
            ConwayTransactionBody conway => conway.Inputs.GetEnumerator(),
            DijkstraTransactionBody dijkstra => dijkstra.Inputs.GetEnumerator(),
            ByronTx => default,
            null => default
        };
    }

    /// <summary>Gets the input the last <see cref="MoveNext"/> reached.</summary>
    /// <value>The current input.</value>
    public TransactionInput Current { get; private set; }

    /// <summary>Moves to the next input.</summary>
    /// <returns><see langword="true"/> while an input remains.</returns>
    public bool MoveNext()
    {
        if (_isByron)
        {
            while (_byron.MoveNext())
            {
                if (_byron.Current.TryToTransactionInput(out TransactionInput input))
                {
                    Current = input;
                    return true;
                }
            }
            return false;
        }
        if (_list.MoveNext())
        {
            Current = _list.Current;
            return true;
        }
        return false;
    }
}

/// <summary>
/// The outputs of a transaction body, read in place. <c>foreach</c> walks them without a list or an enumerator on the heap; the only allocation is the box
/// of each output (the conversion of its era's type to <see cref="TransactionOutput"/>). The list is also an <see cref="IEnumerable{T}"/>, for LINQ.
/// </summary>
public readonly record struct TransactionOutputList : IEnumerable<TransactionOutput>
{
    private readonly TransactionBody _body;

    internal TransactionOutputList(TransactionBody body) => _body = body;

    /// <summary>Returns the allocation-free enumerator that <c>foreach</c> uses.</summary>
    /// <returns>The enumerator.</returns>
    public TransactionOutputListEnumerator GetEnumerator() => new(_body);

    IEnumerator<TransactionOutput> IEnumerable<TransactionOutput>.GetEnumerator() => Lazy(_body).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => ((IEnumerable<TransactionOutput>)this).GetEnumerator();

    private static IEnumerable<TransactionOutput> Lazy(TransactionBody body) => body switch
    {
        ByronTx byron => byron.Outputs.Select(static o => (TransactionOutput)o),
        AlonzoTransactionBody alonzoTxBody => alonzoTxBody.Outputs,
        BabbageTransactionBody babbageTxBody => babbageTxBody.Outputs,
        ConwayTransactionBody conwayTxBody => conwayTxBody.Outputs,
        DijkstraTransactionBody dijkstraTxBody => dijkstraTxBody.Outputs,
        null => []
    };
}

/// <summary>Walks the outputs of a transaction body; a default body has none to walk.</summary>
public ref struct TransactionOutputListEnumerator
{
    private CborListEnumerator<TransactionOutput> _list;
    private CborListEnumerator<ByronTxOut> _byron;
    private readonly bool _isByron;

    internal TransactionOutputListEnumerator(TransactionBody body)
    {
        _isByron = body is ByronTx;
        _byron = body is ByronTx byron ? byron.Outputs.GetEnumerator() : default;

        // One arm per case and no discard arm, as in the inputs' enumerator.
        _list = body switch
        {
            AlonzoTransactionBody alonzo => alonzo.Outputs.GetEnumerator(),
            BabbageTransactionBody babbage => babbage.Outputs.GetEnumerator(),
            ConwayTransactionBody conway => conway.Outputs.GetEnumerator(),
            DijkstraTransactionBody dijkstra => dijkstra.Outputs.GetEnumerator(),
            ByronTx => default,
            null => default
        };
    }

    /// <summary>Gets the output the last <see cref="MoveNext"/> reached.</summary>
    /// <value>The current output.</value>
    public TransactionOutput Current { get; private set; }

    /// <summary>Moves to the next output.</summary>
    /// <returns><see langword="true"/> while an output remains.</returns>
    public bool MoveNext()
    {
        if (_isByron)
        {
            if (_byron.MoveNext())
            {
                Current = _byron.Current;
                return true;
            }
            return false;
        }
        if (_list.MoveNext())
        {
            Current = _list.Current;
            return true;
        }
        return false;
    }
}
