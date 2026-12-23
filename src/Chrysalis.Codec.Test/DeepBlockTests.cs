using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;

namespace Chrysalis.Codec.Test;

// Two deeply nested values, each beside a three-level control: 16,053 singleton metadata lists around unsigned 0, and
// 5,383 ScriptAll([child]) wrappers around one tag-0 pubkey script. Each case runs in its own child process (this
// executable, filtered to DeepBlockChild) on a default-size secondary thread and leaves a marker after loading and after each
// phase, so the parent can tell where a failure, stack overflow or timeout stopped.
public class DeepBlockTests(ITestOutputHelper output)
{
    private const string CaseVariable = "CHRYSALIS_DEEP_BLOCK_CASE";
    private const string MarkerVariable = "CHRYSALIS_DEEP_BLOCK_MARKERS";
    private static readonly TimeSpan ChildTimeout = TimeSpan.FromMinutes(5);
    private static readonly string KeyHashHex = new('1', 56);

    private static readonly Shape<TransactionMetadatum> MetadataLists = new(
        Depth: 16_053,
        Overhead: 1,
        Leaf: static leaf => leaf is MetadatumIntUlong { Value: 0 },
        Children: static node => node is MetadatumList list ? list.Value : [],
        Wrap: static child => MetadatumList.Create([child]),
        FreshLeaf: static leaf => leaf switch
        {
            MetadatumIntUlong value => MetadatumIntUlong.Create(value.Value),
            MetadatumText value => MetadatumText.Create(value.Value),
            _ => throw new InvalidOperationException($"Unexpected metadata leaf head {leaf.Raw.Span[0]:x2}."),
        });

    private static readonly Shape<NativeScript> ScriptAllWrappers = new(
        Depth: 5_383,
        Overhead: 3,
        Leaf: Key(KeyHashHex),
        Children: static node => node is ScriptAll ? node.Scripts : [],
        Wrap: static child => ScriptAll.Create(CborList.Create([child])),
        FreshLeaf: static leaf => leaf is ScriptPubKey key
            ? ScriptPubKey.Create(key.KeyHash)
            : throw new InvalidOperationException($"Unexpected native script leaf head {leaf.Raw.Span[0]:x2}."));

    [Theory]
    [InlineData("metadata-deep")]
    [InlineData("native-deep")]
    public Task DeepBlockPassesEachPhaseInItsOwnProcess(string name) => ExpectAsync(name);

    [Theory]
    [InlineData("metadata-control")]
    [InlineData("native-control")]
    public Task ShallowControlPassesTheSamePhases(string name) => ExpectAsync(name);

    // The child entry point: only the parent cases above run it, with -explicit only and their environment.
    [Fact(Explicit = true)]
    [Trait("Category", "Integration")]
    public void DeepBlockChild()
    {
        string markers = Environment.GetEnvironmentVariable(MarkerVariable) ?? throw new InvalidOperationException("Run by the deep-block parent cases only.");
        string name = Environment.GetEnvironmentVariable(CaseVariable) ?? throw new InvalidOperationException("Run by the deep-block parent cases only.");
        void Mark(string text) => File.AppendAllText(markers, text + Environment.NewLine);

        Mark($"started {name}");
        ExceptionDispatchInfo? error = null;
        Thread thread = new(() =>
        {
            try
            {
                Check(name, Mark);
            }
            catch (Exception ex)
            {
                string text = ex.ToString().ReplaceLineEndings(" / ");
                Mark($"failed: {text[..Math.Min(text.Length, 4000)]}");
                error = ExceptionDispatchInfo.Capture(ex);
            }
        });
        thread.Start();
        thread.Join();
        error?.Throw();
    }

    private static void Check(string name, Action<string> mark)
    {
        switch (name)
        {
            case "metadata-control":
                Run(MetadataLists with { Depth = 3, Leaf = static leaf => leaf is MetadatumText { Value: "abc" } }, Convert.FromHexString("81818163616263"));
                break;
            case "metadata-deep":
                Run(MetadataLists, [.. Enumerable.Repeat((byte)0x81, MetadataLists.Depth), 0x00]);
                break;
            case "native-control":
                Run(ScriptAllWrappers with { Depth = 3 }, Convert.FromHexString("8201818201818201818200581c" + KeyHashHex));
                break;
            case "native-deep":
                Run(ScriptAllWrappers, Convert.FromHexString(string.Concat(Enumerable.Repeat("820181", ScriptAllWrappers.Depth)) + "8200581c" + KeyHashHex));
                break;
            default:
                throw new InvalidOperationException($"Unknown deep-block case {name}.");
        }

        void Run<T>(Shape<T> shape, byte[] bytes) where T : ICborType
        {
            mark($"loaded {bytes.Length} bytes");
            Phases(shape, bytes, mark);
        }
    }

    private static Func<NativeScript, bool> Key(string hash) =>
        leaf => leaf is ScriptPubKey { Tag: 0 } key && Convert.ToHexString(key.KeyHash.AsSpan()) == hash;

