using System.Globalization;

namespace EdgeKit.Module.Calculation.Services;

/// <summary>
/// Lightweight, zero-dependency recursive-descent mathematical expression evaluator
/// supporting standard arithmetic, parentheses, powers, factorials, constants, and scientific functions.
/// </summary>
public static class MathExpressionEvaluator
{
    private const int MaxExpressionLength = 512;
    private const int MaxRecursionDepth = 64;

    public static double Evaluate(string expression, bool useDegrees = true)
    {
        if (string.IsNullOrWhiteSpace(expression)) return 0;
        if (expression.Length > MaxExpressionLength)
            throw new FormatException("Expression too long");

        var normalized = expression
            .Replace("×", "*")
            .Replace("÷", "/")
            .Replace("−", "-")
            .Replace(",", ".")
            .Replace("π", "pi")
            .Replace("√", "sqrt");

        var parser = new Parser(normalized, useDegrees);
        var result = parser.ParseExpression();
        parser.SkipWhitespace();
        if (!parser.IsAtEnd)
            throw new FormatException("Unexpected token");

        if (double.IsNaN(result) || double.IsInfinity(result))
            throw new ArithmeticException("Invalid result");

        return result;
    }

    public static string FormatNumber(double value)
    {
        if (Math.Abs(value) < 1e-12) value = 0;
        if (Math.Abs(value) >= 1e12 || (Math.Abs(value) > 0 && Math.Abs(value) < 1e-7))
            return value.ToString("G10", CultureInfo.InvariantCulture);

        return Math.Round(value, 10).ToString("0.##########", CultureInfo.InvariantCulture);
    }

    private sealed class Parser
    {
        private readonly string _src;
        private readonly bool _deg;
        private int _pos;
        private int _depth;

        public Parser(string src, bool deg)
        {
            _src = src;
            _deg = deg;
        }

        private void EnterDepth()
        {
            if (++_depth > MaxRecursionDepth)
                throw new FormatException("Expression nesting too deep");
        }

        private void ExitDepth() => _depth--;

        public bool IsAtEnd => _pos >= _src.Length;

        public void SkipWhitespace()
        {
            while (_pos < _src.Length && char.IsWhiteSpace(_src[_pos])) _pos++;
        }

        private char Peek()
        {
            SkipWhitespace();
            return _pos < _src.Length ? _src[_pos] : '\0';
        }

        private bool Match(char c)
        {
            if (Peek() == c)
            {
                _pos++;
                return true;
            }
            return false;
        }

        public double ParseExpression()
        {
            EnterDepth();
            try
            {
                var left = ParseTerm();
                while (true)
                {
                    if (Match('+')) left += ParseTerm();
                    else if (Match('-')) left -= ParseTerm();
                    else break;
                }
                return left;
            }
            finally
            {
                ExitDepth();
            }
        }

        private double ParseTerm()
        {
            var left = ParsePower();
            while (true)
            {
                if (Match('*')) left *= ParsePower();
                else if (Match('/'))
                {
                    var right = ParsePower();
                    if (Math.Abs(right) < 1e-15) throw new DivideByZeroException();
                    left /= right;
                }
                else if (Match('%'))
                {
                    var right = ParsePower();
                    left = right == 0 ? left / 100.0 : left % right;
                }
                else
                {
                    // Implicit multiplication: e.g. 2pi, 3(4+5), (2)(3)
                    var next = Peek();
                    if (next == '(' || char.IsLetter(next))
                    {
                        left *= ParsePower();
                    }
                    else break;
                }
            }
            return left;
        }

        private double ParsePower()
        {
            EnterDepth();
            try
            {
                var baseVal = ParseUnary();
                if (Match('^'))
                {
                    var exp = ParsePower(); // Right-associative
                    return Math.Pow(baseVal, exp);
                }
                return baseVal;
            }
            finally
            {
                ExitDepth();
            }
        }

