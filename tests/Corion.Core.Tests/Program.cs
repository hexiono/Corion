using Corion.Shell;

internal static class Program
{
    private static int assertions;
    private static void Check(bool condition, string message)
    {
        assertions++;
        if (!condition) throw new Exception("FAIL: " + message);
    }

    private static int Main()
    {
        try
        {
            // === CalculatorEngine tests ===
            void Calc(string expression, double expected, bool degrees = true)
            {
                Check(CalculatorEngine.TryCalculate(expression, degrees, out var result, out _), expression + " parses");
                Check(Math.Abs(result - expected) <= Math.Max(1e-10, Math.Abs(expected) * 1e-10),
                    expression + " result (expected " + expected + ", got " + result + ")");
            }
            Calc("2+3*4", 14);
            Calc("(2+3)*4", 20);
            Calc("20% of 80", 16);
            Calc("2^3^2", 512);
            Calc("-2^2", -4);
            Calc("2^-3", 0.125);
            Calc("sqrt(81)+log(100)+ln(e)", 12);
            Calc("5!", 120);
            Calc("abs(-3)+exp(0)", 4);

            foreach (var invalid in new[] { "1/0", "sqrt(-1)", "log(0)", "foo(2)", "1+" })
                Check(!CalculatorEngine.TryCalculate(invalid, true, out _, out var error) && error.Length > 0,
                    "Reject " + invalid);

            // === CleanLink tests ===
            Check(CleanLink.TryClean("https://example.com/page?utm_source=facebook", out var cleaned1),
                "CleanLink cleans tracking params");
            Check(!cleaned1.Contains("utm_source"), "CleanLink removes utm_source");

            Check(CleanLink.TryClean("https://example.com/page", out var cleaned2),
                "CleanLink accepts clean URL");
            Check(cleaned2 == "https://example.com/page", "CleanLink preserves clean URL");

            Check(!CleanLink.TryClean("not a url", out _), "CleanLink rejects invalid URL");

            // === NavigationRouter tests ===
            Check(NavigationRouter.IsSearch("weather in london"), "NavigationRouter detects search");
            Check(!NavigationRouter.IsSearch("https://example.com"), "NavigationRouter rejects URL as search");

            var resolved = NavigationRouter.Resolve("weather in london");
            Check(resolved != null && resolved.Contains("weather"), "NavigationRouter resolves search query");

            // === AddressCalculator tests ===
            Check(AddressCalculator.TryCalculate("2 + 3", out var addrResult), "AddressCalculator calculates");
            Check(addrResult == "5", "AddressCalculator result is 5");

            Console.WriteLine($"All {assertions} assertions passed.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }
}
