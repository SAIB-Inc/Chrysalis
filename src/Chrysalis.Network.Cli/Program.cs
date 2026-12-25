using System.Diagnostics;
using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Network.Cbor.BlockFetch;
using Chrysalis.Network.Cbor.ChainSync;
using Chrysalis.Network.Cbor.Common;
using Chrysalis.Network.MiniProtocols;
using Chrysalis.Network.Multiplexer;
using SAIB.Cbor;

internal static class Program
{
    private const string DefaultHost = "127.0.0.1";
    private const int DefaultPort = 3001;
    private const ulong DefaultNetworkMagic = 2;
    private const int DefaultKeepAliveSeconds = 20;
    private const int LongestKeepAliveSeconds = 4_294_967; // a timer's longest period, 4,294,967,294 milliseconds, in whole seconds
    private const int DefaultBlockCount = 100;
    private const int DefaultPipelineDepth = 50;
    private const int BlockFetchBatch = 100; // headers collected then fetched per batch; matches Pallas bench default
    private static int _undecodable;

    internal sealed record Options(
        string Command,
        string? Socket,
        string Host,
        int Port,
        ulong NetworkMagic,
        int KeepAliveSeconds,
        int BlockCount,
        int PipelineDepth,
        bool HeadersOnly,
        bool SingleFetch,
        ulong? Slot,
        string? Hash
    );

    private static async Task<int> Main(string[] args)
    {
        if (!TryParseOptions(args, out Options options, out string? error))
        {
            if (!string.IsNullOrWhiteSpace(error))
            {
                await Console.Error.WriteLineAsync(error).ConfigureAwait(false);
            }

            PrintUsage();
            return 1;
        }

        using CancellationTokenSource cts = new();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        try
        {
            if (options.Socket is not null)
            {
                Console.WriteLine($"Connecting to {options.Socket} (N2C, magic {options.NetworkMagic})...");

                using NodeClient node = await NodeClient.OpenAsync(options.Socket, cts.Token).ConfigureAwait(false);
                await node.StartAsync(options.NetworkMagic).ConfigureAwait(false);

                Console.WriteLine("Connected.");

                return options.Command switch
                {
                    "CHAINSYNC" => await RunChainSyncN2C(node.ChainSync, cts.Token).ConfigureAwait(false),
                    "BLOCKFETCH" => throw new InvalidOperationException("BlockFetch is not available over N2C. Use N2N (--tcp-host/--tcp-port) instead."),
                    _ => throw new InvalidOperationException($"Unknown command: {options.Command}")
                };
            }

            Console.WriteLine($"Connecting to {options.Host}:{options.Port} (N2N, magic {options.NetworkMagic})...");

            using PeerClient peer = await PeerClient.OpenAsync(options.Host, options.Port, cts.Token).ConfigureAwait(false);
            await peer.StartAsync(options.NetworkMagic, TimeSpan.FromSeconds(options.KeepAliveSeconds)).ConfigureAwait(false);

            Console.WriteLine("Connected.");

            return options.Command switch
            {
                "CHAINSYNC" => await RunChainSyncN2N(peer, options.PipelineDepth, options.HeadersOnly, cts.Token).ConfigureAwait(false),
                "BLOCKFETCH" => await RunBlockFetch(peer, options, cts.Token).ConfigureAwait(false),
                _ => throw new InvalidOperationException($"Unknown command: {options.Command}")
            };
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return 0;
        }
    }

    #region ChainSync N2C

