using System.IO;
using System.Text;

namespace Corion.Shell;

/// <summary>Brave desktop !#if rules, including its documented unknown-condition passthrough.</summary>
internal static class FilterPreprocessor
{
    internal static string Apply(string text, string[] enabled, string[] disabled)
    {
        var yes = new HashSet<string>(enabled, StringComparer.Ordinal);
        var no = new HashSet<string>(disabled, StringComparer.Ordinal);
        var stack = new Stack<(bool Parent, bool? Condition, bool ElseSeen)>();
        var active = true;
        var output = new StringBuilder(text.Length);
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            var directive = line.Trim();
            if (directive.StartsWith("!#if ", StringComparison.Ordinal))
            {
                var condition = new Expression(directive[5..], yes, no).Evaluate();
                stack.Push((active, condition, false));
                active &= condition != false;
            }
            else if (directive == "!#else")
            {
                if (!stack.TryPop(out var branch) || branch.ElseSeen) throw new InvalidDataException("Malformed filter conditional.");
                stack.Push((branch.Parent, branch.Condition, true));
                active = branch.Parent && branch.Condition != true;
            }
            else if (directive == "!#endif")
            {
                if (!stack.TryPop(out var branch)) throw new InvalidDataException("Unmatched filter conditional.");
                active = branch.Parent;
            }
            else if (active) output.AppendLine(line);
        }
        if (stack.Count != 0) throw new InvalidDataException("Unclosed filter conditional.");
        return output.ToString();
    }

    private sealed class Expression(string expression, HashSet<string> yes, HashSet<string> no)
    {
        private int position;
        internal bool? Evaluate()
        {
            var value = Or(); Skip();
            if (position != expression.Length) throw new InvalidDataException("Unsupported filter condition syntax.");
            return value;
        }
        private bool? Or()
        {
            var left = And();
            while (Take("||")) { var right = And(); left = left == true || right == true ? true : left == false && right == false ? false : null; }
            return left;
        }
        private bool? And()
        {
            var left = Atom();
            while (Take("&&")) { var right = Atom(); left = left == false || right == false ? false : left == true && right == true ? true : null; }
            return left;
        }
        private bool? Atom()
        {
            if (Take("!")) { var value = Atom(); return value is null ? null : !value.Value; }
            if (Take("(")) { var value = Or(); if (!Take(")")) throw new InvalidDataException("Unclosed filter condition."); return value; }
            Skip(); var start = position;
            while (position < expression.Length && (char.IsAsciiLetterOrDigit(expression[position]) || expression[position] == '_')) position++;
            if (position == start) throw new InvalidDataException("Missing filter condition.");
            var token = expression[start..position];
            return yes.Contains(token) ? true : no.Contains(token) ? false : null;
        }
        private bool Take(string token)
        {
            Skip();
            if (!expression.AsSpan(position).StartsWith(token, StringComparison.Ordinal)) return false;
            position += token.Length; return true;
        }
        private void Skip() { while (position < expression.Length && char.IsWhiteSpace(expression[position])) position++; }
    }
}
