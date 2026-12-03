using System.Globalization;

namespace ExcalidrawZ.Storage.AI;

/// <summary>A bounded arithmetic parser; never evaluates code or accesses the filesystem.</summary>
public sealed class ArithmeticExpression
{
    private readonly string text;
    private int index;
    private int depth;
    private ArithmeticExpression(string expression) => text = expression;
    public static double Evaluate(string expression)
    {
        if (expression.Length > 2048) throw new ArgumentException("The expression is too long.");
        var parser = new ArithmeticExpression(expression); double result = parser.Sum(); parser.Whitespace();
        if (parser.index != expression.Length || !double.IsFinite(result)) throw new ArgumentException("Enter a finite arithmetic expression.");
        return result;
    }
    private void Whitespace() { while (index < text.Length && char.IsWhiteSpace(text[index])) index++; }
    private bool Take(char c) { Whitespace(); if (index >= text.Length || text[index] != c) return false; index++; return true; }
    private double Sum() { double value = Product(); while (true) { if (Take('+')) value += Product(); else if (Take('-')) value -= Product(); else return value; } }
    private double Product() { double value = Power(); while (true) { if (Take('*')) value *= Power(); else if (Take('/')) value /= Power(); else if (Take('%')) value %= Power(); else return value; } }
    private double Power()
    {
        if (++depth > 64) throw new ArgumentException("The expression is too deeply nested.");
        try
        {
            if (Take('+')) return Power(); if (Take('-')) return -Power();
            double value;
            if (Take('(')) { value = Sum(); if (!Take(')')) throw new ArgumentException("Close the parentheses."); }
            else
            {
                Whitespace(); int start = index;
                while (index < text.Length && (char.IsAsciiDigit(text[index]) || text[index] == '.')) index++;
                if (index < text.Length && text[index] is 'e' or 'E') { index++; if (index < text.Length && text[index] is '+' or '-') index++; while (index < text.Length && char.IsAsciiDigit(text[index])) index++; }
                if (!double.TryParse(text[start..index], NumberStyles.Float, CultureInfo.InvariantCulture, out value)) throw new ArgumentException("Use numbers and arithmetic operators only.");
            }
            return Take('^') ? Math.Pow(value, Power()) : value;
        }
        finally { depth--; }
    }
}
