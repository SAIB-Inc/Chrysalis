using System.Collections;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Byron;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using CBlock = Chrysalis.Codec.Types.Cardano.Core.Block;

namespace Chrysalis.Codec;

/// <summary>
/// The one place that refuses a union that holds no case. A property getter may not raise the factory's exception itself (CA1065),
/// so each getter that refuses a default receiver does it through here; the exception and its text are those of <c>CborUnionWire.Uninitialized</c>.
/// </summary>
internal static class UnionRefusal
{
    /// <summary>Raises the error for a union that holds no case.</summary>
    /// <typeparam name="T">The type the caller would have returned.</typeparam>
    /// <param name="unionPath">The union's name.</param>
    /// <returns>Never returns.</returns>
    internal static T Default<T>(string unionPath) => throw CborUnionWire.Uninitialized(unionPath);
}

/// <summary>
/// The transaction bodies of a block, read in place. <c>foreach</c> walks them without a list or an enumerator on the heap; the only allocation is the box
/// of each body (the conversion of its era's type to <see cref="TransactionBody"/>). The list is also an <see cref="IEnumerable{T}"/>, for LINQ.
/// </summary>
public readonly record struct TransactionBodyList : IEnumerable<TransactionBody>
{
    private readonly CBlock _block;

    internal TransactionBodyList(CBlock block) => _block = block;

    /// <summary>Returns the allocation-free enumerator that <c>foreach</c> uses.</summary>
    /// <returns>The enumerator.</returns>
    public TransactionBodyListEnumerator GetEnumerator() => new(_block);

    IEnumerator<TransactionBody> IEnumerable<TransactionBody>.GetEnumerator() => Lazy(_block).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => ((IEnumerable<TransactionBody>)this).GetEnumerator();

    private static IEnumerable<TransactionBody> Lazy(CBlock block) => block switch
    {
        ByronMainBlock byron => byron.Body.TxPayload.Select(static payload => (TransactionBody)payload.Transaction),
        ByronEbBlock => [],
        AlonzoCompatibleBlock alonzoCompatibleBlock => alonzoCompatibleBlock.TransactionBodies.Select(static body => (TransactionBody)body),
        BabbageBlock babbageBlock => babbageBlock.TransactionBodies.Select(static body => (TransactionBody)body),
        ConwayBlock conwayBlock => conwayBlock.TransactionBodies.Select(static body => (TransactionBody)body),
        DijkstraBlock dijkstraBlock => dijkstraBlock.Body.Transactions.Select(static transaction => (TransactionBody)transaction.Body),
        null => []
    };
}

/// <summary>Walks the transaction bodies of a block; a block with no bodies (a Byron epoch-boundary block, or a default one) has none to walk.</summary>
public ref struct TransactionBodyListEnumerator
{
    private CborListEnumerator<AlonzoTransactionBody> _alonzo;
    private CborListEnumerator<BabbageTransactionBody> _babbage;
    private CborListEnumerator<ConwayTransactionBody> _conway;
    private CborListEnumerator<ByronTxPayload> _byron;
    private CborListEnumerator<DijkstraBlockTransaction> _dijkstra;
    private readonly int _arm;

    internal TransactionBodyListEnumerator(CBlock block)
    {
        _alonzo = block is AlonzoCompatibleBlock alonzo ? alonzo.TransactionBodies.GetEnumerator() : default;
        _babbage = block is BabbageBlock babbage ? babbage.TransactionBodies.GetEnumerator() : default;
        _conway = block is ConwayBlock conway ? conway.TransactionBodies.GetEnumerator() : default;
        _dijkstra = block is DijkstraBlock dijkstra ? dijkstra.Body.Transactions.GetEnumerator() : default;
        _byron = block is ByronMainBlock byron ? byron.Body.TxPayload.GetEnumerator() : default;

        // One arm per case and no discard arm: a new case of the block union does not compile until it is given its arm here.
        _arm = block switch
        {
            AlonzoCompatibleBlock => 1,
            BabbageBlock => 2,
            ConwayBlock => 3,
            ByronMainBlock => 4,
            DijkstraBlock => 5,
            ByronEbBlock => 0,
            null => 0
        };
    }

    /// <summary>Gets the body the last <see cref="MoveNext"/> reached.</summary>
    /// <value>The current body.</value>
    public TransactionBody Current { get; private set; }

    /// <summary>Moves to the next body.</summary>
    /// <returns><see langword="true"/> while a body remains.</returns>
    public bool MoveNext()
    {
        switch (_arm)
        {
            case 1 when _alonzo.MoveNext():
                Current = _alonzo.Current;
                return true;
            case 2 when _babbage.MoveNext():
                Current = _babbage.Current;
                return true;
            case 3 when _conway.MoveNext():
                Current = _conway.Current;
                return true;
            case 4 when _byron.MoveNext():
                Current = _byron.Current.Transaction;
                return true;
            case 5 when _dijkstra.MoveNext():
                Current = _dijkstra.Current.Body;
                return true;
            default:
                return false;
        }
    }
}

