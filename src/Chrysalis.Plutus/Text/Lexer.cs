// Contains code adapted from Blaze (Apache-2.0); changed for Chrysalis. See THIRD-PARTY-NOTICES.md.
namespace Chrysalis.Plutus.Text;

/// <summary>
/// Hand-written lexer for UPLC text format.
/// Ported from blaze-plutus lexer.ts.
/// </summary>
internal sealed class Lexer
{
    private readonly string _source;
    private int _pos;

    internal Lexer(string source)
    {
        _source = source;
        _pos = 0;
    }

    private bool IsAtEnd => _pos >= _source.Length;

    private char Peek() => IsAtEnd ? '\0' : _source[_pos];

    private char PeekNext() => _pos + 1 >= _source.Length ? '\0' : _source[_pos + 1];

    private char Advance()
    {
        char c = _source[_pos];
        _pos++;
        return c;
    }

    private void SkipWhitespaceAndComments()
    {
        while (!IsAtEnd)
        {
            char c = Peek();
            if (IsWhitespace(c))
            {
                _ = Advance();
            }
            else if (c == '-' && PeekNext() == '-')
            {
                while (!IsAtEnd && Peek() != '\n')
                {
                    _ = Advance();
                }
            }
            else if (c == '{' && PeekNext() == '-')
            {
                int commentStart = _pos;
                int depth = 0;
                do
                {
                    if (IsAtEnd)
                    {
                        throw new ParseException($"unterminated {{- comment at position {commentStart}: close it with -}}");
                    }
                    if (Peek() == '{' && PeekNext() == '-')
                    {
                        depth++;
                        _pos += 2;
                    }
                    else if (Peek() == '-' && PeekNext() == '}')
                    {
                        depth--;
                        _pos += 2;
                    }
                    else
                    {
                        _pos++;
                    }
                }
                while (depth > 0);
            }
            else
            {
                break;
            }
        }
    }

    internal Token NextToken()
    {
        SkipWhitespaceAndComments();

        int position = _pos;

        if (IsAtEnd)
        {
            return new Token(TokenType.Eof, "", position);
        }

        char c = Advance();

        switch (c)
        {
            case '(':
                SkipWhitespaceAndComments();
                if (Peek() == ')')
                {
                    _ = Advance();
                    return new Token(TokenType.Unit, "()", position);
                }
                return new Token(TokenType.LParen, "(", position);
            case ')':
                return new Token(TokenType.RParen, ")", position);
            case '[':
                return new Token(TokenType.LBracket, "[", position);
            case ']':
                return new Token(TokenType.RBracket, "]", position);
            case '.':
                return new Token(TokenType.Dot, ".", position);
            case ',':
                return new Token(TokenType.Comma, ",", position);
            case '#':
                return ReadByteString(position);
            case '"':
                return ReadString(position);
            case '0':
                if (Peek() == 'x')
                {
                    _ = Advance();
                    return ReadHexLiteral(position);
                }
                return ReadNumber(position, c);
            case '`':
                {
                    int nameStart = _pos;
                    while (Peek() is >= '!' and <= '~' and not '`')
                    {
                        _ = Advance();
                    }
                    if (_pos == nameStart || Peek() != '`')
                    {
                        throw new ParseException($"unterminated quoted name at position {position}: write at least one name character and close it with a backtick");
                    }
                    string quoted = _source[nameStart.._pos];
                    _ = Advance();
                    return new Token(TokenType.Identifier, quoted, position);
                }
            default:
                if (c is '-' or '+')
                {
                    SkipWhitespaceAndComments();
                    return IsDigit(Peek()) ? ReadNumber(position, c) : throw new ParseException($"expected digits after '{c}' at position {position}: write -5 or - 5");
                }
                if (IsDigit(c))
                {
                    return ReadNumber(position, c);
                }
                if (IsAlpha(c) || c == '\'')
                {
                    return ReadIdentifier(position);
                }
                throw new ParseException($"unexpected character '{c}' at position {position}");
        }
    }

