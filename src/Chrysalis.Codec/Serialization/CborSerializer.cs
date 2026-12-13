using System.Buffers;
using System.Runtime.CompilerServices;
using SAIB.Cbor;
using SAIB.Cbor.Serialization;
using SAIB.Cbor.Util;

namespace Chrysalis.Codec.Serialization;

/// <summary>Serializes and deserializes CBOR values with typed codec errors.</summary>
/// <remarks>
/// Codec failures through this facade are <see cref="CborDecodeException"/> or
/// <see cref="CborValidationException"/>. A generated Read method called directly can
/// still throw <see cref="CborException"/>, whose Offset is available since SAIB.Cbor 3.2.0.
/// Cancellation and resource exhaustion are not converted into codec errors.
/// Definite byte strings borrow the input. Keep its backing storage valid and unmodified while using the result, including as a map key.
/// Retaining even a small slice keeps the backing storage alive; call <c>ToArray()</c> to retain the bytes independently.
/// Indefinite byte strings are joined into owned storage.
/// </remarks>
public static class CborSerializer
{
    [ThreadStatic]
    private static CountingBufferWriter? _lengthOutput;

    /// <summary>Gets or sets the depth limit for Deserialize and Transaction.Read calls in this process; 0 means no limit.</summary>
    /// <remarks>
    /// Set once at start-up. Each array, map, tag and indefinite string counts as one level.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public static int MaxDepth
    {
        get;
        set => field = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <summary>Gets the encoded byte length without retaining a new encoding.</summary>
    /// <remarks>
    /// Preserved bytes are counted directly, without invoking the writer or its callbacks.
    /// Otherwise this runs the generated writer once, including any serialization callbacks;
    /// querying the length and then serializing runs those callbacks twice. Use this path for
    /// callback-bearing values only when that is acceptable. Non-nested queries add no
    /// allocation beyond the value's own writer once this thread's sink and dispatch are warm.
    /// An open-generic long field uses typed <see cref="CborCodecCache"/> dispatch without
    /// boxing. Built values used by the fee path preserve their bytes and
    /// bypass that writer path. A thread's first query, a larger scratch span, or a nested
    /// query may allocate; simultaneously active queries always use separate sinks.
    /// </remarks>
    public static long GetEncodedLength<T>(T value) where T : ICborType
    {
        try
        {
            if (value.Raw.Length > 0)
            {
                return value.Raw.Length;
            }

            CountingBufferWriter output = _lengthOutput ?? new();
            _lengthOutput = null;
            try
            {
                output.Reset();
                GenericSerializationUtil.Write(output, value);
                return output.WrittenCount;
            }
            finally
            {
                _lengthOutput = output;
            }
        }
        catch (Exception error) when (error is not CborDecodeException && CborError.IsDecodeFailure(error))
        {
            throw CborError.Validation(-1, typeof(T).FullName!, "serializable value", error.Message, error);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte[] Serialize<T>(T value) where T : ICborType
    {
        try
        {
            if (value.Raw.Length > 0)
            {
                return value.Raw.ToArray();
            }

            ArrayBufferWriter<byte> output = new();
            GenericSerializationUtil.Write(output, value);
            return output.WrittenSpan.ToArray();
        }
        catch (Exception error) when (error is not CborDecodeException && CborError.IsDecodeFailure(error))
        {
            throw CborError.Validation(-1, typeof(T).FullName!, "serializable value", error.Message, error);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ReadOnlyMemory<byte> SerializeToMemory<T>(T value) where T : ICborType
    {
        try
        {
            if (value.Raw.Length > 0)
            {
                return value.Raw;
            }

            ArrayBufferWriter<byte> output = new();
            GenericSerializationUtil.Write(output, value);
            return output.WrittenMemory;
        }
        catch (Exception error) when (error is not CborDecodeException && CborError.IsDecodeFailure(error))
        {
            throw CborError.Validation(-1, typeof(T).FullName!, "serializable value", error.Message, error);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T Deserialize<T>(ReadOnlyMemory<byte> data)
    {
        try
        {
            int maxDepth = MaxDepth;
            if (maxDepth != 0)
            {
                CheckDepth(data, maxDepth, typeof(T).FullName!);
            }

            T? result = GenericSerializationUtil.Read<T>(data);
            return result ?? throw CborError.Decode(data, 0, typeof(T).FullName!, "non-null decoded value", "null");
        }
        catch (Exception error) when (error is not CborDecodeException && CborError.IsDecodeFailure(error))
        {
            throw CborError.Wrap(error, data, typeof(T).FullName!, CborError.Expected(typeof(T)));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T Deserialize<T>(ReadOnlyMemory<byte> data, out int bytesConsumed)
    {
        try
        {
            int maxDepth = MaxDepth;
            if (maxDepth != 0)
            {
                CheckDepth(data, maxDepth, typeof(T).FullName!);
            }

            T? result = GenericSerializationUtil.ReadAnyWithConsumed<T>(data, out bytesConsumed);
            return result ?? throw CborError.Decode(data, 0, typeof(T).FullName!, "non-null decoded value", "null");
        }
        catch (Exception error) when (error is not CborDecodeException && CborError.IsDecodeFailure(error))
        {
            throw CborError.Wrap(error, data, typeof(T).FullName!, CborError.Expected(typeof(T)));
        }
    }

    /// <summary>Pre-walks one item, preserving SAIB's offset and cause if it cannot be skipped.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void CheckDepth(ReadOnlyMemory<byte> data, int maxDepth, string typePath)
    {
        try
        {
            CborReader reader = new(data.Span);
            reader.SkipDataItem(maxDepth);
        }
        catch (CborException error)
        {
            throw CborError.Wrap(error, data, typePath, $"well-formed item at most {maxDepth} levels deep");
        }
    }
}
