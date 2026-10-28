using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace ChatGptToPdf.API.Services.Helpers
{
    /// <summary>
    /// Language-neutral syntax highlighting for exported code blocks. Produces HTML spans so
    /// the same keyword/comment/string/number model can be rendered by any HTML-based engine;
    /// the caller owns the fonts and the final colours (passed in as a theme).
    /// </summary>
    public static class CodeHighlighter
    {
        /// <summary>
        /// CSS class names used by <see cref="HighlightToHtml"/>. The document stylesheet maps
        /// them to the theme colours.
        /// </summary>
        public static class Classes
        {
            public const string Keyword = "cl-kw";
            public const string String_ = "cl-str";
            public const string Number = "cl-num";
            public const string Comment = "cl-com";
            public const string Plain = "cl-plain";
        }

        private static readonly HashSet<string> CodeKeywords = new(StringComparer.Ordinal)
        {
            // General
            "if", "else", "for", "while", "do", "switch", "case", "default", "break", "continue",
            "return", "goto", "try", "catch", "finally", "throw", "raise", "except", "with", "as",
            "in", "of", "is", "not", "and", "or", "new", "delete", "typeof", "instanceof", "await",
            "async", "yield", "match", "when", "then", "begin", "end", "declare", "exec", "execute",
            // Declarations
            "function", "func", "fn", "def", "lambda", "class", "struct", "enum", "interface",
            "trait", "impl", "module", "package", "namespace", "using", "import", "export", "from",
            "require", "extends", "implements", "public", "private", "protected", "internal",
            "static", "readonly", "const", "let", "var", "final", "abstract", "virtual", "override",
            "sealed", "extern", "global", "nonlocal", "mut", "pub", "use", "crate", "type",
            // Literals / specials
            "true", "false", "null", "undefined", "nil", "None", "True", "False", "NULL", "void",
            "self", "this", "super", "pass", "del",
            // Common types
            "int", "long", "short", "float", "double", "char", "bool", "boolean", "string", "str",
            "byte", "object", "dynamic", "any", "number", "unknown", "never",
            // Builtins frequently seen in snippets
            "print", "println", "printf", "echo", "len", "range",
            // SQL
            "select", "insert", "update", "create", "drop", "alter", "table", "database", "values",
            "into", "set", "where", "join", "inner", "left", "right", "outer", "on", "group",
            "order", "by", "having", "limit", "union", "distinct", "primary", "key", "foreign",
            "references", "unique", "index", "commit", "rollback", "go", "defer", "chan", "map",
            "SELECT", "FROM", "WHERE", "INSERT", "UPDATE", "DELETE", "CREATE", "TABLE", "JOIN",
            "ON", "AS", "SET", "VALUES", "INTO", "GROUP", "ORDER", "BY", "HAVING", "DISTINCT",
            "LIMIT", "UNION", "WITH", "PRIMARY", "KEY", "NOT", "NULL", "DEFAULT"
        };

        private static readonly ConcurrentDictionary<string, string> CommentPatternCache =
            new(StringComparer.Ordinal);

        private static string BuildCommentPattern(string language)
        {
            return CommentPatternCache.GetOrAdd(language, lang => lang switch
            {
                "python" or "py" or "ruby" or "rb" or "bash" or "sh" or "shell" or "zsh" or
                "yaml" or "yml" or "toml" or "powershell" or "ps1" or "r" or "makefile" or
                "dockerfile" or "perl" or "dotenv" or "conf" => @"#.*$",

                "sql" or "mysql" or "postgresql" or "postgres" or "sqlite" or "plsql" or "tsql"
                    => @"--.*$",

                "css" or "scss" or "less" => @"/\*.*?\*/",
                "html" or "xml" or "svg" => @"<!--.*?-->",

                "json" or "text" or "plain" or "plaintext" or "markdown" or "md" or "csv" or ""
                    => "(?!x)x", // never matches: no comments in these languages

                _ => @"//.*$"
            });
        }

        private static readonly ConcurrentDictionary<string, Regex> HighlightRegexCache =
            new(StringComparer.Ordinal);

        private static Regex GetHighlightRegex(string commentPattern)
        {
            return HighlightRegexCache.GetOrAdd(commentPattern, pattern =>
            {
                var combined =
                    @"(?<str>""(?:[^""\\]|\\.)*""|'(?:[^'\\]|\\.)*'|`[^`]*`)" +
                    "|(?<com>" + pattern + ")" +
                    @"|(?<num>\b(?:0[xX][0-9A-Fa-f]+|\d[\d_]*(?:\.\d+)?)\b)" +
                    @"|(?<word>[A-Za-z_][A-Za-z0-9_]*)";

                return new Regex(combined, RegexOptions.Compiled);
            });
        }

        /// <summary>
        /// Highlights one source line and returns fully escaped HTML. Plain text is escaped;
        /// recognized tokens are wrapped in <c>span</c> elements with the class constants above.
        /// The line may contain double quotes, ampersands and angle brackets in string literals.
        /// </summary>
        public static string HighlightToHtml(string line, string language)
        {
            var builder = new StringBuilder(line.Length + 64);

            if (string.IsNullOrWhiteSpace(line))
            {
                return "&nbsp;";
            }

            var regex = GetHighlightRegex(BuildCommentPattern(language));
            var lastIndex = 0;

            foreach (Match match in regex.Matches(line))
            {
                if (match.Index > lastIndex)
                {
                    AppendEscaped(builder, line[lastIndex..match.Index]);
                }

                var value = match.Value;

                if (match.Groups["str"].Success)
                {
                    Wrap(builder, value, Classes.String_);
                }
                else if (match.Groups["com"].Success && value.Length > 0)
                {
                    Wrap(builder, value, Classes.Comment);
                }
                else if (match.Groups["num"].Success)
                {
                    Wrap(builder, value, Classes.Number);
                }
                else if (CodeKeywords.Contains(value))
                {
                    Wrap(builder, value, Classes.Keyword);
                }
                else
                {
                    AppendEscaped(builder, value);
                }

                lastIndex = match.Index + match.Length;
            }

            if (lastIndex < line.Length)
            {
                AppendEscaped(builder, line[lastIndex..]);
            }

            if (builder.Length == 0)
            {
                return "&nbsp;";
            }

            return builder.ToString();
        }

        private static void Wrap(StringBuilder builder, string value, string className)
        {
            builder.Append("<span class=\"").Append(className).Append("\">");
            AppendEscaped(builder, value);
            builder.Append("</span>");
        }

        private static void AppendEscaped(StringBuilder builder, string value)
        {
            foreach (var character in value)
            {
                builder.Append(character switch
                {
                    '<' => "&lt;",
                    '>' => "&gt;",
                    '&' => "&amp;",
                    '"' => "&quot;",
                    _ => character
                });
            }
        }
    }
}
