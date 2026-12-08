using System.Globalization;

namespace Chrysalis.Codec.Serialization;

/// <summary>A CBOR decoding failure with structured wire and type context.</summary>
public class CborDecodeException : FormatException
{
    private readonly object? _expected;
    private readonly string? _actual = "unknown";
    // Tag mismatches always start at zero. A missing actual string lets the offset slot carry the raw tag.
    private ulong _positionOrTag;
    // The paths that generated readers above this one added, innermost first, and the whole path joined from them; cleared on each add.
    private List<string>? _added;
    private string? _joined;

    /// <summary>Creates a decoding error without wire context.</summary>
    public CborDecodeException() { }

    /// <summary>Creates a decoding error with a custom message.</summary>
    public CborDecodeException(string message) : base(message) { }

    /// <summary>Creates a decoding error with a custom message and cause.</summary>
    public CborDecodeException(string message, Exception innerException) : base(message, innerException) { }

    /// <summary>Creates a decoding error at a byte offset relative to the input being decoded.</summary>
    public CborDecodeException(int offset, string typePath, string expected, string actual, Exception? innerException = null)
        : this(typePath, expected, actual, unchecked((ulong)offset), innerException) { }

    internal CborDecodeException(int offset, string typePath, Type expected, string actual)
        : this(typePath, expected, actual, unchecked((ulong)offset)) { }

    internal CborDecodeException(string typePath, string expected, ulong actualTag)
        : this(typePath, expected, null, actualTag) { }

    private CborDecodeException(string typePath, object expected, string? actual, ulong positionOrTag, Exception? innerException = null)
        : base(typePath, innerException)
    {
        // Keep the path in the base message slot; the override renders the structured message only on demand.
        _expected = expected;
        _actual = actual;
        _positionOrTag = positionOrTag;
    }

    /// <inheritdoc />
    public override string Message => _expected is null ? base.Message : string.Create(CultureInfo.InvariantCulture,
        $"CBOR {TypePath} at byte {Offset}: expected {Expected}; actual {Actual}.");

    /// <summary>The zero-based input byte offset, or -1 when no wire position is available.</summary>
    public int Offset => _expected is null ? -1 : _actual is null ? 0 : unchecked((int)_positionOrTag);

    /// <summary>The decoded type and, when available, its failing property.</summary>
    public string TypePath => _added is null ? Root : Joined();

    /// <summary>The expected CBOR kind, shape, or validation condition.</summary>
    public string Expected => _expected is Type type ? CborError.Expected(type) : (string?)_expected ?? "valid CBOR";

    /// <summary>The observed CBOR kind or failure condition.</summary>
    public string Actual => _actual ?? _positionOrTag.ToString(CultureInfo.InvariantCulture);

    private string Root => _expected is null ? "unknown" : base.Message;

    // Adds the path and position of a generated reader above this one to this error, where that reader would otherwise make a new error around it.
    // False for an error that is not yet a wrapper (no wire context, a tag mismatch, or no typed cause): the reader then wraps it, as before.
    internal bool Enter(string typePath, int offset)
    {
        if (Covers(typePath, offset == 0))
        {
            return true;
        }

        if (_expected is null || _actual is null || InnerException is not CborDecodeException)
        {
            return false;
        }

        (_added ??= []).Add(typePath);
        _joined = null;
        if (Offset >= 0)
        {
            _positionOrTag = unchecked((ulong)(Offset + offset));
        }

        return true;
    }

    // Whether `path` is TypePath or, with `prefix`, the start of it up to a dot, compared part by part (outermost first) without joining them: the one test of "this reader's level is already in the error", used by Enter, Wrap and Reader.
    internal bool Covers(string path, bool prefix)
    {
        ReadOnlySpan<char> rest = path;
        for (int i = (_added?.Count ?? 0) - 1; ; i--)
        {
            string part = i < 0 ? Root : _added![i];
            if (rest.Length <= part.Length)
            {
                return part.AsSpan().StartsWith(rest) && (rest.Length == part.Length ? i < 0 || prefix : prefix && part[rest.Length] == '.');
            }

            if (i < 0 || !rest.StartsWith(part.AsSpan()) || rest[part.Length] != '.')
            {
                return false;
            }

            rest = rest[(part.Length + 1)..];
        }
    }

    // The added parts from the outermost in, then this error's own path, with a dot between them; built once after the last add.
    private string Joined() => _joined ??= string.Join('.', Enumerable.Reverse(_added!).Append(Root));
}