    private Token ReadNumber(int position, char first)
    {
        Span<char> buf = stackalloc char[128];
        int len = 0;
        buf[len++] = first;
        while (!IsAtEnd && IsDigit(Peek()))
        {
            if (len < buf.Length)
            {
                buf[len++] = Advance();
            }
            else
            {
                // Fallback for very large numbers
                string prefix = new(buf[..len]);
                System.Text.StringBuilder sb = new(prefix);
                while (!IsAtEnd && IsDigit(Peek()))
                {
                    _ = sb.Append(Advance());
                }
                return new Token(TokenType.Number, sb.ToString(), position);
            }
        }
        return new Token(TokenType.Number, new string(buf[..len]), position);
    }

    private Token ReadIdentifier(int position)
    {
        while (IsAlphaNumeric(Peek()) || Peek() is '\'' or '-')
        {
            _ = Advance();
        }
        string literal = _source[position.._pos];
        TokenType type = Keywords.Lookup(literal);
        return new Token(type, literal, position);
    }

    private Token ReadByteString(int position)
    {
        int start = _pos;
        while (!IsAtEnd && !IsWhitespace(Peek()) && Peek() != ')' && Peek() != ']' && Peek() != ',')
        {
            char ch = Peek();
            if (!IsHexDigit(ch))
            {
                throw new ParseException($"invalid bytestring character '{ch}' at position {_pos}");
            }
            _ = Advance();
        }
        string hex = _source[start.._pos];
        return hex.Length % 2 != 0
            ? throw new ParseException($"bytestring #{hex} has odd length at position {position}")
            : new Token(TokenType.ByteString, hex, position);
    }

    private Token ReadHexLiteral(int position)
    {
        int start = _pos;
        while (!IsAtEnd && !IsWhitespace(Peek()) && Peek() != ')' && Peek() != ']' && Peek() != ',')
        {
            char ch = Peek();
            if (!IsHexDigit(ch))
            {
                throw new ParseException($"invalid hex character '{ch}' at position {_pos}");
            }
            _ = Advance();
        }
        string hex = _source[start.._pos];
        return new Token(TokenType.Point, hex, position);
    }

    private Token ReadString(int position)
    {
        System.Text.StringBuilder result = new();
        while (!IsAtEnd && Peek() != '"')
        {
            int start = _pos;
            int end = Math.Min(_source.Length, start + 10);
            if (Peek() == '\\')
            {
                _ = Advance();
                if (IsAtEnd)
                {
                    throw new ParseException($"unterminated string escape at position {_pos}");
                }
                char escChar = Advance();
                int code = -1;
                if (TrySimpleEscape(escChar, out char escaped))
                {
                    code = escaped;
                }
                else if (escChar == '^' && Peek() is >= '@' and <= '_')
                {
                    code = Advance() - '@';
                }
                else if (escChar is 'o' or 'O' or 'x' or 'X' || IsDigit(escChar))
                {
                    int radix = escChar switch { 'o' or 'O' => 8, 'x' or 'X' => 16, _ => 10 };
                    if (radix == 10)
                    {
                        _pos--;
                    }
                    int digitsStart = _pos;
                    long value = 0;
                    while (_pos < end)
                    {
                        char ch = _source[_pos];
                        int d = IsDigit(ch) ? ch - '0' : IsHexDigit(ch) ? (ch | 0x20) - 'a' + 10 : 16;
                        if (d >= radix)
                        {
                            break;
                        }
                        value = (value * radix) + d;
                        _pos++;
                    }
                    if (value > 0x10FFFF)
                    {
                        throw new ParseException($"escape value {value} at position {start} is over 0x10FFFF: use a value from 0 to 0x10FFFF");
                    }
                    code = _pos > digitsStart ? (int)value : -1;
                }
                else
                {
                    ReadOnlySpan<char> rest = _source.AsSpan(_pos - 1, end - _pos + 1);
                    string? name = null;
                    foreach (string key in NamedEscapes.Keys)
                    {
                        if (rest.StartsWith(key, StringComparison.Ordinal) && key.Length > (name?.Length ?? 0))
                        {
                            name = key;
                        }
                    }
                    if (name is not null)
                    {
                        _pos += name.Length - 1;
                        code = NamedEscapes[name];
                    }
                }
                if (code < 0)
                {
                    throw new ParseException($@"invalid escape \{escChar} at position {start}: use a Haskell escape such as \n, \', \^A, \SOH, \65, \x41 or \o101");
                }
                _ = result.Append(code is >= 0xD800 and <= 0xDFFF ? "\uFFFD" : char.ConvertFromUtf32(code));
            }
            else
            {
                _ = result.Append(Advance());
            }
            while (_pos + 1 < end && _source[_pos] == '\\' && _source[_pos + 1] == '&')
            {
                _pos += 2;
            }
        }

        if (IsAtEnd)
        {
            throw new ParseException($"unterminated string at position {position}");
        }

        _ = Advance(); // closing quote
        return new Token(TokenType.String, result.ToString(), position);
    }

