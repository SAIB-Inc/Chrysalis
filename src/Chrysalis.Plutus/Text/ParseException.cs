namespace Chrysalis.Plutus.Text;

/// <summary>
/// Thrown when parsing UPLC text format fails.
/// </summary>
public sealed class ParseException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="ParseException"/> class.</summary>
    public ParseException() : base() { }

    /// <summary>Initializes a new instance of the <see cref="ParseException"/> class with a message.</summary>
    public ParseException(string message) : base(message) { }

    /// <summary>Initializes a new instance of the <see cref="ParseException"/> class with a message and inner exception.</summary>
    public ParseException(string message, Exception innerException) : base(message, innerException) { }

    /// <summary>Initializes a new instance of the <see cref="ParseException"/> class with a message and the position in the text that it names.</summary>
    public ParseException(string message, int position) : base(message) => Position = position;

    /// <summary>Gets the zero-based character position in the text that the message names, or -1 when it is unknown.</summary>
    public int Position { get; } = -1;
}
