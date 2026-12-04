using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace Tvrmsmith.Analyzers;

/// <summary>
/// Decides whether the SQL text a migration hands EF Core is something the EF model could
/// express, which is the only raw SQL TVRM0010 reports once it knows the text.
/// </summary>
/// <remarks>
/// <para>
/// The text is split into statements at each <c>;</c> outside a string, a quoted identifier, a
/// dollar-quoted body and a comment, at each <c>GO</c>, and before a word that starts another
/// statement (<c>COMMENT</c> only before <c>ON</c>), so text without <c>;</c> cannot hide an
/// index behind a backfill. It is silent only
/// when every statement is in <see cref="NoModelApiStatements"/> or is an expression or partial
/// index. Anything else reports, whether the model can express it (an index, a check constraint, an extension, a column alter)
/// or the classifier does not recognise it, as does text that is empty, ends inside a quote or
/// a comment, or holds a quote whose end it cannot find safely: an <c>E'...'</c> escape string, a
/// string with a backslash, or a bracket holding a quote or a comment. So a function or trigger
/// body written between <c>BEGIN</c> and <c>END</c> without dollar quotes splits into fragments and
/// reports.
/// </para>
/// <para>
/// This file holds the lists: narrowing or widening which statements count as having no EF API
/// is an edit to <see cref="NoModelApiStatements"/> or <see cref="IsExpressionOrPartialIndex"/>.
/// </para>
/// </remarks>
internal static class MigrationSqlStatements
{
    /// <summary>
    /// The leading words of statements EF Core has no API for, compared ignoring case: functions,
    /// triggers and views, created, replaced or dropped; grants; and data changes.
    /// </summary>
    internal static readonly ImmutableArray<ImmutableArray<string>> NoModelApiStatements = ImmutableArray.Create(
        Words("CREATE FUNCTION"),
        Words("CREATE OR REPLACE FUNCTION"),
        Words("DROP FUNCTION"),
        Words("CREATE TRIGGER"),
        Words("CREATE OR REPLACE TRIGGER"),
        Words("DROP TRIGGER"),
        Words("CREATE VIEW"),
        Words("CREATE OR REPLACE VIEW"),
        Words("CREATE MATERIALIZED VIEW"),
        Words("DROP VIEW"),
        Words("DROP MATERIALIZED VIEW"),
        Words("GRANT"),
        Words("REVOKE"),
        Words("INSERT"),
        Words("UPDATE"),
        Words("DELETE"));

    /// <summary>
    /// Whether <paramref name="sql"/> holds a statement the EF model could express, or one the
    /// classifier cannot place.
    /// </summary>
    public static bool ModelCouldExpress(string sql)
    {
        if (Tokenize(sql) is not { } tokens)
        {
            return true;
        }

        var statements = SplitStatements(tokens);
        return statements.Count == 0 || !statements.All(HasNoModelApi);
    }

    private static bool HasNoModelApi(IReadOnlyList<Token> statement) =>
        NoModelApiStatements.Any(words => StartsWithWords(statement, words))
        || IsExpressionOrPartialIndex(statement);

    /// <summary>
    /// Whether <paramref name="statement"/> is <c>CREATE [UNIQUE] INDEX ... ON table (...)</c> whose
    /// key list holds an expression, anything other than names, keywords such as <c>DESC</c> and
    /// the commas between them, or which has a <c>WHERE</c> clause after the key list.
    /// </summary>
    private static bool IsExpressionOrPartialIndex(IReadOnlyList<Token> statement)
    {
        if (!StartsWithWords(statement, Words("CREATE INDEX")) && !StartsWithWords(statement, Words("CREATE UNIQUE INDEX")))
        {
            return false;
        }

        var on = IndexOfWord(statement, "ON", 0);
        var open = on < 0 ? -1 : IndexOfSymbol(statement, "(", on);
        var close = open < 0 ? -1 : MatchingClose(statement, open);
        if (close < 0)
        {
            return false;
        }

        var keys = statement.Skip(open + 1).Take(close - open - 1).ToList();
        return keys.Any(IsExpressionToken) || IndexOfWord(statement, "WHERE", close) >= 0;
    }

    private static bool IsExpressionToken(Token token) =>
        token.Kind is TokenKind.Literal
        || token is { Kind: TokenKind.Symbol, Text: not ("," or ".") };

    private static int MatchingClose(IReadOnlyList<Token> statement, int open)
    {
        var depth = 0;
        for (var i = open; i < statement.Count; i++)
        {
            depth += statement[i] switch
            {
                { Kind: TokenKind.Symbol, Text: "(" } => 1,
                { Kind: TokenKind.Symbol, Text: ")" } => -1,
                _ => 0,
            };
            if (depth == 0)
            {
                return i;
            }
        }

        return -1;
    }