    private static bool TrySimpleEscape(char c, out char result)
    {
        result = c switch
        {
            'a' => '\a',
            'b' => '\b',
            'f' => '\f',
            'n' => '\n',
            'r' => '\r',
            't' => '\t',
            'v' => '\v',
            '"' => '"',
            '\\' => '\\',
            '\'' => '\'',
            _ => '\0',
        };
        return c is 'a' or 'b' or 'f' or 'n' or 'r' or 't' or 'v' or '"' or '\\' or '\'';
    }

    private static bool IsDigit(char c) => c is >= '0' and <= '9';

    private static bool IsHexDigit(char c) => c is (>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F');

    private static bool IsAlpha(char c) => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or '_';

    private static bool IsAlphaNumeric(char c) => IsAlpha(c) || IsDigit(c);

    private static bool IsWhitespace(char c) => c is >= '\t' and <= '\r' || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.SpaceSeparator;

    private static readonly Dictionary<string, int> NamedEscapes = new()
    {
        ["NUL"] = 0x00,
        ["SOH"] = 0x01,
        ["STX"] = 0x02,
        ["ETX"] = 0x03,
        ["EOT"] = 0x04,
        ["ENQ"] = 0x05,
        ["ACK"] = 0x06,
        ["BEL"] = 0x07,
        ["BS"] = 0x08,
        ["HT"] = 0x09,
        ["LF"] = 0x0a,
        ["VT"] = 0x0b,
        ["FF"] = 0x0c,
        ["CR"] = 0x0d,
        ["SO"] = 0x0e,
        ["SI"] = 0x0f,
        ["DLE"] = 0x10,
        ["DC1"] = 0x11,
        ["DC2"] = 0x12,
        ["DC3"] = 0x13,
        ["DC4"] = 0x14,
        ["NAK"] = 0x15,
        ["SYN"] = 0x16,
        ["ETB"] = 0x17,
        ["CAN"] = 0x18,
        ["EM"] = 0x19,
        ["SUB"] = 0x1a,
        ["ESC"] = 0x1b,
        ["FS"] = 0x1c,
        ["GS"] = 0x1d,
        ["RS"] = 0x1e,
        ["US"] = 0x1f,
        ["SP"] = 0x20,
        ["DEL"] = 0x7f,
    };
}

internal enum TokenType
{
    LParen,
    RParen,
    LBracket,
    RBracket,
    Dot,
    Comma,
    Number,
    String,
    ByteString,
    Point,
    Unit,
    True,
    False,
    Identifier,
    Lam,
    Delay,
    Force,
    Builtin,
    Con,
    Error,
    Program,
    Constr,
    Case,
    DataI,
    DataB,
    DataList,
    DataMap,
    DataConstr,
    List,
    Pair,
    Array,
    Eof,
}

internal readonly record struct Token(TokenType Type, string Value, int Position);

internal static class Keywords
{
    private static readonly Dictionary<string, TokenType> Map = new()
    {
        ["lam"] = TokenType.Lam,
        ["delay"] = TokenType.Delay,
        ["force"] = TokenType.Force,
        ["builtin"] = TokenType.Builtin,
        ["con"] = TokenType.Con,
        ["error"] = TokenType.Error,
        ["program"] = TokenType.Program,
        ["constr"] = TokenType.Constr,
        ["case"] = TokenType.Case,
        ["True"] = TokenType.True,
        ["False"] = TokenType.False,
        ["I"] = TokenType.DataI,
        ["B"] = TokenType.DataB,
        ["List"] = TokenType.DataList,
        ["Map"] = TokenType.DataMap,
        ["Constr"] = TokenType.DataConstr,
        ["list"] = TokenType.List,
        ["pair"] = TokenType.Pair,
        ["array"] = TokenType.Array,
    };

    internal static TokenType Lookup(string text) => Map.TryGetValue(text, out TokenType type) ? type : TokenType.Identifier;
}
