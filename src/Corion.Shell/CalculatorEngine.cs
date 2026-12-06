using System.Globalization;

namespace Corion.Shell;

/// <summary>A bounded arithmetic grammar. Expressions never execute code or access the network.</summary>
internal static class CalculatorEngine
{
    internal static bool TryCalculate(string expression, bool degrees, out double value, out string error)
    {
        value = 0; error = string.Empty;
        if (string.IsNullOrWhiteSpace(expression) || expression.Length > 1024) { error = "Enter an expression of up to 1,024 characters."; return false; }
        try { value = new Parser(expression, degrees).Parse(); return true; }
        catch (Exception failure) when (failure is FormatException or ArithmeticException)
        { error = failure.Message; return false; }
    }
    internal static string Format(double value) => (value == 0 ? 0 : value).ToString("G14", CultureInfo.InvariantCulture);

    private sealed class Parser(string input, bool degrees)
    {
        private int position, depth, operations;
        internal double Parse() { var value = Expression(); Space(); if (position != input.Length) throw Syntax(); return Finite(value); }
        private double Expression()
        {
            var value = Term();
            while (true)
            {
                if (Take('+')) { Count(); value = Finite(value + Term()); }
                else if (Take('-') || Take('−')) { Count(); value = Finite(value - Term()); }
                else return value;
            }
        }
        private double Term()
        {
            var value = Unary();
            while (true)
            {
                if (Take('*') || Take('×') || TakeWord("of")) { Count(); value = Finite(value * Unary()); }
                else if (Take('/') || Take('÷')) { Count(); var divisor = Unary(); if (divisor == 0) throw new ArithmeticException("Cannot divide by zero."); value = Finite(value / divisor); }
                else if (TakeWord("mod")) { Count(); var divisor = Unary(); if (divisor == 0) throw new ArithmeticException("Cannot divide by zero."); value = Finite(value % divisor); }
                else return value;
            }
        }
        private double Unary()
        {
            Enter();
            try
            {
                if (Take('+')) { Count(); return Unary(); }
                if (Take('-') || Take('−')) { Count(); return -Unary(); }
                var value = Postfix();
                if (Take('^')) { Count(); value = Finite(Math.Pow(value, Unary())); }
                return value;
            }
            finally { depth--; }
        }
        private double Postfix()
        {
            var value = Atom();
            while (true)
            {
                if (Take('%')) { Count(); value /= 100; }
                else if (Take('!'))
                {
                    Count(); if (value < 0 || value > 170 || value != Math.Truncate(value)) throw new ArithmeticException("Factorial needs a whole number from 0 to 170.");
                    var product = 1d; for (var n = 2; n <= (int)value; n++) product *= n; value = Finite(product);
                }
                else return value;
            }
        }
        private double Atom()
        {
            if (Take('(')) { var value = Expression(); if (!Take(')')) throw Syntax("Close the parenthesis."); return value; }
            Space(); var start = position;
            if (position < input.Length && (char.IsAsciiLetter(input[position]) || input[position] is 'π' or '√'))
            {
                while (position < input.Length && (char.IsAsciiLetter(input[position]) || input[position] is 'π' or '√')) position++;
                var name = input[start..position].ToLowerInvariant();
                if (name is "pi" or "π") return Math.PI;
                if (name == "e") return Math.E;
                if (!Take('(')) throw Syntax("Use function parentheses, for example sin(30).");
                Count(); var argument = Expression(); double? second = null;
                if (Take(',')) second = Expression();
                if (!Take(')')) throw Syntax("Close the function parenthesis.");
                if (name == "root" && second is { } degree)
                {
                    if (degree == 0) throw new ArithmeticException("Root degree cannot be zero.");
                    return Finite(argument < 0 && degree == Math.Truncate(degree) && Math.Abs(degree % 2) == 1 ? -Math.Pow(-argument, 1 / degree) : Math.Pow(argument, 1 / degree));
                }
                if (second is not null) throw Syntax("This function takes one argument.");
                // Whole turns come off first, so sin(3600) lands on zero as sin(0) does.
                var angle = degrees ? argument % 360 * Math.PI / 180 : argument;
                var outputScale = degrees ? 180 / Math.PI : 1;
                return Finite(name switch
                {
                    "sin" => NoNoise(Math.Sin(angle)), "cos" => NoNoise(Math.Cos(angle)),
                    "tan" => Math.Abs(Math.Cos(angle)) < 1e-14 ? throw new ArithmeticException("Tangent is undefined at this angle.") : NoNoise(Math.Tan(angle)),
                    "asin" => Math.Asin(argument) * outputScale, "acos" => Math.Acos(argument) * outputScale, "atan" => Math.Atan(argument) * outputScale,
                    "sqrt" or "√" => Math.Sqrt(argument), "ln" => Math.Log(argument), "log" => Math.Log10(argument),
                    "exp" => Math.Exp(argument), "abs" => Math.Abs(argument), "floor" => Math.Floor(argument), "ceil" => Math.Ceiling(argument),
                    _ => throw Syntax("Unknown function. Use sin, cos, tan, asin, acos, atan, sqrt, root, log, ln, exp or abs.")
                });
            }
            var digits = 0;
            while (position < input.Length && (char.IsAsciiDigit(input[position]) || input[position] == '.')) { if (char.IsAsciiDigit(input[position])) digits++; position++; }
            if (digits == 0) throw Syntax("A number or function is missing.");
            if (position < input.Length && input[position] is 'e' or 'E')
            {
                position++; if (position < input.Length && input[position] is '+' or '-') position++;
                var exponent = position; while (position < input.Length && char.IsAsciiDigit(input[position])) position++;
                if (position == exponent) throw Syntax("Enter an exponent after e, for example 1e3.");
            }
            if (!double.TryParse(input.AsSpan(start, position - start), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) throw Syntax();
            return Finite(number);
        }
        // π is not exact in binary, so sin(180) comes out as 1.2E-16 instead of 0.
        private static double NoNoise(double value) => Math.Abs(value) < 1e-14 ? 0 : value;
        private bool Take(char c) { Space(); if (position >= input.Length || input[position] != c) return false; position++; return true; }
        private bool TakeWord(string word)
        {
            Space(); if (position + word.Length > input.Length || !input.AsSpan(position, word.Length).Equals(word, StringComparison.OrdinalIgnoreCase)) return false;
            if (position + word.Length < input.Length && char.IsAsciiLetter(input[position + word.Length])) return false;
            position += word.Length; return true;
        }
        private void Space() { while (position < input.Length && char.IsWhiteSpace(input[position])) position++; }
        private void Count() { if (++operations > 256) throw Syntax("This expression is too complex."); }
        private void Enter() { if (++depth > 32) throw Syntax("Use fewer nested operations."); }
        private static double Finite(double value) => double.IsFinite(value) ? value : throw new ArithmeticException("This calculation has no finite real result.");
        private static FormatException Syntax(string message = "Check the expression and operators.") => new(message);
    }
}
