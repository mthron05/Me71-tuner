using System.Globalization;

namespace Me71Tuner.Core.Xdf;

/// <summary>
/// A small parser for TunerPro MATH equations such as "0.75 * X", "0.023438 * X + -48" or "307432 / X".
/// Only the variable X, numbers, + - * /, unary minus and parentheses are supported.
/// </summary>
public sealed class Expression
{
    private readonly Node _root;

    public string Text { get; }

    private Expression(string text, Node root)
    {
        Text = text;
        _root = root;
    }

    public static Expression Identity { get; } = Parse("X");

    public static Expression Parse(string text)
    {
        var parser = new Parser(text);
        var node = parser.ParseExpression();
        parser.ExpectEnd();
        return new Expression(text, node);
    }

    public static bool TryParse(string text, out Expression? expression)
    {
        try
        {
            expression = Parse(text);
            return true;
        }
        catch (FormatException)
        {
            expression = null;
            return false;
        }
    }

    public double Evaluate(double x) => _root.Eval(x);

    /// <summary>
    /// The same equation applied to <c>X * factor</c>. Used when a patch stores a value at a different scale
    /// (e.g. half the raw number) but the real-world value must read the same.
    /// </summary>
    public Expression WithInputScaled(double factor)
    {
        var scaled = "(X*" + factor.ToString("R", CultureInfo.InvariantCulture) + ")";
        var text = string.Concat(Text.Select(c => c is 'X' or 'x' ? scaled : c.ToString()));
        return Parse(text);
    }

    private abstract class Node
    {
        public abstract double Eval(double x);
    }

    private sealed class Num(double value) : Node
    {
        public override double Eval(double x) => value;
    }

    private sealed class Var : Node
    {
        public override double Eval(double x) => x;
    }

    private sealed class Neg(Node inner) : Node
    {
        public override double Eval(double x) => -inner.Eval(x);
    }

    private sealed class Bin(char op, Node left, Node right) : Node
    {
        public override double Eval(double x)
        {
            var l = left.Eval(x);
            var r = right.Eval(x);
            return op switch
            {
                '+' => l + r,
                '-' => l - r,
                '*' => l * r,
                '/' => l / r,
                _ => throw new InvalidOperationException($"Unknown operator {op}"),
            };
        }
    }

    private sealed class Parser(string text)
    {
        private int _pos;

        public Node ParseExpression()
        {
            var left = ParseTerm();
            while (true)
            {
                SkipSpace();
                if (Peek() is '+' or '-')
                {
                    var op = text[_pos++];
                    left = new Bin(op, left, ParseTerm());
                }
                else
                {
                    return left;
                }
            }
        }

        private Node ParseTerm()
        {
            var left = ParseUnary();
            while (true)
            {
                SkipSpace();
                if (Peek() is '*' or '/')
                {
                    var op = text[_pos++];
                    left = new Bin(op, left, ParseUnary());
                }
                else
                {
                    return left;
                }
            }
        }

        private Node ParseUnary()
        {
            SkipSpace();
            if (Peek() == '-')
            {
                _pos++;
                return new Neg(ParseUnary());
            }
            if (Peek() == '+')
            {
                _pos++;
                return ParseUnary();
            }
            return ParsePrimary();
        }

        private Node ParsePrimary()
        {
            SkipSpace();
            var c = Peek();
            if (c == '(')
            {
                _pos++;
                var inner = ParseExpression();
                SkipSpace();
                if (Peek() != ')')
                {
                    throw new FormatException($"Missing ')' in equation \"{text}\"");
                }
                _pos++;
                return inner;
            }
            if (c is 'X' or 'x')
            {
                _pos++;
                return new Var();
            }
            if (char.IsDigit(c) || c == '.')
            {
                var start = _pos;
                while (_pos < text.Length && (char.IsDigit(text[_pos]) || text[_pos] == '.' || text[_pos] is 'e' or 'E'
                       || ((text[_pos] is '+' or '-') && _pos > start && text[_pos - 1] is 'e' or 'E')))
                {
                    _pos++;
                }
                var token = text[start.._pos];
                if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                {
                    throw new FormatException($"Bad number \"{token}\" in equation \"{text}\"");
                }
                return new Num(value);
            }
            throw new FormatException($"Unsupported equation \"{text}\" (only X, numbers and + - * / are supported)");
        }

        public void ExpectEnd()
        {
            SkipSpace();
            if (_pos != text.Length)
            {
                throw new FormatException($"Unsupported equation \"{text}\"");
            }
        }

        private char Peek() => _pos < text.Length ? text[_pos] : '\0';

        private void SkipSpace()
        {
            while (_pos < text.Length && char.IsWhiteSpace(text[_pos]))
            {
                _pos++;
            }
        }
    }
}