/// <summary>
/// The transaction witness sets of a block, read in place. <c>foreach</c> walks them without a list or an enumerator on the heap; the only allocation is the box
/// of each set. The list is also an <see cref="IEnumerable{T}"/>, for LINQ.
/// </summary>
public readonly record struct TransactionWitnessSetList : IEnumerable<TransactionWitnessSet>
{
    private readonly CBlock _block;

    internal TransactionWitnessSetList(CBlock block) => _block = block;

    /// <summary>Returns the allocation-free enumerator that <c>foreach</c> uses.</summary>
    /// <returns>The enumerator.</returns>
    public TransactionWitnessSetListEnumerator GetEnumerator() => new(_block);

    IEnumerator<TransactionWitnessSet> IEnumerable<TransactionWitnessSet>.GetEnumerator() => Lazy(_block).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => ((IEnumerable<TransactionWitnessSet>)this).GetEnumerator();

    private static IEnumerable<TransactionWitnessSet> Lazy(CBlock block) => block switch
    {
        AlonzoCompatibleBlock alonzoCompatibleBlock => alonzoCompatibleBlock.TransactionWitnessSets.Select(static set => (TransactionWitnessSet)set),
        BabbageBlock babbageBlock => babbageBlock.TransactionWitnessSets.Select(static set => (TransactionWitnessSet)set),
        ConwayBlock conwayBlock => conwayBlock.TransactionWitnessSets.Select(static set => (TransactionWitnessSet)set),
        DijkstraBlock dijkstraBlock => dijkstraBlock.Body.Transactions.Select(static transaction => (TransactionWitnessSet)transaction.Witnesses),
        ByronMainBlock or ByronEbBlock => [],
        null => []
    };
}

/// <summary>Walks the transaction witness sets of a block; a Byron block (or a default one) has none to walk.</summary>
public ref struct TransactionWitnessSetListEnumerator
{
    private CborListEnumerator<PostAlonzoTransactionWitnessSet> _sets;
    private CborListEnumerator<DijkstraBlockTransaction> _dijkstra;
    private readonly bool _isDijkstra;

    internal TransactionWitnessSetListEnumerator(CBlock block)
    {
        // One arm per case and no discard arm, as in the bodies' enumerator: a new case of the block union does not compile until it is given its arm.
        _sets = block switch
        {
            AlonzoCompatibleBlock alonzo => alonzo.TransactionWitnessSets.GetEnumerator(),
            BabbageBlock babbage => babbage.TransactionWitnessSets.GetEnumerator(),
            ConwayBlock conway => conway.TransactionWitnessSets.GetEnumerator(),
            ByronMainBlock or ByronEbBlock or DijkstraBlock => default,
            null => default
        };
        _isDijkstra = block is DijkstraBlock;
        _dijkstra = block is DijkstraBlock dijkstra ? dijkstra.Body.Transactions.GetEnumerator() : default;
    }

    /// <summary>Gets the witness set the last <see cref="MoveNext"/> reached.</summary>
    /// <value>The current witness set.</value>
    public TransactionWitnessSet Current { get; private set; }

    /// <summary>Moves to the next witness set.</summary>
    /// <returns><see langword="true"/> while a witness set remains.</returns>
    public bool MoveNext()
    {
        if (_isDijkstra ? _dijkstra.MoveNext() : _sets.MoveNext())
        {
            Current = _isDijkstra ? _dijkstra.Current.Witnesses : _sets.Current;
            return true;
        }
        return false;
    }
}
