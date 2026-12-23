namespace Chrysalis.Codec.Serialization.Utils;

// A byte array compares by reference and a ReadOnlyMemory<byte> by buffer and range; as map keys they compare by
// their bytes. Every other key compares by its own equality: the ledger ids by the values they hold.
internal static class LedgerKeyComparers
{
    internal static IEqualityComparer<TKey> For<TKey>() where TKey : notnull => Cache<TKey>.Instance;

    private static int Hash(ReadOnlyMemory<byte> value) => ReadOnlyMemoryComparer.Instance.GetHashCode(value);

    private sealed class ByteArrayComparer : IEqualityComparer<byte[]>
    {
        internal static readonly ByteArrayComparer Instance = new();

        public bool Equals(byte[]? x, byte[]? y) =>
            ReferenceEquals(x, y) || (x is not null && y is not null && ReadOnlyMemoryComparer.Instance.Equals(x, y));

        public int GetHashCode(byte[] obj) => obj is null ? 0 : Hash(obj);
    }

    private static class Cache<TKey> where TKey : notnull
    {
        internal static readonly IEqualityComparer<TKey> Instance = Resolve();

        private static IEqualityComparer<TKey> Resolve() => typeof(TKey) switch
        {
            Type t when t == typeof(ReadOnlyMemory<byte>) => (IEqualityComparer<TKey>)(object)ReadOnlyMemoryComparer.Instance,
            Type t when t == typeof(byte[]) => (IEqualityComparer<TKey>)(object)ByteArrayComparer.Instance,
            _ => EqualityComparer<TKey>.Default
        };
    }
}
