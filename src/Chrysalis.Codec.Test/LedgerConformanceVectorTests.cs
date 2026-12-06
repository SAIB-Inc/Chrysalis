using System.Formats.Tar;
using System.IO.Compression;
using System.Text.Json;
using Chrysalis.Codec.Extensions.Cardano.Core.Transaction;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;

namespace Chrysalis.Codec.Test;

/// <summary>
/// The cardano-blueprint ledger conformance vectors, pinned by <c>src/Chrysalis.Plutus.Test/conformance-ledger.json</c>
/// and fetched by <c>src/Chrysalis.Plutus.Test/fetch_conformance.py</c>. Stateless checks only: the set, decoding, ids and parameter files.
/// </summary>
public sealed class LedgerConformanceVectorTests
{
    private const string Dump = "eras/conway/impl/dump/";
    private const string ParameterFolder = "pparams-by-hash";
    private static readonly Lazy<Corpus> Archive = new(Load);

    [Fact]
    public void TheArchiveIsThePinnedSet()
    {
        Corpus corpus = Archive.Value;
        Assert.Equal(Count(corpus, "vectors"), corpus.Vectors.Length);
        Assert.Equal(Count(corpus, "scenarios"), corpus.Vectors.Select(vector => vector.Folder).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(Count(corpus, "parameters"), corpus.Parameters.Length);
        Assert.All(corpus.Vectors, vector => Assert.Equal(vector.Folder, vector.TestState));
        Assert.All(corpus.Vectors, vector => Assert.Equal(vector.Success, vector.NewState is not null));
        Assert.Equal(Count(corpus, "accepted"), corpus.Vectors.Count(vector => vector.Success));
    }

    [Fact]
    public void EveryTransactionDecodesAsConway()
    {
        List<string> errors = [];
        foreach (Vector vector in Archive.Value.Vectors)
        {
            try
            {
                Transaction transaction = Transaction.Read(vector.Cbor, Era.Conway, out int consumed);
                if (transaction is not PostMaryTransaction || consumed != vector.Cbor.Length)
                {
                    errors.Add($"{vector.Name}: decoded {transaction.Value!.GetType().Name}, consumed {consumed} of {vector.Cbor.Length} bytes");
                }
            }
            catch (CborDecodeException error)
            {
                errors.Add($"{vector.Name}: {error.Message}");
            }
        }

        Assert.True(errors.Count == 0, string.Join('\n', errors));
    }

    [Fact]
    public void AcceptedTransactionsKeyTheirOutputsByTheirId()
    {
        // The ledger keys each output by its 34-byte compact input: 0x5822, the transaction id, then the index as two little-endian bytes.
        Corpus corpus = Archive.Value;
        List<string> errors = [];
        int checkedCount = 0;
        foreach (Vector vector in corpus.Vectors.Where(candidate => candidate.Success))
        {
            PostMaryTransaction transaction = Assert.IsType<PostMaryTransaction>(Transaction.Read(vector.Cbor, Era.Conway).Value);
            if (!transaction.IsValid)
            {
                continue;
            }

            checkedCount++;
            string id = transaction.Body.Hash();
            int count = transaction.Body.Outputs().Count();
            for (int index = 0; index < count; index++)
            {
                if (!vector.NewState!.Contains($"5822{id}{index & 0xFF:X2}{index >> 8:X2}", StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"{vector.Name}: output {index} is not keyed by transaction id {id}");
                }
            }
        }

        Assert.True(errors.Count == 0, string.Join('\n', errors));
        Assert.Equal(Count(corpus, "acceptedValid"), checkedCount);
    }

    [Fact]
    public void EveryParameterFileIsNamedByItsHashAndDecodes()
    {
        foreach ((string name, byte[] bytes) in Archive.Value.Parameters)
        {
            Assert.Equal(name, FreshReencodeTests.Sha(bytes), ignoreCase: true);
            _ = CborSerializer.Deserialize<ProtocolParams>(bytes, out int consumed);
            Assert.True(consumed == bytes.Length, $"Parameter file {name} consumed {consumed} of {bytes.Length} bytes.");
        }
    }

    private static int Count(Corpus corpus, string name) => corpus.Pin.GetProperty(name).GetInt32();

    private static Corpus Load()
    {
        string folder = Path.Combine(FreshReencodeTests.RepositoryRoot(), "src", "Chrysalis.Plutus.Test");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "conformance-ledger.json")), new JsonDocumentOptions { AllowDuplicateProperties = false });
        JsonElement pin = document.RootElement.Clone();
        JsonElement tree = pin.GetProperty("tree");
        string path = Path.Combine(folder, "plutus-conformance", tree.GetProperty("id").GetString()!,
            tree.GetProperty("path").GetString()!.Replace('/', Path.DirectorySeparatorChar), pin.GetProperty("archive").GetString()!);
        if (!File.Exists(path))
        {
            Assert.Fail($"Missing ledger conformance vectors at '{path}'; run src/Chrysalis.Plutus.Test/fetch_conformance.py");
        }

        using MemoryStream compressed = new(FreshReencodeTests.Verified(path, pin.GetProperty("archiveSha256").GetString()!));
        using GZipStream gzip = new(compressed, CompressionMode.Decompress);
        using TarReader tar = new(gzip);
        List<Vector> vectors = [];
        List<(string Name, byte[] Bytes)> parameters = [];
        for (TarEntry? entry = tar.GetNextEntry(); entry is not null; entry = tar.GetNextEntry())
        {
            if (entry.EntryType == TarEntryType.Directory)
            {
                continue;
            }

            string[] parts = entry.Name.StartsWith(Dump, StringComparison.Ordinal) ? entry.Name[Dump.Length..].Split('/') : [];
            Assert.True(entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile && parts.Length == 2 && entry.DataStream is not null,
                $"Unexpected archive entry '{entry.Name}' ({entry.EntryType}).");
            if (parts[0] == ParameterFolder)
            {
                using MemoryStream bytes = new();
                entry.DataStream!.CopyTo(bytes);
                parameters.Add((parts[1], bytes.ToArray()));
                continue;
            }

            using JsonDocument vector = JsonDocument.Parse(entry.DataStream!);
            JsonElement root = vector.RootElement;
            bool success = root.GetProperty("success").GetBoolean();
            vectors.Add(new Vector(parts[0], parts[1], root.GetProperty("testState").GetString()!, success,
                Convert.FromHexString(root.GetProperty("cbor").GetString()!),
                root.TryGetProperty("newLedgerState", out JsonElement state) ? state.GetString() : null));
        }

        return new Corpus(pin, [.. vectors], [.. parameters]);
    }

    private sealed record Corpus(JsonElement Pin, Vector[] Vectors, (string Name, byte[] Bytes)[] Parameters);

    private sealed record Vector(string Folder, string Number, string TestState, bool Success, byte[] Cbor, string? NewState)
    {
        public string Name => $"{Folder}/{Number}";
    }
}
