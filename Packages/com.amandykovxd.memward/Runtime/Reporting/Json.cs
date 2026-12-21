#nullable enable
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
    }
}