    private static async Task<int> RunChainSyncN2C(ChainSync chainSync, CancellationToken ct)
    {
        Console.WriteLine("Starting ChainSync from origin (N2C)...");

        ChainSyncMessage intersect = await chainSync.FindIntersectionAsync([Point.Origin], ct).ConfigureAwait(false);
        if (intersect is not MessageIntersectFound found)
        {
            Console.WriteLine("Failed to find intersection.");
            return 2;
        }
        Console.WriteLine($"Intersection found at {FormatPoint(found.Point)}");

        Stopwatch totalTimer = Stopwatch.StartNew();
        Stopwatch windowTimer = Stopwatch.StartNew();
        long totalBlocks = 0;
        int windowBlocks = 0;
        Era lastEra = Era.Byron;
        ulong lastSlot = 0;
        ulong lastBlockNumber = 0;
        Point tipPoint = Point.Origin;
        bool atTip = false;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                MessageNextResponse? response = await chainSync.NextRequestAsync(ct).ConfigureAwait(false);

                switch (response)
                {
                    case N2CMessageRollForward rollForward:
                        atTip = false;
                        totalBlocks++;
                        windowBlocks++;
                        tipPoint = rollForward.Tip.Point;
                        ExtractBlockInfo(rollForward, ref lastEra, ref lastSlot, ref lastBlockNumber);

                        if (windowTimer.Elapsed.TotalSeconds >= 3)
                        {
                            PrintProgress(totalTimer, windowTimer, totalBlocks, windowBlocks, lastSlot, lastBlockNumber, lastEra, tipPoint);
                            windowTimer.Restart();
                            windowBlocks = 0;
                        }
                        break;

                    case MessageRollBackward rollBackward:
                        atTip = false;
                        Console.WriteLine($"rollback to {FormatPoint(rollBackward.Point)}");
                        break;

                    case MessageAwaitReply:
                        if (!atTip)
                        {
                            PrintAtTip(totalTimer, totalBlocks, tipPoint);
                            atTip = true;
                        }
                        break;
                    default:
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }

        PrintStopped(totalTimer, totalBlocks);
        await TryDoneAsync(chainSync).ConfigureAwait(false);
        return 0;
    }

    #endregion

    #region ChainSync N2N

