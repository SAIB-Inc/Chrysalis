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
/// The transaction bodies of a block, read in place. <c>foreach</c> walks them without a list or an enumerator on the heap and allocates nothing.
/// The list is also an <see cref="IEnumerable{T}"/>, for LINQ.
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

    private static IEnumerable<TransactionBody> Lazy(CBlock block) => block.Views switch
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
    private CborItemCursor _cursor;
    private readonly int _arm;

    internal TransactionBodyListEnumerator(CBlock block)
    {
        // One arm per case and no discard arm: a new case of the block union does not compile until it is given its arm here.
        // The bodies are a member of an era block; for a Byron main block and a Dijkstra block they are a member of the block's body.
        (ReadOnlyMemory<byte> bodies, _arm) = block.Views switch
        {
            AlonzoCompatibleBlock alonzo => (alonzo.TransactionBodiesBytes, 1),
            BabbageBlock babbage => (babbage.TransactionBodiesBytes, 2),
            ConwayBlock conway => (conway.TransactionBodiesBytes, 3),
            ByronMainBlock byron => (byron.Body.TxPayload.Raw, 4),
            DijkstraBlock dijkstra => (dijkstra.Body.Transactions.Raw, 5),
            ByronEbBlock => (default, 0),
            null => (default, 0)
        };

        // The bodies of an era block are maps, whose keys the cursor reads as it steps over them (a repeated key is refused); Byron and Dijkstra entries are read whole by Current.
        _cursor = _arm == 0 ? default : new CborItemCursor(bodies, mapItems: _arm <= 3);
    }

    /// <summary>Gets the body the last <see cref="MoveNext"/> reached.</summary>
    /// <value>The current body.</value>
    public TransactionBody Current { get; private set; }

    /// <summary>Moves to the next body.</summary>
    /// <returns><see langword="true"/> while a body remains.</returns>
    public bool MoveNext()
    {
        if (_arm == 0 || !_cursor.MoveNext())
        {
            return false;
        }

        ReadOnlyMemory<byte> item = _cursor.Current;
        // The two entries read whole are read as a list element is read, so a malformed one is a CborDecodeException.
        Current = _arm switch
        {
            1 => new AlonzoTransactionBody { _raw = item, _isView = true },
            2 => new BabbageTransactionBody { _raw = item, _isView = true },
            3 => new ConwayTransactionBody { _raw = item, _isView = true },
            4 => CborSerializer.Deserialize<ByronTxPayload>(item).Transaction,
            _ => CborSerializer.Deserialize<DijkstraBlockTransaction>(item).Body
        };
        return true;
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

    private static IEnumerable<TransactionWitnessSet> Lazy(CBlock block) => block.Views switch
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
        _sets = block.Views switch
        {
            AlonzoCompatibleBlock alonzo => alonzo.TransactionWitnessSets.GetEnumerator(),
            BabbageBlock babbage => babbage.TransactionWitnessSets.GetEnumerator(),
            ConwayBlock conway => conway.TransactionWitnessSets.GetEnumerator(),
            ByronMainBlock or ByronEbBlock or DijkstraBlock => default,
            null => default
        };
        _isDijkstra = block.Views is DijkstraBlock;
        _dijkstra = block.Views is DijkstraBlock dijkstra ? dijkstra.Body.Transactions.GetEnumerator() : default;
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
