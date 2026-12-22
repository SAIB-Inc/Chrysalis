namespace Chrysalis.Tx.Providers;

/// <summary>A provider failed to complete an operation or returned unusable data.</summary>
public class ProviderException : Exception
{
    private const int ReasonLimit = 200;

    // How a submission whose outcome is unknown ends: the constructor puts the reason before it.
    internal const string UnknownOutcome = "; the transaction may have been accepted";

    /// <summary>Creates an exception without a message.</summary>
    public ProviderException() { }

    /// <summary>Creates an exception with a message.</summary>
    public ProviderException(string message) : base(message) { }

    /// <summary>Creates an exception with a message and a cause.</summary>
    public ProviderException(string message, Exception innerException) : base(message, innerException) { }

    /// <summary>
    /// Creates a provider failure with server diagnostics. <see cref="Exception.Message"/> carries <paramref name="detail"/>, cut to 200 characters and then "...",
    /// so it must already be redacted (<see cref="Detail"/> keeps all of it). The reason comes before a closing "; the transaction may have been accepted" of <paramref name="message"/>.
    /// </summary>
    public ProviderException(string message, bool isTransient, string detail = "") : base(WithReason(message, detail)) =>
        (IsTransient, Detail, Summary) = (isTransient, detail, message);

    /// <summary>Whether a failure may clear on a later read. Do not use this to retry a submission.</summary>
    public bool IsTransient { get; }

    /// <summary>Redacted server diagnostics, or an empty string when not available.</summary>
    public string Detail { get; } = "";

    // The message the error was made with, before its reason joined it: what MayHaveBeenAccepted rebuilds from.
    internal string Summary => field ?? Message;

    private static string WithReason(string message, string detail)
    {
        if (string.IsNullOrEmpty(detail)) { return message; }
        string closing = message.EndsWith(UnknownOutcome, StringComparison.Ordinal) ? UnknownOutcome : "";
        return $"{message[..^closing.Length]}: {Short(detail)}{closing}";
    }

    internal static string Short(string detail)
    {
        if (detail.Length <= ReasonLimit) { return detail; }
        // A cut between the halves of a surrogate pair would leave a lone surrogate in the message.
        int end = char.IsHighSurrogate(detail[ReasonLimit - 1]) ? ReasonLimit - 1 : ReasonLimit;
        return detail[..end] + "...";
    }
}
