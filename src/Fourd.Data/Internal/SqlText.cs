namespace Fourd.Data.Internal;

/// <param name="Offset">Where it is in the text of its statement.</param>
/// <param name="Length">How long it is.</param>
/// <param name="Name">Without the @; null for a question mark.</param>
internal readonly record struct Placeholder(int Offset, int Length, string? Name);

/// <summary>One statement of a command.</summary>
/// <param name="Text">Without the semicolon.</param>
/// <param name="Keyword">Its first word, in capitals.</param>
/// <param name="ChangesRows">Whether it can change several rows, of which 4D keeps some if it fails.</param>
/// <param name="Placeholders">In their order.</param>
/// <param name="FirstPosition">The number of question marks before it.</param>
internal sealed record SqlStatement(string Text, string Keyword, bool ChangesRows, Placeholder[] Placeholders, int FirstPosition)
{
    internal bool IsSelect => Keyword == "SELECT";
}

/// <summary>
/// Splits a command at its semicolons, as 4D's protocol returns the result of the last statement only, and finds the
/// placeholders. Knows what 4D knows: 'text' and "text" with doubled quotes and no escape character, [names],
/// and both kinds of comment.
/// </summary>
internal static class SqlText
{
    internal static List<SqlStatement> Parse(string sql)
    {
        var statements = new List<SqlStatement>();
        var placeholders = new List<Placeholder>();
        bool? named = null;
        var positions = 0;
        var start = 0;
        var firstPosition = 0;
        var keyword = "";
        var hasContent = false;
        var changesRows = false;
        var hasValues = false;
        var depth = 0; // of parentheses
        var tuples = 0; // after VALUES
        var i = 0;

        void Finish(int end)
        {
            if (hasContent)
            {
                statements.Add(new SqlStatement(sql[start..end], keyword, changesRows, [.. placeholders], firstPosition));
            }
            placeholders.Clear();
            firstPosition = positions;
            keyword = "";
            hasContent = false;
            changesRows = false;
            hasValues = false;
            depth = 0;
            tuples = 0;
        }

        void Classify(string word)
        {
            if (keyword.Length == 0)
            {
                keyword = word;
                changesRows = word is "UPDATE" or "DELETE";
            }
            else if (keyword == "INSERT")
            {
                changesRows |= word == "SELECT";
                hasValues |= word == "VALUES";
            }
        }

        void Add(int offset, int length, string? name)
        {
            if (named is { } before && before != name is not null)
            {
                throw new InvalidOperationException("A command cannot use both @name and ? for its parameters.");
            }
            named = name is not null;
            placeholders.Add(new Placeholder(offset - start, length, name));
        }

        if (sql.Contains('\0'))
        {
            throw new ArgumentException("The command text contains a NUL character.");
        }
        while (i < sql.Length)
        {
            var c = sql[i];
            var next = i + 1 < sql.Length ? sql[i + 1] : '\0';
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }
            if (c == '-' && next == '-')
            {
                i = SkipPast(sql, i + 2, "\n");
                continue;
            }
            if (c == '/' && next == '*')
            {
                i = SkipPast(sql, i + 2, "*/");
                continue;
            }
            if (c == ';')
            {
                Finish(i);
                start = ++i;
                continue;
            }
            hasContent = true;
            switch (c)
            {
                case '\'':
                    i = SkipPast(sql, i + 1, "'"); // a doubled quote simply starts another literal
                    break;
                case '"':
                    i = SkipPast(sql, i + 1, "\"");
                    break;
                case '[':
                    i = SkipPast(sql, i + 1, "]");
                    break;
                case '(':
                    if (depth++ == 0 && hasValues && ++tuples > 1)
                    {
                        changesRows = true;
                    }
                    i++;
                    break;
                case ')':
                    depth--;
                    i++;
                    break;
                case '?':
                    Add(i, 1, null);
                    positions++;
                    i++;
                    break;
                case '@' when IsNamePart(next):
                {
                    var end = i + 1;
                    while (end < sql.Length && IsNamePart(sql[end]))
                    {
                        end++;
                    }
                    Add(i, end - i, sql[(i + 1)..end]);
                    i = end;
                    break;
                }
                default:
                    if (IsNamePart(c))
                    {
                        var end = i + 1;
                        while (end < sql.Length && IsNamePart(sql[end]))
                        {
                            end++;
                        }
                        Classify(sql[i..end].ToUpperInvariant());
                        i = end;
                    }
                    else
                    {
                        i++;
                    }
                    break;
            }
        }
        Finish(sql.Length);
        return statements;
    }

    private static bool IsNamePart(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static int SkipPast(string sql, int from, string end)
    {
        var found = sql.IndexOf(end, from, StringComparison.Ordinal);
        return found < 0 ? sql.Length : found + end.Length;
    }
}