    internal static async Task<int> RunChainSyncN2N(PeerClient peer, int pipelineDepth, bool headersOnly, CancellationToken ct)
    {
        string mode = headersOnly ? "headers only" : "headers + BlockFetch + deser";
        Console.WriteLine($"Starting pipelined ChainSync from origin (N2N, pipeline depth {pipelineDepth}, {mode})...");

        ChainSyncMessage intersect = await peer.ChainSync.FindIntersectionAsync([Point.Origin], ct).ConfigureAwait(false);
        if (intersect is not MessageIntersectFound found)
        {
            Console.WriteLine("Failed to find intersection.");
            return 2;
        }
        Console.WriteLine($"Intersection found at {FormatPoint(found.Point)}");

        Stopwatch totalTimer = Stopwatch.StartNew();
        Stopwatch windowTimer = Stopwatch.StartNew();
        long totalBlocks = 0;
        long totalTxs = 0;
        int windowBlocks = 0;
        int windowTxs = 0;
        Era lastEra = Era.Byron;
        ulong lastSlot = 0;
        ulong lastBlockNumber = 0;
        Point tipPoint = Point.Origin;
        int maxPipelineDepth = Math.Max(1, pipelineDepth);
        ulong lastHeaderSlot = 0;
        bool tipBackoffLogged = false;
        int inFlight = 0;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                // Phase 1: Top the pipeline up to its depth with NextRequest messages
                int toSend = maxPipelineDepth;
                if (tipPoint is SpecificPoint tip && lastHeaderSlot > 0)
                {
                    ulong tipGap = tip.Slot > lastHeaderSlot ? tip.Slot - lastHeaderSlot : 0;
                    toSend = ComputeAdaptivePipelineDepth(maxPipelineDepth, tipGap);
                }

                toSend -= inFlight;
                if (toSend > 0)
                {
                    await peer.ChainSync.SendNextRequestBatchAsync(toSend, ct).ConfigureAwait(false);
                    inFlight += toSend;
                }

                // Phase 2: Drain all responses and collect header points
                List<Point> batch = [];
                bool reachedTip = false;

                while (inFlight > 0 && !ct.IsCancellationRequested)
                {
                    MessageNextResponse response = await peer.ChainSync.ReceiveNextResponseAsync(ct).ConfigureAwait(false);

                    switch (response)
                    {
                        case N2NMessageRollForward rollForward:
                            inFlight--;
                            tipPoint = rollForward.Tip.Point;
                            ExtractHeaderPoint(rollForward, out Point? headerPoint);
                            if (headerPoint is not null)
                            {
                                batch.Add(headerPoint);
                                if (headerPoint is SpecificPoint sp)
                                {
                                    lastHeaderSlot = sp.Slot;
                                }
                            }
                            else
                            {
                                Console.WriteLine($"  WARN: skipped unparseable header (payload {rollForward.Payload.Raw.Length} bytes)");
                            }
                            break;
                        case MessageRollBackward rollBackward:
                            inFlight--;
                            Console.WriteLine($"rollback to {FormatPoint(rollBackward.Point)}");
                            RollBack(batch, rollBackward.Point);
                            break;
                        case MessageAwaitReply:
                            reachedTip = true;
                            break;
                        default:
                            break;
                    }

                    if (reachedTip)
                    {
                        break;
                    }
                }

                if (headersOnly)
                {
                    // Headers-only mode: just count headers, no BlockFetch
                    totalBlocks += batch.Count;
                    windowBlocks += batch.Count;

                    if (batch.Count > 0)
                    {
                        Point last = batch[^1];
                        if (last is SpecificPoint sp)
                        {
                            lastSlot = sp.Slot;
                        }
                    }

                    if (windowTimer.Elapsed.TotalSeconds >= 3)
                    {
                        PrintProgress(totalTimer, windowTimer, totalBlocks, windowBlocks, lastSlot, lastBlockNumber, lastEra, tipPoint);
                        windowTimer.Restart();
                        windowBlocks = 0;
                    }
                }
                else if (batch.Count > 0)
                {
                    // Full mode: BlockFetch + deserialization
                    await peer.BlockFetch.RequestRangeAsync(batch[0], batch[^1], ct).ConfigureAwait(false);
                    await foreach (BlockFetchMessage msg in peer.BlockFetch.ReceiveBlockMessagesAsync(ct).ConfigureAwait(false))
                    {
                        if (msg is not BlockBody blockBody)
                        {
                            continue;
                        }

                        totalBlocks++;
                        windowBlocks++;

                        try
                        {
                            BlockWithEra block = blockBody.Body.Deserialize<BlockWithEra>();
                            if (block.Block is not null)
                            {
                                lastEra = block.Era;
                                lastSlot = block.Block.Slot;
                                lastBlockNumber = block.Block.Height;
                                int txCount = 0;
                                foreach (TransactionBody _ in block.Block.TransactionBodies)
                                {
                                    txCount++;
                                }
                                totalTxs += txCount;
                                windowTxs += txCount;
                            }
                        }
                        catch (Exception error) when (error is CborException or CborDecodeException or OverflowException)
                        {
                            // Skip blocks that fail to deserialize but keep streaming
                            _undecodable++;
                        }

                        if (windowTimer.Elapsed.TotalSeconds >= 3)
                        {
                            double tps = windowTxs / windowTimer.Elapsed.TotalSeconds;
                            PrintProgress(totalTimer, windowTimer, totalBlocks, windowBlocks, lastSlot, lastBlockNumber, lastEra, tipPoint,
                                $"{tps:F0} tx/s ({totalTxs} total)");
                            windowTimer.Restart();
                            windowBlocks = 0;
                            windowTxs = 0;
                        }
                    }
                }

                if (reachedTip)
                {
                    if (!tipBackoffLogged)
                    {
                        Console.WriteLine("at tip: reducing pipeline depth to 1");
                        tipBackoffLogged = true;
                    }

                    PrintAtTip(totalTimer, totalBlocks, tipPoint);
                    Console.WriteLine("awaiting new blocks...");
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }

        PrintStopped(totalTimer, totalBlocks);
        await TryDoneAsync(peer.ChainSync).ConfigureAwait(false);

        if (!headersOnly)
        {
            await TryDoneAsync(peer.BlockFetch).ConfigureAwait(false);
        }

        return 0;
    }

