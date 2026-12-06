using System.Globalization;

namespace Corion.Shell;

/// <summary>Local arithmetic only: bounded decimal parsing, without code execution or network access.</summary>
internal static class AddressCalculator
{
    public static bool TryCalculate(string input, out string result)
    {
        result = string.Empty;
        if (input.Length is 0 or > 256 || !input.Any(char.IsDigit) ||
            !input.Any(character => "+-*/%()×÷−".Contains(character))) return false;
        try
        {
            var parser = new Parser(input);
            var value = parser.Parse();
            result = decimal.Round(value, 12, MidpointRounding.AwayFromZero).ToString("0.############", CultureInfo.InvariantCulture);
            return true;
        }
        catch (Exception error) when (error is FormatException or OverflowException or DivideByZeroException)
        { return false; }
    }

    private sealed class Parser(string input)
    {
        private int position;
        private int depth;
        private int operations;

        public decimal Parse()
        {
            var value = Expression();
            SkipSpaces();
            if (position != input.Length) throw new FormatException();
            return value;
        }

        private decimal Expression()
        {
            var value = Term();
            while (true)
            {
                if (Take('+')) { CountOperation(); value = checked(value + Term()); }
                else if (Take('-') || Take('−')) { CountOperation(); value = checked(value - Term()); }
                else return value;
            }
        }

        private decimal Term()
        {
            var value = Factor();
            while (true)
            {
                if (Take('*') || Take('×') || TakeOf()) { CountOperation(); value = checked(value * Factor()); }
                else if (Take('/') || Take('÷')) { CountOperation(); value /= Factor(); }
                else return value;
            }
        }

        private decimal Factor()
        {
            if (++depth > 16) throw new FormatException();
            try
            {
                decimal value;
                if (Take('+')) { CountOperation(); value = Factor(); }
                else if (Take('-') || Take('−')) { CountOperation(); value = checked(-Factor()); }
                else if (Take('('))
                {
                    value = Expression();
                    if (!Take(')')) throw new FormatException();
                }
                else
                {
                    SkipSpaces();
                    var start = position;
                    while (position < input.Length && (char.IsAsciiDigit(input[position]) || input[position] == '.')) position++;
                    if (position - start is 0 or > 32 || !decimal.TryParse(input.AsSpan(start, position - start),
                        NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)) throw new FormatException();
                }
                if (Take('%')) { CountOperation(); value /= 100; }
                return value;
            }
            finally { depth--; }
        }

        private bool Take(char character)
        {
            SkipSpaces();
            if (position >= input.Length || input[position] != character) return false;
            position++;
            return true;
        }

        private bool TakeOf()
        {
            SkipSpaces();
            if (position + 2 > input.Length || !input.AsSpan(position, 2).Equals("of", StringComparison.OrdinalIgnoreCase)) return false;
            position += 2;
            return true;
        }

        private void SkipSpaces() { while (position < input.Length && char.IsWhiteSpace(input[position])) position++; }
        private void CountOperation() { if (++operations > 64) throw new FormatException(); }
    }
}
