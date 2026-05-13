using System;
using System.Collections.Generic;
using System.Text;

namespace XmlEditor.Core.Filtering;

/// <summary>
/// Parses textual filter expressions like:
///   tag = "book" AND price &gt; 10 AND author CONTAINS "John"
/// Identifiers: <c>tag</c>, <c>value</c>, <c>@attrName</c>, or a bareword which
/// is treated as a child element name. Operators: =, !=, &lt;, &gt;, &lt;=, &gt;=,
/// CONTAINS, STARTSWITH, ENDSWITH, MATCHES, EXISTS.
/// </summary>
public sealed class FilterParser
{
    public static FilterCondition Parse(string text)
    {
        var tokens = Tokenize(text);
        var p = new FilterParser(tokens);
        var expr = p.ParseOr();
        if (p._pos != tokens.Count)
            throw new FormatException($"Unexpected token at position {tokens[p._pos].Position}: '{tokens[p._pos].Text}'");
        return expr;
    }

    private readonly List<Token> _tokens;
    private int _pos;
    private FilterParser(List<Token> tokens) { _tokens = tokens; }

    private FilterCondition ParseOr()
    {
        var left = ParseAnd();
        while (Match(TokenKind.Keyword, "OR"))
        {
            var right = ParseAnd();
            if (left is OrCondition or) or.Children.Add(right);
            else left = new OrCondition { Children = { left, right } };
        }
        return left;
    }

    private FilterCondition ParseAnd()
    {
        var left = ParseNot();
        while (Match(TokenKind.Keyword, "AND"))
        {
            var right = ParseNot();
            if (left is AndCondition and) and.Children.Add(right);
            else left = new AndCondition { Children = { left, right } };
        }
        return left;
    }

    private FilterCondition ParseNot()
    {
        if (Match(TokenKind.Keyword, "NOT"))
            return new NotCondition { Inner = ParseNot() };
        return ParseAtom();
    }

    private FilterCondition ParseAtom()
    {
        if (Match(TokenKind.Punct, "("))
        {
            var inner = ParseOr();
            Expect(TokenKind.Punct, ")");
            return inner;
        }
        return ParseComparison();
    }

    private FilterCondition ParseComparison()
    {
        var idTok = Take();
        if (idTok.Kind != TokenKind.Identifier && idTok.Kind != TokenKind.Attribute)
            throw new FormatException($"Expected identifier at position {idTok.Position}, got '{idTok.Text}'");

        var op = ParseOperator();

        // EXISTS takes no value
        if (op == FilterOperator.Exists)
            return BuildCondition(idTok, op, "");

        var valTok = Take();
        if (valTok.Kind != TokenKind.String && valTok.Kind != TokenKind.Number && valTok.Kind != TokenKind.Identifier)
            throw new FormatException($"Expected value at position {valTok.Position}, got '{valTok.Text}'");

        return BuildCondition(idTok, op, valTok.Text);
    }

    private FilterCondition BuildCondition(Token id, FilterOperator op, string value)
    {
        if (id.Kind == TokenKind.Attribute)
            return new AttributeCondition { AttributeName = id.Text, Operator = op, Value = value };
        return id.Text.ToLowerInvariant() switch
        {
            "tag" or "name" => new TagCondition { Operator = op, Value = value },
            "value" or "text" => new ValueCondition { Operator = op, Value = value },
            _ => new ChildValueCondition { ChildName = id.Text, Operator = op, Value = value },
        };
    }

    private FilterOperator ParseOperator()
    {
        var t = Take();
        if (t.Kind == TokenKind.Operator)
            return t.Text switch
            {
                "=" => FilterOperator.Equals,
                "!=" => FilterOperator.NotEquals,
                "<" => FilterOperator.Less,
                "<=" => FilterOperator.LessOrEqual,
                ">" => FilterOperator.Greater,
                ">=" => FilterOperator.GreaterOrEqual,
                _ => throw new FormatException($"Unknown operator '{t.Text}'"),
            };
        if (t.Kind == TokenKind.Keyword)
            return t.Text.ToUpperInvariant() switch
            {
                "CONTAINS" => FilterOperator.Contains,
                "STARTSWITH" => FilterOperator.StartsWith,
                "ENDSWITH" => FilterOperator.EndsWith,
                "MATCHES" => FilterOperator.Matches,
                "EXISTS" => FilterOperator.Exists,
                _ => throw new FormatException($"Unexpected keyword '{t.Text}'"),
            };
        throw new FormatException($"Expected operator at position {t.Position}, got '{t.Text}'");
    }

