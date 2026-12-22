using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Xunit;

namespace Chrysalis.Plutus.Test;

internal static class ChildProcess
{
    internal static async Task RunAsync(Type owner, string child)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        string proof = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        string host = Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet"
            ? Environment.ProcessPath!
            : Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
        using Process process = new()
        {
            StartInfo = new(host)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                ArgumentList = { owner.Assembly.Location, "-method", $"{owner.FullName}.{child}", "-explicit", "only" },
                Environment = { ["CHRYSALIS_PLUTUS_CHILD_PROOF"] = proof },
            },
        };
        _ = process.Start();
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(token);
        Task<string> stderr = process.StandardError.ReadToEndAsync(token);
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromMinutes(5));
        bool timedOut = false;
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(token);
            timedOut = true;
        }

        string errors = await stderr;
        string text = errors + await stdout;
        string tail = text[^Math.Min(text.Length, 1500)..].ReplaceLineEndings(" / ");
        bool written = File.Exists(proof);
        File.Delete(proof);
        if (timedOut)
        {
            Assert.Fail($"{child} did not finish in 5 minutes on a 1 MiB stack; its output tail: {tail}");
        }

        Assert.True(process.ExitCode == 0 && written, $"{child} on a 1 MiB stack: exit {process.ExitCode}, proof file {(written ? "written" : "missing")}; output tail: {tail}");
    }

    internal static void OnOneMegabyteStack(Action body)
    {
        string proof = Environment.GetEnvironmentVariable("CHRYSALIS_PLUTUS_CHILD_PROOF")
            ?? throw new InvalidOperationException("Run only through ChildProcess.RunAsync; run its parent fact instead.");
        ExceptionDispatchInfo? error = null;
        void Run()
        {
            try
            {
                body();
            }
            catch (Exception ex)
            {
                error = ExceptionDispatchInfo.Capture(ex);
            }
        }

        Thread thread = new(Run, 1024 * 1024);
        thread.Start();
        thread.Join();
        error?.Throw();
        File.WriteAllText(proof, "ok");
    }
}
