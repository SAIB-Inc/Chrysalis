using System.Runtime.ExceptionServices;
using Chrysalis.Plutus.Types;

namespace Chrysalis.Plutus.Text;

/// <summary>
/// Public API for parsing UPLC text format.
/// </summary>
public static class UplcParser
{
    /// <summary>
    /// Parses a UPLC text program into a named AST.
    /// </summary>
    /// <exception cref="InsufficientExecutionStackException">The program is nested deeper than the 256 MiB stack of this call holds.</exception>
    public static Program<Name> Parse(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return OnLargeStack(() => new Parser(source).ParseProgram());
    }

    /// <summary>
    /// Parses a UPLC text program and converts to DeBruijn-indexed AST.
    /// </summary>
    /// <exception cref="InsufficientExecutionStackException">The program is nested deeper than the 256 MiB stack of this call holds.</exception>
    public static Program<DeBruijn> ParseToDeBruijn(string source)
    {
        Program<Name> named = Parse(source);
        return NameToDeBruijn(named);
    }

    /// <summary>
    /// Converts a named program to DeBruijn-indexed form.
    /// </summary>
    /// <exception cref="InsufficientExecutionStackException">The program is nested deeper than the 256 MiB stack of this call holds.</exception>
    public static Program<DeBruijn> NameToDeBruijn(Program<Name> program)
    {
        ArgumentNullException.ThrowIfNull(program);
        return OnLargeStack(() => new DeBruijnConverter().Convert(program));
    }

    internal static T OnLargeStack<T>(Func<T> walk)
    {
        T? result = default;
        ExceptionDispatchInfo? error = null;
        Thread thread = new(
            () =>
            {
                try
                {
                    result = walk();
                }
                catch (InsufficientExecutionStackException)
                {
                    // A fresh exception: the caught one holds a stack-trace entry for each of up to millions of frames.
                    error = ExceptionDispatchInfo.Capture(new InsufficientExecutionStackException("The program is nested deeper than the 256 MiB stack of this call holds."));
                }
                catch (Exception ex)
                {
                    error = ExceptionDispatchInfo.Capture(ex);
                }
            },
            256 * 1024 * 1024);
        thread.Start();
        thread.Join();
        error?.Throw();
        return result!;
    }
}