    private static int IndexOfWord(IReadOnlyList<Token> statement, string word, int start)
    {
        for (var i = start; i < statement.Count; i++)
        {
            if (statement[i].IsWord(word))
            {
                return i;
            }
        }

        return -1;
    }

    private static int IndexOfSymbol(IReadOnlyList<Token> statement, string symbol, int start)
    {
        for (var i = start; i < statement.Count; i++)
        {
            if (statement[i].Kind == TokenKind.Symbol && statement[i].Text == symbol)
            {
                return i;
            }
        }

        return -1;
    }

    private static bool StartsWithWords(IReadOnlyList<Token> statement, ImmutableArray<string> words) =>
        statement.Count >= words.Length
        && words.Select((word, i) => statement[i].IsWord(word)).All(matches => matches);

    private static ImmutableArray<string> Words(string statement) =>
        statement.Split(' ').ToImmutableArray();

    /// <summary>
    /// The statements of <paramref name="tokens"/>, split at each <c>;</c> and each <c>GO</c> batch
    /// separator, and before each word that starts a statement (<see cref="StartsStatement"/>).
    /// </summary>
    private static List<IReadOnlyList<Token>> SplitStatements(IReadOnlyList<Token> tokens)
    {
        var statements = new List<IReadOnlyList<Token>>();
        var current = new List<Token>();
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token is { Kind: TokenKind.Symbol, Text: ";" } || token.IsWord("GO"))
            {
                AddIfAny(statements, current);
                current = new List<Token>();
                continue;
            }

            if (i > 0 && StartsStatement(tokens, i))
            {
                AddIfAny(statements, current);
                current = new List<Token>();
            }