        private double ParseUnary()
        {
            EnterDepth();
            try
            {
                if (Match('+')) return ParseUnary();
                if (Match('-')) return -ParseUnary();
                return ParsePostfix();
            }
            finally
            {
                ExitDepth();
            }
        }

        private double ParsePostfix()
        {
            var val = ParsePrimary();
            while (true)
            {
                if (Match('!'))
                {
                    val = Factorial(val);
                }
                else break;
            }
            return val;
        }

        private double ParsePrimary()
        {
            var ch = Peek();

            if (Match('('))
            {
                var inner = ParseExpression();
                Match(')'); // Be forgiving if user omitted closing parenthesis
                return inner;
            }

            if (char.IsDigit(ch) || ch == '.')
            {
                return ParseNumber();
            }

            if (char.IsLetter(ch))
            {
                var ident = ParseIdentifier().ToLowerInvariant();
                if (ident == "pi") return Math.PI;
                if (ident == "e") return Math.E;

                double arg;
                if (Match('('))
                {
                    arg = ParseExpression();
                    Match(')');
                }
                else
                {
                    arg = ParseUnary();
                }

                return ApplyFunction(ident, arg);
            }

            throw new FormatException($"Unexpected character '{ch}'");
        }

        private double ParseNumber()
        {
            SkipWhitespace();
            var start = _pos;
            var hasDot = false;

            while (_pos < _src.Length)
            {
                var c = _src[_pos];
                if (char.IsDigit(c))
                {
                    _pos++;
                }
                else if (c == '.' && !hasDot)
                {
                    hasDot = true;
                    _pos++;
                }
                else break;
            }

            // Scientific notation like 1.5e-4
            if (_pos < _src.Length && (_src[_pos] == 'e' || _src[_pos] == 'E'))
            {
                var saved = _pos;
                _pos++;
                if (_pos < _src.Length && (_src[_pos] == '+' || _src[_pos] == '-')) _pos++;
                var expStart = _pos;
                while (_pos < _src.Length && char.IsDigit(_src[_pos])) _pos++;
                if (_pos == expStart) _pos = saved; // Not scientific notation, backtrack for constant 'e'
            }

            var slice = _src[start.._pos];
            return double.Parse(slice, CultureInfo.InvariantCulture);
        }

        private string ParseIdentifier()
        {
            SkipWhitespace();
            var start = _pos;
            while (_pos < _src.Length && char.IsLetter(_src[_pos])) _pos++;
            return _src[start.._pos];
        }

        private double ApplyFunction(string fn, double arg)
        {
            var rad = _deg ? arg * Math.PI / 180.0 : arg;
            return fn switch
            {
                "sin" => Math.Sin(rad),
                "cos" => Math.Cos(rad),
                "tan" => Math.Tan(rad),
                "asin" => _deg ? Math.Asin(arg) * 180.0 / Math.PI : Math.Asin(arg),
                "acos" => _deg ? Math.Acos(arg) * 180.0 / Math.PI : Math.Acos(arg),
                "atan" => _deg ? Math.Atan(arg) * 180.0 / Math.PI : Math.Atan(arg),
                "sqrt" => arg < 0 ? throw new ArithmeticException() : Math.Sqrt(arg),
                "log" => arg <= 0 ? throw new ArithmeticException() : Math.Log10(arg),
                "ln" => arg <= 0 ? throw new ArithmeticException() : Math.Log(arg),
                "abs" => Math.Abs(arg),
                "exp" => Math.Exp(arg),
                _ => throw new FormatException($"Unknown function '{fn}'")
            };
        }

        private static double Factorial(double n)
        {
            if (n < 0 || n > 170 || Math.Abs(n - Math.Round(n)) > 1e-9)
                throw new ArithmeticException("Invalid factorial");
            var k = (int)Math.Round(n);
            double res = 1;
            for (var i = 2; i <= k; i++) res *= i;
            return res;
        }
    }
}
