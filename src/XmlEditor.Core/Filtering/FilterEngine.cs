using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using XmlEditor.Core.Model;
using XmlEditor.Core.Parsing;

namespace XmlEditor.Core.Filtering;

public sealed class FilterEngine
{
    private readonly XmlIndex _index;
    private readonly Dictionary<long, Regex> _regexCache = new();

    public FilterEngine(XmlIndex index) { _index = index; }

    public bool Evaluate(XmlNodeRecord node, FilterCondition condition) =>
        condition switch
        {
            TagCondition t => EvalString(node.LocalName, t.Operator, t.Value, t),
            ValueCondition v => EvalString(node.InlineText ?? "", v.Operator, v.Value, v),
            AttributeCondition a => EvalAttribute(node, a),
            ChildValueCondition c => EvalChildValue(node, c),
            AndCondition and => and.Children.All(ch => Evaluate(node, ch)),
            OrCondition or => or.Children.Any(ch => Evaluate(node, ch)),
            NotCondition not => not.Inner is null || !Evaluate(node, not.Inner),
            _ => false,
        };

    public IEnumerable<XmlNodeRecord> Find(FilterCondition condition)
    {
        foreach (var n in _index.EnumerateAll())
            if (Evaluate(n, condition)) yield return n;
    }

    private bool EvalAttribute(XmlNodeRecord node, AttributeCondition cond)
    {
        var raw = node.GetAttribute(cond.AttributeName);
        if (cond.Operator == FilterOperator.Exists) return raw is not null;
        if (raw is null) return false;
        return EvalString(raw, cond.Operator, cond.Value, cond);
    }

    private bool EvalChildValue(XmlNodeRecord node, ChildValueCondition cond)
    {
        foreach (var child in _index.GetChildren(node.Id))
        {
            if (!string.Equals(child.LocalName, cond.ChildName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (EvalString(child.InlineText ?? "", cond.Operator, cond.Value, cond))
                return true;
        }
        return false;
    }

    private bool EvalString(string actual, FilterOperator op, string expected, FilterCondition tag)
    {
        switch (op)
        {
            case FilterOperator.Equals:
                return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
            case FilterOperator.NotEquals:
                return !string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
            case FilterOperator.Contains:
                return actual.Contains(expected, StringComparison.OrdinalIgnoreCase);
            case FilterOperator.StartsWith:
                return actual.StartsWith(expected, StringComparison.OrdinalIgnoreCase);
            case FilterOperator.EndsWith:
                return actual.EndsWith(expected, StringComparison.OrdinalIgnoreCase);
            case FilterOperator.Matches:
                return GetRegex(tag, expected).IsMatch(actual);
            case FilterOperator.Less:
            case FilterOperator.LessOrEqual:
            case FilterOperator.Greater:
            case FilterOperator.GreaterOrEqual:
                return EvalNumeric(actual, op, expected);
            case FilterOperator.Exists:
                return !string.IsNullOrEmpty(actual);
            default:
                return false;
        }
    }

    private static bool EvalNumeric(string actual, FilterOperator op, string expected)
    {
        if (!double.TryParse(actual, NumberStyles.Any, CultureInfo.InvariantCulture, out var a)) return false;
        if (!double.TryParse(expected, NumberStyles.Any, CultureInfo.InvariantCulture, out var b)) return false;
        return op switch
        {
            FilterOperator.Less => a < b,
            FilterOperator.LessOrEqual => a <= b,
            FilterOperator.Greater => a > b,
            FilterOperator.GreaterOrEqual => a >= b,
            _ => false,
        };
    }

    private Regex GetRegex(FilterCondition key, string pattern)
    {
        var hash = (long)key.GetHashCode() * 31 + pattern.GetHashCode();
        if (_regexCache.TryGetValue(hash, out var r)) return r;
        r = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled);
        _regexCache[hash] = r;
        return r;
    }
}
