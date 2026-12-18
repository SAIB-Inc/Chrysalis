// Contains code adapted from Blaze (Apache-2.0); changed for Chrysalis. See THIRD-PARTY-NOTICES.md.
namespace Chrysalis.Plutus.Cek;

public class EvaluationException : Exception
{
    public EvaluationException() { }
    public EvaluationException(string message) : base(message) { }
    public EvaluationException(string message, Exception innerException) : base(message, innerException) { }

    /// <summary>
    /// The text of each <c>trace</c> call the failed script made, in order; a trace whose own call ran the budget out is listed too.
    /// <c>Evaluator.EvaluateScript</c> fills it by running the script once more after a failure; it is empty for a failure raised anywhere else.
    /// </summary>
    public IReadOnlyList<string> Traces { get; internal set; } = [];
}
