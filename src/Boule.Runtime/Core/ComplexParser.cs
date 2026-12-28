using System.Text;

namespace Boule.Runtime;

public static partial class RT
{
    /// <summary>String#to_c, or Kernel#Complex if strict, which gives nil for a text that is no number. After CRuby's complex.c.</summary>
    static Value ParseComplex(RString text, bool strict)
    {
        var parser = new ComplexParser(Encoding.Latin1.GetString(text.Sp), strict);
        parser.SkipSpace();
        bool ok = parser.Read(out var number);
        parser.SkipSpace();
        return strict && !(ok && parser.AtEnd) ? Nil : number;
    }

    struct ComplexParser(string text, bool strict)
    {
        int at = 0;
        readonly StringBuilder digits = new();

        readonly char Next => at < text.Length ? text[at] : '\0';

        public readonly bool AtEnd => at == text.Length;

        public void SkipSpace()
        {
            while (Next is ' ' or >= '\t' and <= '\r')
                at++;
        }

        readonly bool IsUnit => Next is 'i' or 'I' or 'j' or 'J';

        static Value Rect(Value real, Value imaginary) => Send(CObject.K["Complex"], "rect", real, imaginary);

        /// <summary>False if something follows that does not belong to a number; it is then the number before it.</summary>
        public bool Read(out Value number)
        {
            char sign = Sign();
            if (IsUnit)
            {
                at++;
                number = Rect(0L, sign == '-' ? -1L : 1L);
                return true;
            }
            bool ok = Rational();
            var first = Number();
            number = Rect(first, 0L);
            if (!ok)
                return false;
            if (IsUnit)
            {
                at++;
                number = Rect(0L, first);
                return true;
            }
            if (Next == '@')
            {
                at++;
                Sign();
                ok = Rational();
                if (digits.Length == 0 || !char.IsAsciiDigit(digits[^1]))
                    return false;
                number = Send(CObject.K["Complex"], "polar", first, Number());
                return ok;
            }
            if (Next is not ('+' or '-'))
                return true;
            sign = Sign();
            Value second = sign == '-' ? -1L : 1L;
            if (!IsUnit)
            {
                if (!Rational())
                    return false;
                second = Number();
            }
            if (!IsUnit)
                return false;
            at++;
            number = Rect(first, second);
            return true;
        }

        char Sign()
        {
            if (Next is not ('+' or '-'))
                return '?';
            digits.Append(Next);
            return text[at++];
        }

        /// <summary>What has been read since the last call.</summary>
        readonly Value Number()
        {
            var s = digits.ToString();
            digits.Clear();
            return s.Contains('/') ? Send(new RString(s), "to_r")
                : s.AsSpan().ContainsAny(".eE") ? ParseFloat(new RString(s), false) ?? 0.0
                : Send(new RString(s), "to_i");
        }

        bool Rational() => Real() && (Next != '/' || Part());

        bool Real()
        {
            if (Next != '.' && !Digits())
                return false;
            if (Next == '.' && !Part())
                return false;
            return Next is not ('e' or 'E') || Part(true);
        }

        /// <summary>A sign such as . or / and the digits after it. Without digits, it does not belong to the number.</summary>
        bool Part(bool signed = false)
        {
            digits.Append(Next);
            at++;
            if (signed)
                Sign();
            if (Digits())
                return true;
            digits.Length--;
            return false;
        }

        bool Digits()
        {
            if (!char.IsAsciiDigit(Next))
                return false;
            bool underscore = true;
            for (; char.IsAsciiDigit(Next) || Next == '_'; at++)
                if (Next != '_')
                {
                    digits.Append(Next);
                    underscore = false;
                }
                else if (!underscore)
                    underscore = true;
                else if (strict)
                    return false;
                else
                    break;
            if (underscore)
                do
                    at--;
                while (Next == '_');
            return true;
        }
    }
}
