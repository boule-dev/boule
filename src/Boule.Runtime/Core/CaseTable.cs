using System.Runtime.CompilerServices;
using System.Text;

namespace Boule.Runtime;

/// <summary>The values that some branches of a `case` in a row compare with, all of them literals, to find the branch without comparing with each.</summary>
/// <param name="values">From Describe</param>
[method: CompiledCode]
public sealed class CaseTable(string values)
{
    /// <summary>What Describe has returned.</summary>
    public readonly string Values = values;

    /// <summary>Made when it is first needed, since most programs reach only a few of the `case` in a library.</summary>
    Tables made;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int Find(Value v) => (made ?? (made = new(Values))).Find(v);

    /// <summary>What the constructor wants, so that it can be in a DLL.</summary>
    /// <param name="values">A long, the name of a Symbol, or the bytes and the encoding of a String</param>
    public static string Describe(IEnumerable<object> values)
    {
        var all = new StringBuilder();
        foreach (var x in values)
            switch (x)
            {
                case long n:
                    Add('i', n.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    break;
                case string name:
                    Add('y', name);
                    break;
                case (byte[] bytes, string encoding):
                    Add('s', Encoding.Latin1.GetString(bytes));
                    all.Append(encoding.Length).Append(':').Append(encoding);
                    break;
            }
        return all.ToString();
        void Add(char kind, string text) => all.Append(kind).Append(text.Length).Append(':').Append(text);
    }

    sealed class Tables
    {
        /// <summary>How many values there are. Find returns this for one that none of them equals.</summary>
        readonly int count;

        // Each kind has a hash table: at the hash is the number of the first value, and next has the one after it with the same hash.
        readonly int[] next;
        int[] integers,
            symbols,
            strings;
        readonly long[] numbers;
        readonly RBasic[] objects;

        public Tables(string values)
        {
            List<object> all = [];
            for (int i = 0; i < values.Length; )
            {
                char kind = values[i++];
                var text = Part(values, ref i);
                all.Add(
                    kind switch
                    {
                        'i' => long.Parse(text, System.Globalization.CultureInfo.InvariantCulture),
                        'y' => RSymbol.Get(text),
                        _ => RT.FrozenLit(text, Part(values, ref i)),
                    }
                );
            }
            count = all.Count;
            next = new int[count];
            numbers = new long[count];
            objects = new RBasic[count];
            for (int i = count - 1; i >= 0; i--) // so the first of equal ones is found first
                switch (all[i])
                {
                    case long n:
                        numbers[i] = n;
                        Add(ref integers, Hash(n), i);
                        break;
                    case RSymbol s:
                        objects[i] = s;
                        Add(ref symbols, RuntimeHelpers.GetHashCode(s), i);
                        break;
                    case RString s:
                        objects[i] = s;
                        Add(ref strings, Hash(s.Sp), i);
                        break;
                }
        }

        static string Part(string all, ref int i)
        {
            int colon = all.IndexOf(':', i),
                length = int.Parse(all.AsSpan(i, colon - i), System.Globalization.CultureInfo.InvariantCulture);
            i = colon + 1 + length;
            return all.Substring(colon + 1, length);
        }

        void Add(ref int[] table, int hash, int i)
        {
            if (table == null)
            {
                table = new int[System.Numerics.BitOperations.RoundUpToPowerOf2((uint)count * 2)];
                Array.Fill(table, count);
            }
            ref int first = ref table[hash & table.Length - 1];
            next[i] = first;
            first = i;
        }

        // numbers in a row get places in a row
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static int Hash(long n) => (int)(n ^ n >> 32);

        static int Hash(ReadOnlySpan<byte> s) =>
            s.IsEmpty ? 0 : s.Length + s[0] * 31 + s[s.Length / 2] * 1021 + s[^1] * 16381 + s[s.Length / 4] * 127;

        /// <summary>
        /// The number of the first value that equals this one, or how many there are if none does. -1 if they have to be compared one after the other, because
        /// that may call a method of the program.
        /// </summary>
        public int Find(Value v)
        {
            var o = v.O;
            int i;
            if (o == null)
            {
                if (integers is not { } table)
                    return count;
                for (i = table[Hash(v.N) & table.Length - 1]; i < numbers.Length && numbers[i] != v.N; i = next[i])
                    ;
                return i;
            }
            if (o is RSymbol)
            {
                if (symbols is not { } table)
                    return count;
                for (i = table[RuntimeHelpers.GetHashCode(o) & table.Length - 1]; i < objects.Length && objects[i] != o; i = next[i])
                    ;
                return i;
            }
            if (o is RString s)
                return strings == null ? count : s.Glance(this, static (s, table) => table.Find(s));
            return integers == null && strings == null || v.IsNil ? count : -1;
        }

        int Find(RString s)
        {
            int i = strings[Hash(s.Sp) & strings.Length - 1];
            while (i < objects.Length && !RString.Same((RString)objects[i], s))
                i = next[i];
            return i;
        }
    }
}

public static partial class RT
{
    /// <summary>What Find returns, or -1 if a class has its own ===.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining)]
    public static int FindCase(CaseTable values, Value v) => caseEqRedefined ? -1 : values.Find(v);
}
