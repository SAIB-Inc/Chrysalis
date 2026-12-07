using System.Buffers;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace Chrysalis.Codec.Serialization;

/// <summary>Continues a generated read or write on a new thread with a fresh stack when the current one has run low or been used up.</summary>
/// <remarks>
/// Generated codecs of types that contain themselves ask <see cref="ShouldHop"/> and then call this, so a value nested
/// thousands of levels deep is read and written, and a malformed one is reported, instead of ending the process. The calling thread waits for
/// the new one, so a validator or converter you supply for a nested value may run on a thread other than the caller's.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class CborFreshStackWire
{
    // The same budget on every platform: after the first hop macOS, Windows and Linux take the same sequence of hops.
    private const int StackBytes = 1_572_864;

    // A thread moves on after this much stack since its first guarded call. Reading forward costs about 1.2 to 1.7 KB a level,
    // but a malformed value is reported with one nested exception dispatch per level, about 14 KB each (measured on x64 Linux,
    // .NET 11), which the runtime's own 128 KB margin cannot hold: at 128 KB a malformed chain 5,460 deep crashed, at 96 KB it did not.
    private const int HopBytes = 49_152;

    // Where this thread's first guarded call stood, as a number; zero until there is one, and zero on every new thread.
    // A thread that is reused starts a later read from a different place: the value is then too far off and only adds a hop.
    [ThreadStatic]
    private static nint _first;

    /// <summary>Says whether generated code should continue on a fresh stack: the stack is running low, or this thread has used more than 48 KB since its first guarded call.</summary>
    /// <returns>True when the work should move to <see cref="Read{T}"/> or <see cref="Write{T}"/>.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool ShouldHop()
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            return true;
        }

        byte marker = 0;
        nint here = Unsafe.ByteOffset(ref Unsafe.NullRef<byte>(), ref marker);
        if (_first == 0 || here > _first)
        {
            _first = here;
            return false;
        }

        return _first - here > HopBytes;
    }

    /// <summary>Runs <paramref name="read"/> on a new thread and returns its result.</summary>
    /// <typeparam name="T">The type read.</typeparam>
    /// <param name="read">The generated reader to continue with.</param>
    /// <param name="data">The CBOR bytes to read.</param>
    /// <param name="bytesConsumed">The number of bytes <paramref name="read"/> consumed.</param>
    /// <returns>What <paramref name="read"/> returned.</returns>
    /// <remarks>An exception thrown by <paramref name="read"/> is rethrown as the same object; the read trial of the caller travels with the work.</remarks>
    public static T Read<T>(ReadWithConsumedHandler<T> read, ReadOnlyMemory<byte> data, out int bytesConsumed)
    {
        ArgumentNullException.ThrowIfNull(read);
        T result = default!;
        int consumed = 0;
        OnFreshStack(() => result = read(data, out consumed));
        bytesConsumed = consumed;
        return result;
    }

    /// <summary>Runs <paramref name="write"/> on a new thread.</summary>
    /// <typeparam name="T">The type written.</typeparam>
    /// <param name="write">The generated writer to continue with.</param>
    /// <param name="output">The buffer to write to.</param>
    /// <param name="value">The value to write.</param>
    public static void Write<T>(WriteHandler<T> write, IBufferWriter<byte> output, T value)
    {
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(output);
        OnFreshStack(() => write(output, value));
    }

    // A dedicated thread, joined: nested waits on pool threads could starve a small pool.
    private static void OnFreshStack(Action work)
    {
        // Reading the caller's trial is Begin then End; the pair leaves the caller as it was.
        CborReadTrial carried = CborError.BeginReadTrial();
        CborError.EndReadTrial(carried);
        CborReadTrial returned = default;
        ExceptionDispatchInfo? error = null;
        Thread thread = new(Run, StackBytes);
        thread.Start();
        thread.Join();
        CborError.EndReadTrial(returned);
        error?.Throw();

        void Run()
        {
            CborError.EndReadTrial(carried);
            try
            {
                work();
            }
            catch (Exception ex)
            {
                error = ExceptionDispatchInfo.Capture(ex);
            }
            finally
            {
                returned = CborError.BeginReadTrial();
            }
        }
    }
}
