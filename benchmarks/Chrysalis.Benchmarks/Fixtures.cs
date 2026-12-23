namespace Chrysalis.Benchmarks;

internal static class Fixtures
{
    // The path is relative to the project folder, which holds fixtures/ and sits beside ../data/; the program may run from a folder below it.
    internal static byte[] Read(string path)
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Chrysalis.Benchmarks.csproj")))
        {
            directory = directory.Parent;
        }

        return File.ReadAllBytes(Path.Combine(directory?.FullName ?? throw new DirectoryNotFoundException("Chrysalis.Benchmarks.csproj is not above the program's folder."), path));
    }
}