    private static int ComputeAdaptivePipelineDepth(int maxPipelineDepth, ulong tipGap)
    {
        int target = tipGap switch
        {
            0 => 1,
            <= 4 => 1,
            <= 20 => 2,
            <= 100 => 5,
            <= 500 => 20,
            <= 2_000 => 100,
            <= 10_000 => 500,
            <= 50_000 => 2_000,
            _ => maxPipelineDepth
        };

        return Math.Min(maxPipelineDepth, Math.Max(1, target));
    }

    #endregion

    #region BlockFetch

    internal static async Task<int> RunBlockFetch(PeerClient peer, Options options, CancellationToken ct)
    {
        Point startPoint = (options.Slot is not null && options.Hash is not null)
            ? Point.Specific(options.Slot.Value, BlockHash.Parse(options.Hash))
            : Point.Origin;

        string mode = options.SingleFetch ? "single" : "range";
        Console.WriteLine($"BlockFetch ({mode}): {options.BlockCount} blocks from {FormatPoint(startPoint)} (batch {BlockFetchBatch})...");

        ChainSyncMessage intersect = await peer.ChainSync.FindIntersectionAsync([startPoint], ct).ConfigureAwait(false);
        if (intersect is not MessageIntersectFound)
        {
            Console.WriteLine("Failed to find intersection.");
            return 2;
        }

        // Timer covers the whole collect+fetch loop (excludes connect + intersect), matching Pallas's total_timer.
        Stopwatch timer = Stopwatch.StartNew();
        Stopwatch windowTimer = Stopwatch.StartNew();
        int totalFetched = 0;
        int windowFetched = 0;
        Era lastEra = Era.Byron;
        ulong lastSlot = 0;
        ulong lastHeight = 0;
        bool atTip = false;

        void Record(BlockWithEra block)
        {
            totalFetched++;
            windowFetched++;

            if (block.Block is not null)
            {
                lastEra = block.Era;
                lastSlot = block.Block.Slot;
                lastHeight = block.Block.Height;
            }

            if (windowTimer.Elapsed.TotalSeconds >= 3)
            {
                double blkPerSec = windowFetched / windowTimer.Elapsed.TotalSeconds;
                Console.WriteLine(
                    $"[{timer.Elapsed:hh\\:mm\\:ss}] slot {lastSlot,10} block {lastHeight,8} [{lastEra,-10}] | " +
                    $"{blkPerSec,7:F1} blk/s | {totalFetched}/{options.BlockCount} fetched");
                windowTimer.Restart();
                windowFetched = 0;
            }
        }

        // Interleave header collection and block fetch in batches — identical structure to the Pallas
        // benchmark (collect a batch of header points via ChainSync, then fetch that batch). The only
        // difference between the modes is single (one RequestRange per block) vs range (one per batch).
        try
        {
            while (totalFetched < options.BlockCount && !atTip && !ct.IsCancellationRequested)
            {
                int target = Math.Min(BlockFetchBatch, options.BlockCount - totalFetched);
                List<Point> batch = [with(target)];

                while (batch.Count < target && !ct.IsCancellationRequested)
                {
                    MessageNextResponse? response = await peer.ChainSync.NextRequestAsync(ct).ConfigureAwait(false);
                    if (response is N2NMessageRollForward rollForward)
                    {
                        ExtractHeaderPoint(rollForward, out Point? headerPoint);
                        if (headerPoint is not null)
                        {
                            batch.Add(headerPoint);
                        }
                    }
                    else if (response is MessageRollBackward rollBackward)
                    {
                        RollBack(batch, rollBackward.Point);
                    }
                    else if (response is MessageAwaitReply)
                    {
                        atTip = true;
                        break;
                    }
                }

                if (batch.Count == 0)
                {
                    break;
                }

                if (options.SingleFetch)
                {
                    foreach (Point point in batch)
                    {
                        if (ct.IsCancellationRequested)
                        {
                            break;
                        }

                        BlockWithEra? block = await peer.BlockFetch.FetchSingleAsync<BlockWithEra>(point, ct).ConfigureAwait(false);
                        if (block is { } fetched)
                        {
                            Record(fetched);
                        }
                    }
                }
                else
                {
                    await foreach (BlockWithEra block in peer.BlockFetch.FetchRangeAsync<BlockWithEra>(batch[0], batch[^1], ct).ConfigureAwait(false))
                    {
                        Record(block);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }

        timer.Stop();
        Console.WriteLine();
        Console.WriteLine($"Fetched {totalFetched} blocks in {timer.Elapsed.TotalSeconds:F1}s ({totalFetched / timer.Elapsed.TotalSeconds:F1} blk/s)");
        Console.WriteLine($"Last: slot {lastSlot} block {lastHeight} [{lastEra}]");
        Console.WriteLine($"Undecodable headers and blocks skipped: {_undecodable}");

        await TryDoneAsync(peer.BlockFetch).ConfigureAwait(false);

        return 0;
    }

    private static void ExtractHeaderPoint(N2NMessageRollForward rollForward, out Point? point)
    {
        point = null;
        try
        {
            // N2N RollForward payload is [era, header]; decode era-aware (Byron through Conway) for its point.
            ChainSyncHeader header = ChainSyncHeader.Decode(rollForward.Payload.Raw);
            ChainPoint cp = header.ExtractPoint();
            point = Point.Specific(cp.Slot, new BlockHash(cp.Hash));
        }
        catch (Exception error) when (error is CborException or CborDecodeException or OverflowException)
        {
            // skip unparseable headers
            _undecodable++;
        }
    }

    // A rollback keeps the headers up to its point and drops the ones after it, by slot, which never falls along a chain
    // (a Byron epoch-boundary block can share its slot with the next block).
    private static void RollBack(List<Point> batch, Point point) =>
        _ = batch.RemoveAll(header => point is not SpecificPoint back || (header is SpecificPoint kept && kept.Slot > back.Slot));

    #endregion

    #region Formatting

    private static void ExtractBlockInfo(N2CMessageRollForward rollForward, ref Era era, ref ulong slot, ref ulong blockNumber)
    {
        try
        {
            BlockWithEra block = rollForward.Payload.Deserialize<BlockWithEra>();
            if (block.Block is null)
            {
                return;
            }
            era = block.Era;
            slot = block.Block.Slot;
            blockNumber = block.Block.Height;
        }
        catch (Exception error) when (error is CborException or CborDecodeException or OverflowException)
        {
            // keep previous era value
            _undecodable++;
        }
    }

    private static void PrintProgress(Stopwatch totalTimer, Stopwatch windowTimer, long totalBlocks, int windowBlocks,
        ulong slot, ulong blockNumber, Era era, Point tipPoint, string? extra = null)
    {
        double blkPerSec = windowBlocks / windowTimer.Elapsed.TotalSeconds;
        string line = $"[{totalTimer.Elapsed:hh\\:mm\\:ss}] slot {slot,10} block {blockNumber,8} [{era,-10}] | " +
            $"{blkPerSec,7:F1} blk/s | {totalBlocks} total | tip {FormatPoint(tipPoint)}";
        if (extra is not null)
        {
            line += $" | {extra}";
        }
        Console.WriteLine(line);
    }

    private static void PrintAtTip(Stopwatch totalTimer, long totalBlocks, Point tipPoint)
    {
        double totalSec = totalTimer.Elapsed.TotalSeconds;
        Console.WriteLine(
            $"[{totalTimer.Elapsed:hh\\:mm\\:ss}] at tip | {totalBlocks} blocks synced | " +
            $"{totalBlocks / totalSec:F1} avg blk/s | tip {FormatPoint(tipPoint)}");
    }

    private static void PrintStopped(Stopwatch totalTimer, long totalBlocks)
    {
        totalTimer.Stop();
        Console.WriteLine();
        Console.WriteLine($"Stopped after {totalBlocks} blocks in {totalTimer.Elapsed.TotalSeconds:F1}s ({totalBlocks / totalTimer.Elapsed.TotalSeconds:F1} avg blk/s)");
        Console.WriteLine($"Undecodable headers and blocks skipped: {_undecodable}");
    }

    private static async Task TryDoneAsync(ChainSync chainSync)
    {
        if (chainSync.HasAgency)
        {
            try { await chainSync.DoneAsync(CancellationToken.None).ConfigureAwait(false); }
            catch (InvalidOperationException) { /* Best-effort shutdown */ }
        }
    }

    private static async Task TryDoneAsync(BlockFetch blockFetch)
    {
        if (blockFetch.HasAgency)
        {
            try { await blockFetch.DoneAsync(CancellationToken.None).ConfigureAwait(false); }
            catch (InvalidOperationException) { /* Best-effort shutdown */ }
        }
    }

    private static string FormatPoint(Point point) => point switch
    {
        SpecificPoint sp => $"slot {sp.Slot} hash {sp.Hash}",
        _ => "origin"
    };

    #endregion

    #region Options parsing

    internal static bool TryParseOptions(string[] args, out Options options, out string? error)
    {
        options = default!;
        error = null;

        if (args.Any(arg => string.Equals(arg, "--help", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        // First positional arg is the command (default: chainsync)
        string command = "CHAINSYNC";
        int startIdx = 0;
        if (args.Length > 0 && !args[0].StartsWith("--", StringComparison.Ordinal))
        {
            command = args[0].ToUpperInvariant();
            startIdx = 1;
        }

        if (command is not "CHAINSYNC" and not "BLOCKFETCH")
        {
            error = $"Unknown command '{command}'. Use 'CHAINSYNC' or 'BLOCKFETCH'.";
            return false;
        }

        HashSet<string> flags = [with(StringComparer.OrdinalIgnoreCase)];
        Dictionary<string, string> map = [with(StringComparer.OrdinalIgnoreCase)];
        HashSet<string> booleanFlags = [with(StringComparer.OrdinalIgnoreCase), "headers-only", "single"];

        for (int i = startIdx; i < args.Length; i++)
        {
            string arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                error = $"Unknown argument '{arg}'.";
                return false;
            }

            string key = arg[2..];
            if (string.IsNullOrWhiteSpace(key))
            {
                error = "Invalid argument format.";
                return false;
            }

            if (booleanFlags.Contains(key))
            {
                _ = flags.Add(key);
                continue;
            }

            if (i + 1 >= args.Length)
            {
                error = $"Missing value for '{arg}'.";
                return false;
            }

            map[key] = args[i + 1];
            i++;
        }

        string? socket = GetValue(map, "socket") ?? GetEnv("SOCKET");
        string host = GetValue(map, "tcp-host") ?? GetEnv("TcpHost", "HOST") ?? DefaultHost;
        int port = ParseInt(GetValue(map, "tcp-port") ?? GetEnv("TcpPort", "PORT"), DefaultPort, "port", ref error);
        ulong magic = ParseUlong(GetValue(map, "magic") ?? GetEnv("NetworkMagic", "NETWORK_MAGIC"), DefaultNetworkMagic, "network magic", ref error);
        int keepAlive = ParseInt(
            GetValue(map, "keepalive") ?? GetEnv("KeepAliveIntervalSeconds", "KEEPALIVE_INTERVAL_SECONDS"),
            DefaultKeepAliveSeconds, "keepalive seconds", ref error);
        if (keepAlive is < 1 or > LongestKeepAliveSeconds)
        {
            error = $"Invalid keepalive seconds value '{keepAlive}'. It must be from 1 to {LongestKeepAliveSeconds}.";
        }
        int blockCount = ParseInt(
            GetValue(map, "blocks") ?? GetEnv("BLOCKS"),
            DefaultBlockCount, "block count", ref error);
        int pipelineDepth = ParseInt(GetValue(map, "pipeline"), DefaultPipelineDepth, "pipeline depth", ref error);
        if (pipelineDepth > ChainSync.MaxNextRequestBatch)
        {
            error = $"Invalid pipeline depth value '{pipelineDepth}'. The maximum is {ChainSync.MaxNextRequestBatch}.";
        }
        bool headersOnly = flags.Contains("headers-only");
        bool singleFetch = flags.Contains("single");

        ulong? slot = null;
        string? hash = null;

        if (map.TryGetValue("slot", out string? slotStr))
        {
            if (!ulong.TryParse(slotStr, out ulong parsedSlot))
            {
                error = $"Invalid slot value '{slotStr}'.";
                return false;
            }
            slot = parsedSlot;
        }

        hash = GetValue(map, "hash");

        if ((slot is null) != (hash is null))
        {
            error = "Options '--slot' and '--hash' go together.";
        }

        if (!string.IsNullOrWhiteSpace(error))
        {
            return false;
        }

        options = new Options(command, socket, host, port, magic, keepAlive, blockCount, pipelineDepth, headersOnly, singleFetch, slot, hash);
        return true;
    }

    private static string? GetValue(Dictionary<string, string> map, string key) => map.TryGetValue(key, out string? value) ? value : null;

    private static string? GetEnv(params string[] names)
    {
        foreach (string name in names)
        {
            string? value = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }
        return null;
    }

    private static int ParseInt(string? value, int fallback, string label, ref string? error)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        if (!int.TryParse(value, out int parsed))
        {
            error = $"Invalid {label} value '{value}'.";
            return fallback;
        }
        return parsed;
    }

    private static ulong ParseUlong(string? value, ulong fallback, string label, ref string? error)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        if (!ulong.TryParse(value, out ulong parsed))
        {
            error = $"Invalid {label} value '{value}'.";
            return fallback;
        }
        return parsed;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("Usage:");
        Console.WriteLine("  dotnet run --project src/Chrysalis.Network.Cli -- <command> [options]");
        Console.WriteLine();
        Console.WriteLine("Commands:");
        Console.WriteLine("  chainsync    Sync headers + fetch blocks from origin (default)");
        Console.WriteLine("  blockfetch   Fetch N blocks via ChainSync + BlockFetch (N2N only)");
        Console.WriteLine();
        Console.WriteLine("Connection (pick one):");
        Console.WriteLine("  --socket <path>              N2C Unix socket path (SOCKET env)");
        Console.WriteLine("  --tcp-host <host>            N2N TCP host (TcpHost / HOST, default 127.0.0.1)");
        Console.WriteLine("  --tcp-port <port>            N2N TCP port (TcpPort / PORT, default 3001)");
        Console.WriteLine();
        Console.WriteLine("Common options:");
        Console.WriteLine("  --magic <magic>              NetworkMagic / NETWORK_MAGIC (default 2)");
        Console.WriteLine("  --keepalive <seconds>        KeepAliveIntervalSeconds (default 20, N2N only; well below 97, after which a cardano-node ends the connection)");
        Console.WriteLine("  --slot <slot>                Start slot, needs --hash (default: origin, blockfetch only)");
        Console.WriteLine("  --hash <hex>                 Start block hash (hex-encoded, blockfetch only)");
        Console.WriteLine("  --blocks <count>             Number of blocks to fetch (default 100, blockfetch only)");
        Console.WriteLine($"  --pipeline <depth>           Pipeline depth for N2N chainsync (default 50, at most {ChainSync.MaxNextRequestBatch})");
        Console.WriteLine("  --headers-only               Skip BlockFetch, count headers only (N2N chainsync)");
        Console.WriteLine("  --single                     Fetch one block per request, not one range per batch (blockfetch only)");
        Console.WriteLine();
        Console.WriteLine("Examples:");
        Console.WriteLine("  dotnet run -- chainsync --socket /path/to/node.socket");
        Console.WriteLine("  dotnet run -- chainsync --tcp-host 127.0.0.1 --tcp-port 3001");
        Console.WriteLine("  dotnet run -- blockfetch --blocks 500 --slot 12345 --hash abcdef...");
    }

    #endregion
}
