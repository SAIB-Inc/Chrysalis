using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Running;
using BenchmarkDotNet.Toolchains;
using BenchmarkDotNet.Toolchains.CsProj;
using BenchmarkDotNet.Toolchains.DotNetCli;
using BenchmarkDotNet.Toolchains.InProcess.Emit;
using Perfolizer.Horology;

// "quick" as the first argument runs the chosen suites in-process and briefly: it shows that they run and is not a measurement.
bool quick = args.Length > 0 && args[0] == "quick";
ManualConfig config = DefaultConfig.Instance.WithOption(ConfigOptions.DisableParallelBuild, true);
if (quick)
{
    _ = config.AddJob(Job.ShortRun.WithToolchain(InProcessEmitToolchain.Instance).WithIterationTime(TimeInterval.FromMilliseconds(100)).WithId("Quick"));
}
else
{
    // BenchmarkDotNet 0.15.8 does not know .NET 11 and its SDK check throws for it: every job, a --job one too, takes this toolchain without that check; it goes when the pinned BenchmarkDotNet knows .NET 11.
    IToolchain standard = CsProjCoreToolchain.From(new NetCoreAppSettings("net11.0", null, ".NET 11.0"));
    _ = config.AddJob(new Job().WithToolchain(new Toolchain(standard.Name, standard.Generator, standard.Builder, standard.Executor)).AsMutator());
}

BenchmarkDotNet.Reports.Summary[] summaries = [.. BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(quick ? args[1..] : args, config)];
return summaries.Any(summary => summary.HasCriticalValidationErrors || summary.Reports.Any(report => !report.Success)) ? 1 : 0;
