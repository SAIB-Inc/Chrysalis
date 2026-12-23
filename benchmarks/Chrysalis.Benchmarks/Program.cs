using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Running;
using BenchmarkDotNet.Toolchains.InProcess.Emit;
using Perfolizer.Horology;

namespace Chrysalis.Benchmarks;

internal static class Program
{
    // "quick" as the first argument runs the chosen suites in-process and briefly: it shows that they run and is not a measurement.
    private static int Main(string[] args)
    {
        bool quick = args.Length > 0 && args[0] == "quick";
        ManualConfig config = DefaultConfig.Instance.WithOption(ConfigOptions.DisableParallelBuild, true);
        if (quick)
        {
            _ = config.AddJob(Job.ShortRun.WithToolchain(InProcessEmitToolchain.Instance).WithIterationTime(TimeInterval.FromMilliseconds(100)).WithId("Quick"));
        }

        BenchmarkDotNet.Reports.Summary[] summaries = [.. BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(quick ? args[1..] : args, config)];
        return summaries.Any(summary => summary.HasCriticalValidationErrors || summary.Reports.Any(report => !report.Success)) ? 1 : 0;
    }
}
