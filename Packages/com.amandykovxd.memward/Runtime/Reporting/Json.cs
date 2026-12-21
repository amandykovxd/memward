#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace MemWard.Reporting
{
    /// <summary>The little JSON this assembly needs, so that it does not depend on a JSON library.</summary>
    internal static class Json
    {
        /// <summary>Appends <paramref name="value"/> as a JSON string literal.</summary>
        /// <remarks>
        /// Quotes, backslashes and control characters are escaped, and so are U+2028 and U+2029, so a
        /// record never contains a character that some readers treat as a line break. An unpaired
        /// surrogate cannot be encoded as UTF-8 and is replaced with U+FFFD, so the bytes that are
        /// hashed are exactly the bytes that are sent.
        /// </remarks>
        internal static void AppendString(StringBuilder sb, string value)
        {
            sb.Append('"');
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 0x20 || c == '\u2028' || c == '\u2029')
                        {
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                        {
                            sb.Append(c).Append(value[i + 1]);
                            i++;
                        }
                        else if (char.IsSurrogate(c))
                        {
                            sb.Append('\uFFFD');
                        }
                        else
                        {
                            sb.Append(c);
                        }

                        break;
                }
            }

            sb.Append('"');
        }

        /// <summary>Returns <paramref name="value"/> as a JSON string literal.</summary>
        internal static string Quote(string value)
        {
            var sb = new StringBuilder(value.Length + 16);
            AppendString(sb, value);
            return sb.ToString();
        }

        /// <summary>Parses a JSON document whose top level must be an object.</summary>
        /// <exception cref="FormatException">The text is not a JSON object.</exception>
        internal static Dictionary<string, object?> ParseObject(string text) =>
            JsonReader.Parse(text) as Dictionary<string, object?>
            ?? throw new FormatException("The JSON document is not an object.");
    }

    /// <summary>
    /// A strict JSON reader for the receiver's small responses. Objects become
    /// <c>Dictionary&lt;string, object?&gt;</c>, arrays <c>List&lt;object?&gt;</c>, integers <see cref="long"/>,
    /// other numbers <see cref="double"/>.
    /// </summary>
    internal sealed class JsonReader
    {
        private const int MaxDepth = 64;

        private readonly string _text;
        private int _position;

        private JsonReader(string text) => _text = text;

        /// <summary>Parses exactly one JSON value, surrounded by optional whitespace.</summary>
        /// <exception cref="FormatException">The text is not valid JSON.</exception>
        internal static object? Parse(string text)
        {
            if (text is null)
            {
                throw new ArgumentNullException(nameof(text));
            }

            var reader = new JsonReader(text);
            reader.SkipWhitespace();
            object? value = reader.ReadValue(0);
            reader.SkipWhitespace();
            if (reader._position != text.Length)
            {
                throw reader.Error("unexpected text after the JSON value");
            }

            return value;
        }

        private char Peek() => _position < _text.Length ? _text[_position] : '\0';

        private FormatException Error(string message) =>
            new FormatException(string.Format(CultureInfo.InvariantCulture, "Invalid JSON at offset {0}: {1}.", _position, message));

        private void SkipWhitespace()
        {
            while (_position < _text.Length)
            {
                char c = _text[_position];
                if (c != ' ' && c != '\t' && c != '\n' && c != '\r')
                {
                    return;
                }

                _position++;
            }
        }

        private void Expect(char expected)
        {
            if (Peek() != expected)
            {
                throw Error("expected '" + expected + "'");
            }

            _position++;
        }

        private object? ReadValue(int depth)
        {
            if (depth > MaxDepth)
            {
                throw Error("nesting is too deep");
            }

            char c = Peek();
            switch (c)
            {
                case '{': return ReadObject(depth);
                case '[': return ReadArray(depth);
                case '"': return ReadString();
                case 't': ReadLiteral("true"); return true;
                case 'f': ReadLiteral("false"); return false;
                case 'n': ReadLiteral("null"); return null;
                default:
                    if (c == '-' || (c >= '0' && c <= '9'))
                    {
                        return ReadNumber();
                    }

                    throw Error(_position >= _text.Length ? "unexpected end of input" : "unexpected character");
            }
        }

        private Dictionary<string, object?> ReadObject(int depth)
        {
            _position++;
            var result = new Dictionary<string, object?>(StringComparer.Ordinal);
            SkipWhitespace();
            if (Peek() == '}')
            {
                _position++;
                return result;
            }

            while (true)
            {
                SkipWhitespace();
                if (Peek() != '"')
                {
                    throw Error("expected a property name");
                }

                string name = ReadString();
                SkipWhitespace();
                Expect(':');
                SkipWhitespace();
                result[name] = ReadValue(depth + 1);
                SkipWhitespace();
                if (Peek() == '}')
                {
                    _position++;
                    return result;
                }

                Expect(',');
            }
        }

        private List<object?> ReadArray(int depth)
        {
            _position++;
            var result = new List<object?>();
            SkipWhitespace();
            if (Peek() == ']')
            {
                _position++;
                return result;
            }

            while (true)
            {
                SkipWhitespace();
                result.Add(ReadValue(depth + 1));
                SkipWhitespace();
                if (Peek() == ']')
                {
                    _position++;
                    return result;
                }

                Expect(',');
            }
        }

        private string ReadString()
        {
            _position++;
            var sb = new StringBuilder();
            while (true)
            {
                if (_position >= _text.Length)
                {
                    throw Error("unterminated string");
                }

                char c = _text[_position++];
                if (c == '"')
                {
                    return sb.ToString();
                }

                if (c < 0x20)
                {
                    throw Error("control character in a string");
                }

                if (c != '\\')
                {
                    sb.Append(c);
                    continue;
                }

                char escape = Peek();
                _position++;
                switch (escape)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (_position + 4 > _text.Length
                            || !int.TryParse(
                                _text.AsSpan(_position, 4),
                                NumberStyles.AllowHexSpecifier,
                                CultureInfo.InvariantCulture,
                                out int code))
                        {
                            throw Error("invalid \\u escape");
                        }

                        sb.Append((char)code);
                        _position += 4;
                        break;
                    default:
                        throw Error("invalid escape");
                }
            }
        }

        private void ReadLiteral(string literal)
        {
            if (string.CompareOrdinal(_text, _position, literal, 0, literal.Length) != 0)
            {
                throw Error("unexpected character");
            }

            _position += literal.Length;
        }

        private object ReadNumber()
        {
            int start = _position;
            if (Peek() == '-')
            {
                _position++;
            }

            if (Peek() == '0')
            {
                _position++;
            }
            else if (IsDigit(Peek()))
            {
                SkipDigits();
            }
            else
            {
                throw Error("invalid number");
            }

            bool integral = true;
            if (Peek() == '.')
            {
                integral = false;
                _position++;
                if (!IsDigit(Peek()))
                {
                    throw Error("invalid number");
                }

                SkipDigits();
            }

            if (Peek() == 'e' || Peek() == 'E')
            {
                integral = false;
                _position++;
                if (Peek() == '+' || Peek() == '-')
                {
                    _position++;
                }

                if (!IsDigit(Peek()))
                {
                    throw Error("invalid number");
                }

                SkipDigits();
            }

            string token = _text.Substring(start, _position - start);
            if (integral && long.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long integer))
            {
                return integer;
            }

            return double.Parse(token, NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        private void SkipDigits()
        {
            while (IsDigit(Peek()))
            {
                _position++;
            }
        }

        private static bool IsDigit(char c) => c >= '0' && c <= '9';
    }
}