    private static void Phases<T>(Shape<T> shape, byte[] bytes, Action<string> mark) where T : ICborType
    {
        // (1) the normal read path and an explicit-stack walk of the nested value.
        Stopwatch clock = Stopwatch.StartNew();
        T value = CborSerializer.Deserialize<T>(bytes, out int consumed);
        Assert.Equal(bytes.Length, consumed);
        _ = CborSerializer.Deserialize<T>(value.Raw, out int valueConsumed);
        Assert.Equal(value.Raw.Length, valueConsumed);
        T leaf = Walk(value, shape);
        mark($"passed phase 1: read {consumed} bytes; value {value.Raw.Length} bytes, depth {shape.Depth}, leaf {Convert.ToHexString(leaf.Raw.Span)}; {clock.ElapsedMilliseconds} ms");

        // (2) the original serialization, byte for byte.
        clock.Restart();
        Assert.Equal(bytes, CborSerializer.Serialize(value));
        mark($"passed phase 2: {bytes.Length} bytes written back identical; {clock.ElapsedMilliseconds} ms");

        // (3) a fresh copy built with Create (not the preserved raw bytes), written and read back to the same depth and leaf.
        clock.Restart();
        T fresh = shape.FreshLeaf(leaf);
        for (int level = 0; level < shape.Depth; level++)
        {
            fresh = shape.Wrap(fresh);
        }

        byte[] written = CborSerializer.Serialize(fresh);
        T reread = CborSerializer.Deserialize<T>(written, out consumed);
        Assert.Equal(written.Length, consumed);
        _ = Walk(reread, shape);
        mark($"passed phase 3: fresh value {written.Length} bytes, depth {shape.Depth}, same leaf (bytes as the original value: {written.AsSpan().SequenceEqual(value.Raw.Span)}); {clock.ElapsedMilliseconds} ms");
    }

    // Explicit stack, no recursion: every branch is the expected kind with one child and its own head adds Overhead
    // bytes; the depth and the typed leaf and value are the independently known ones.
    private static T Walk<T>(T root, Shape<T> shape) where T : ICborType
    {
        Stack<(T Node, int Depth)> pending = new();
        pending.Push((root, 0));
        while (pending.Count > 0)
        {
            (T node, int depth) = pending.Pop();
            T[] children = [.. shape.Children(node)];
            if (children.Length == 0)
            {
                Assert.Equal(shape.Depth, depth);
                Assert.True(shape.Leaf(node), $"Unexpected leaf {Convert.ToHexString(node.Raw.Span)}.");
                return node;
            }

            T child = Assert.Single(children);
            Assert.Equal(shape.Overhead, node.Raw.Length - child.Raw.Length);
            pending.Push((child, depth + 1));
        }

        throw new UnreachableException();
    }

    private async Task ExpectAsync(string name)
    {
        string markers = Path.GetTempFileName();
        try
        {
            string outcome = await RunChildAsync(name, markers);
            output.WriteLine($"{name}: {outcome}");
            Assert.True(outcome.StartsWith("passed:", StringComparison.Ordinal), $"{name}: {outcome}");
        }
        finally
        {
            File.Delete(markers);
        }
    }

    // Outcome, in this order: timeout; setup (launch failed, or the child stopped before its input loaded); assertion
    // failure in phase N; stack overflow in phase N (abnormal exit with the runtime's diagnostic on stderr); passed;
    // host failure after phase 3; or a crash in phase N without a failure marker.
    private static async Task<string> RunChildAsync(string name, string markers)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        string host = Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet"
            ? Environment.ProcessPath!
            : Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
        using Process child = new()
        {
            StartInfo = new(host)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                ArgumentList = { typeof(DeepBlockTests).Assembly.Location, "-method", $"{typeof(DeepBlockTests).FullName}.{nameof(DeepBlockChild)}", "-explicit", "only" },
                Environment = { [CaseVariable] = name, [MarkerVariable] = markers },
            },
        };
        try
        {
            _ = child.Start();
        }
        catch (Win32Exception error)
        {
            return $"setup: launch of {host} failed: {error.Message}";
        }

        Task<string> stdout = child.StandardOutput.ReadToEndAsync(token);
        Task<string> stderr = child.StandardError.ReadToEndAsync(token);
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(ChildTimeout);
        bool timedOut = false;
        try
        {
            await child.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            child.Kill(entireProcessTree: true);
            await child.WaitForExitAsync(token);
            timedOut = true;
        }

        string[] lines = await File.ReadAllLinesAsync(markers, token);
        string trail = string.Join(" | ", lines);
        int passed = lines.Count(static line => line.StartsWith("passed phase", StringComparison.Ordinal));
        bool loaded = lines.Any(static line => line.StartsWith("loaded", StringComparison.Ordinal));
        string stage = !loaded ? "setup" : passed < 3 ? $"phase {passed + 1}" : "after phase 3";
        string errors = await stderr;
        string text = errors + await stdout;
        string tail = text[^Math.Min(text.Length, 1500)..].ReplaceLineEndings(" / ");
        string[] overflow = [.. errors.Split('\n').SkipWhile(static line => !line.StartsWith("Stack overflow", StringComparison.Ordinal)).Take(16)];
        return timedOut ? $"timeout after {ChildTimeout} in {stage}: {trail}"
            : !loaded ? $"setup: the child stopped before its input loaded (exit {child.ExitCode}): {trail} | {tail}"
            : lines.Any(static line => line.StartsWith("failed:", StringComparison.Ordinal)) ? $"assertion failure in {stage} (exit {child.ExitCode}): {trail}"
            : passed < 3 && child.ExitCode != 0 && overflow.Length > 0 ? $"stack overflow in {stage} (exit {child.ExitCode}): {string.Join(" / ", overflow)} | {trail}"
            : passed == 3 && child.ExitCode == 0 ? $"passed: {trail}"
            : passed == 3 ? $"host failure after phase 3 (exit {child.ExitCode}): {trail} | {tail}"
            : $"crashed in {stage} (exit {child.ExitCode}) without a failure marker: {trail} | {tail}";
    }

    private sealed record Shape<T>(int Depth, int Overhead, Func<T, bool> Leaf, Func<T, IEnumerable<T>> Children, Func<T, T> Wrap, Func<T, T> FreshLeaf)
        where T : ICborType;
}
