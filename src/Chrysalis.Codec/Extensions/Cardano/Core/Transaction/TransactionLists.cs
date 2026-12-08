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
        if (body is ByronTx byron)
        {
            _byron = byron.Inputs.GetEnumerator();
            _isByron = true;
        }
        else if (body is AlonzoTransactionBody alonzo)
        {
            _list = alonzo.Inputs.GetEnumerator();
        }
        else if (body is BabbageTransactionBody babbage)
        {
            _list = babbage.Inputs.GetEnumerator();
        }
        else if (body is ConwayTransactionBody conway)
        {
            _list = conway.Inputs.GetEnumerator();
        }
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
        if (body is ByronTx byron)
        {
            _byron = byron.Outputs.GetEnumerator();
            _isByron = true;
        }
        else if (body is AlonzoTransactionBody alonzo)
        {
            _list = alonzo.Outputs.GetEnumerator();
        }
        else if (body is BabbageTransactionBody babbage)
        {
            _list = babbage.Outputs.GetEnumerator();
        }
        else if (body is ConwayTransactionBody conway)
        {
            _list = conway.Outputs.GetEnumerator();
        }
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