    private Token Take()
    {
        if (_pos >= _tokens.Count)
            throw new FormatException("Unexpected end of expression");
        return _tokens[_pos++];
    }

    private bool Match(TokenKind kind, string text)
    {
        if (_pos < _tokens.Count
            && _tokens[_pos].Kind == kind
            && string.Equals(_tokens[_pos].Text, text, StringComparison.OrdinalIgnoreCase))
        {
            _pos++;
            return true;
        }
        return false;
    }

    private void Expect(TokenKind kind, string text)
    {
        if (!Match(kind, text))
            throw new FormatException($"Expected '{text}' at position {(_pos < _tokens.Count ? _tokens[_pos].Position : -1)}");
    }

    private enum TokenKind { Identifier, Attribute, Operator, String, Number, Keyword, Punct }
    private readonly record struct Token(TokenKind Kind, string Text, int Position);

    private static readonly HashSet<string> Keywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "AND", "OR", "NOT", "CONTAINS", "STARTSWITH", "ENDSWITH", "MATCHES", "EXISTS"
    };

    private static List<Token> Tokenize(string s)
    {
        var list = new List<Token>();
        int i = 0;
        while (i < s.Length)
        {
            var c = s[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '"' || c == '\'')
            {
                int start = i++;
                var sb = new StringBuilder();
                while (i < s.Length && s[i] != c)
                {
                    if (s[i] == '\\' && i + 1 < s.Length) { sb.Append(s[i + 1]); i += 2; }
                    else { sb.Append(s[i]); i++; }
                }
                if (i >= s.Length) throw new FormatException($"Unterminated string at position {start}");
                i++;
                list.Add(new Token(TokenKind.String, sb.ToString(), start));
                continue;
            }
            if (c == '(' || c == ')')
            {
                list.Add(new Token(TokenKind.Punct, c.ToString(), i));
                i++;
                continue;
            }
            if (c == '@')
            {
                int start = i++;
                int j = i;
                while (j < s.Length && (char.IsLetterOrDigit(s[j]) || s[j] == '_' || s[j] == '-' || s[j] == ':'))
                    j++;
                list.Add(new Token(TokenKind.Attribute, s.Substring(i, j - i), start));
                i = j;
                continue;
            }
            if (c == '=' || c == '<' || c == '>' || c == '!')
            {
                int start = i;
                if (i + 1 < s.Length && (s[i + 1] == '=' || (c == '<' && s[i + 1] == '>')))
                {
                    list.Add(new Token(TokenKind.Operator, s.Substring(i, 2), start));
                    i += 2;
                }
                else if (c == '!') throw new FormatException($"Unexpected '!' at {i}");
                else
                {
                    list.Add(new Token(TokenKind.Operator, c.ToString(), start));
                    i++;
                }
                continue;
            }
            if (char.IsDigit(c) || (c == '-' && i + 1 < s.Length && char.IsDigit(s[i + 1])))
            {
                int start = i;
                if (s[i] == '-') i++;
                while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.' || s[i] == 'e' || s[i] == 'E' || s[i] == '+' || s[i] == '-'))
                    i++;
                list.Add(new Token(TokenKind.Number, s.Substring(start, i - start), start));
                continue;
            }
            if (char.IsLetter(c) || c == '_')
            {
                int start = i++;
                while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_' || s[i] == '-' || s[i] == ':'))
                    i++;
                var word = s.Substring(start, i - start);
                list.Add(Keywords.Contains(word)
                    ? new Token(TokenKind.Keyword, word.ToUpperInvariant(), start)
                    : new Token(TokenKind.Identifier, word, start));
                continue;
            }
            throw new FormatException($"Unexpected character '{c}' at position {i}");
        }
        return list;
    }
}