            current.Add(token);
        }

        AddIfAny(statements, current);
        return statements;
    }

    /// <summary>
    /// Words that start a statement the model could express, or one that runs other SQL, so text
    /// without <c>;</c> between statements cannot hide one behind a statement with no EF API.
    /// </summary>
    private static readonly ImmutableArray<string> StatementStarts = ImmutableArray.Create("CREATE", "ALTER", "DROP", "COMMENT", "EXEC", "EXECUTE");

    /// <summary>
    /// Whether the token at <paramref name="index"/> is a <see cref="StatementStarts"/> word that
    /// starts a statement. After <c>GRANT</c>, <c>REVOKE</c> or a comma it names a privilege,
    /// <c>EXECUTE FUNCTION</c> or <c>EXECUTE PROCEDURE</c> is the action of a PostgreSQL trigger,
    /// and <c>COMMENT</c> not followed by <c>ON</c> is a column a backfill or a view names.
    /// </summary>
    private static bool StartsStatement(IReadOnlyList<Token> tokens, int index)
    {
        var previous = tokens[index - 1];
        var token = tokens[index];
        var namesPrivilege = previous.IsWord("GRANT") || previous.IsWord("REVOKE") || previous is { Kind: TokenKind.Symbol, Text: "," };
        var triggerAction = token.IsWord("EXECUTE") && (NextIsWord(tokens, index, "FUNCTION") || NextIsWord(tokens, index, "PROCEDURE"));
        var commentColumn = token.IsWord("COMMENT") && !NextIsWord(tokens, index, "ON");
        return StatementStarts.Any(token.IsWord) && !namesPrivilege && !triggerAction && !commentColumn;
    }

    private static bool NextIsWord(IReadOnlyList<Token> tokens, int index, string word) =>
        index + 1 < tokens.Count && tokens[index + 1].IsWord(word);

    private static void AddIfAny(List<IReadOnlyList<Token>> statements, List<Token> statement)
    {
        if (statement.Count > 0)
        {
            statements.Add(statement);
        }
    }

    /// <summary>
    /// The tokens of <paramref name="sql"/> with comments dropped, or <see langword="null"/> when
    /// it ends inside a string, a quoted identifier, a dollar-quoted body or a block comment, or
    /// holds a quote whose end cannot be found safely.
    /// </summary>
    private static List<Token>? Tokenize(string sql)
    {
        var tokens = new List<Token>();
        for (var start = 0; start < sql.Length;)
        {
            var (token, next) = Read(sql, start);
            if (next < 0)
            {
                return null;
            }

            if (token is { } read)
            {
                tokens.Add(read);
            }

            start = next;
        }

        return tokens;
    }

    /// <summary>
    /// The token at <paramref name="start"/>, <see langword="null"/> for whitespace or a comment,
    /// and the index after it, which is <c>-1</c> when the token never closes or its end cannot be
    /// found safely.
    /// </summary>
    private static (Token? Token, int Next) Read(string sql, int start)
    {
        var c = sql[start];
        if (char.IsWhiteSpace(c))
        {
            return (null, start + 1);
        }

        if (c == '-' && At(sql, start + 1, '-'))
        {
            var lineEnd = sql.IndexOf('\n', start);
            return (null, lineEnd < 0 ? sql.Length : lineEnd + 1);
        }

        if (c == '$' && DollarTag(sql, start) is { } tag)
        {
            return Enclosed(sql, start, tag.Length, tag, TokenKind.Literal);
        }

        if (IsWordChar(c))
        {
            return Word(sql, start);
        }

        return c switch
        {
            '/' when At(sql, start + 1, '*') => (null, BlockCommentEnd(sql, start)),
            '\'' => Unescaped(Enclosed(sql, start, 1, "'", TokenKind.Literal), "\\"),
            '"' => Enclosed(sql, start, 1, "\"", TokenKind.Name),
            '[' => Unescaped(Enclosed(sql, start, 1, "]", TokenKind.Name), "'", "\"", "$", "--", "/*"),
            _ => (new Token(TokenKind.Symbol, c.ToString()), start + 1),
        };
    }

    /// <summary>
    /// The name or keyword at <paramref name="start"/>. After its first character a name may hold
    /// <c>$</c>, so <c>a$b$</c> is one name and opens no dollar-quoted body. A lone <c>E</c> before a
    /// quote opens an escape string, where <c>\'</c> does not close it, so it cannot be read.
    /// </summary>
    private static (Token? Token, int Next) Word(string sql, int start)
    {
        var end = start + 1;
        while (end < sql.Length && (IsWordChar(sql[end]) || sql[end] == '$'))
        {
            end++;
        }

        var word = sql.Substring(start, end - start);
        return word is "E" or "e" && At(sql, end, '\'') ? (null, -1) : (new Token(TokenKind.Name, word), end);
    }

    /// <summary>
    /// <paramref name="read"/>, or unreadable when its text holds any of <paramref name="hazards"/>:
    /// a string with a backslash may have ended at an escaped quote, and a bracket holding a quote
    /// or a comment is an array subscript whose <c>]</c> may sit inside it.
    /// </summary>
    private static (Token? Token, int Next) Unescaped((Token? Token, int Next) read, params string[] hazards) =>
        read.Token is { } token && hazards.Any(hazard => token.Text.IndexOf(hazard, 1, StringComparison.Ordinal) >= 0)
            ? (null, -1)
            : read;

    /// <summary>
    /// The index after the block comment opening at <paramref name="start"/>, or <c>-1</c> when it
    /// never closes. Block comments nest, as both PostgreSQL and SQL Server read them.
    /// </summary>
    private static int BlockCommentEnd(string sql, int start)
    {
        var depth = 0;
        for (var i = start; i + 1 < sql.Length; i++)
        {
            if (sql[i] == '/' && sql[i + 1] == '*')
            {
                depth++;
                i++;
            }
            else if (sql[i] == '*' && sql[i + 1] == '/')
            {
                depth--;
                i++;
                if (depth == 0)
                {
                    return i + 1;
                }
            }
        }

        return -1;
    }

    /// <summary>
    /// The span from <paramref name="start"/> through the first <paramref name="close"/> after the
    /// opening <paramref name="openLength"/> characters, as a token of <paramref name="kind"/>.
    /// </summary>
    private static (Token? Token, int Next) Enclosed(string sql, int start, int openLength, string close, TokenKind kind)
    {
        var end = sql.IndexOf(close, start + openLength, StringComparison.Ordinal);
        if (end < 0)
        {
            return (null, -1);
        }

        var next = end + close.Length;
        return (new Token(kind, sql.Substring(start, next - start)), next);
    }

    /// <summary>
    /// The opening <c>$tag$</c> at <paramref name="start"/>, <c>$$</c> included. A <c>$</c>
    /// followed by a digit is a positional parameter, not a tag.
    /// </summary>
    private static string? DollarTag(string sql, int start)
    {
        if (start + 1 < sql.Length && char.IsDigit(sql[start + 1]))
        {
            return null;
        }

        var end = start + 1;
        while (end < sql.Length && IsWordChar(sql[end]))
        {
            end++;
        }

        return At(sql, end, '$') ? sql.Substring(start, end + 1 - start) : null;
    }

    private static bool At(string sql, int index, char c) => index < sql.Length && sql[index] == c;

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    private enum TokenKind
    {
        /// <summary>A keyword or a name, quoted or not.</summary>
        Name,

        /// <summary>A string or dollar-quoted body.</summary>
        Literal,

        /// <summary>Any other single character.</summary>
        Symbol,
    }

    private readonly struct Token
    {
        public Token(TokenKind kind, string text)
        {
            Kind = kind;
            Text = text;
        }

        public TokenKind Kind { get; }

        public string Text { get; }

        public bool IsWord(string word) =>
            Kind == TokenKind.Name && string.Equals(Text, word, StringComparison.OrdinalIgnoreCase);
    }
}
