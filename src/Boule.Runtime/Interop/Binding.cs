using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using Boule.Runtime;

namespace Boule
{
    /// <summary>
    /// The Ruby method behind a member of an interface given to <c>Bind</c>, for names the usual rules do not find, such as
    /// <c>save!</c>.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Property)]
    public sealed class RubyNameAttribute(string name) : Attribute
    {
        public string Name { get; } = name;
    }
}

namespace Boule.Runtime
{
    /// <summary>Implements a C# interface by calling Ruby methods. Not sealed, because DispatchProxy derives from it.</summary>
    class RubyProxy : DispatchProxy
    {
        internal Value Self { get; private set; }
        bool allowPrivate;
        Dictionary<MethodInfo, string> names;

        // what an interface asks for never changes, so it is only worked out once
        static readonly ConcurrentDictionary<Type, (MethodInfo Method, string[] Names)[]> plans = new();

        /// <param name="allowPrivate">For the main object, whose methods are private.</param>
        public static T Create<T>(Value self, bool allowPrivate)
            where T : class
        {
            var plan = plans.GetOrAdd(typeof(T), Plan);
            var names = new Dictionary<MethodInfo, string>();
            var missing = new List<string>();
            HostCall.Run(self, _ =>
            {
                foreach (var (method, candidates) in plan)
                    if (candidates.FirstOrDefault(n => RT.DefdM(self, n, allowPrivate)) is not { } name)
                        missing.Add($"{method.Name} (no Ruby method {string.Join(" or ", candidates)})");
                    else if (Misfit(self, name, method) is { } why)
                        missing.Add($"{method.Name} (Ruby's {name} {why})");
                    else
                        names[method] = name;
                return RT.Nil;
            });
            if (missing.Count > 0)
                throw new MissingMethodException(
                    $"{RT.Desc(self)} does not fit {typeof(T)}: {string.Join("; ", missing)}"
                );
            var proxy = Create<T, RubyProxy>();
            var p = (RubyProxy)(object)proxy;
            (p.Self, p.allowPrivate, p.names) = (self, allowPrivate, names);
            return proxy;
        }

        /// <summary>Why a Ruby method cannot take what an interface method passes, or null when it can.</summary>
        static string Misfit(Value self, string name, MethodInfo m)
        {
            var p = m.GetParameters();
            return IsVariadic(p)
                ? Misfit(self, name, p.Length - 1, true)
                : Misfit(self, name, p.Length, false);
        }

        internal static string Misfit(Value self, string name, int count, bool orMore)
        {
            // answered by method_missing, which takes anything
            if (RT.ClassOf(self).Find(name) is not { } code)
                return null;
            if (code.MaxArgs == -2)
                return "requires keyword arguments";
            bool open = code.Arity < 0;
            int min = open ? -code.Arity - 1 : code.Arity,
                max = !open ? min
                    : code.MaxArgs >= 0 ? code.MaxArgs
                    : int.MaxValue;
            bool fits = count <= max && (orMore || count >= min);
            return fits ? null : "takes a different number of arguments";
        }

        static bool IsVariadic(ParameterInfo[] p) =>
            p is [.., var last]
            && last.ParameterType.IsArray
            && last.IsDefined(typeof(ParamArrayAttribute));

        static (MethodInfo, string[])[] Plan(Type t)
        {
            if (!t.IsInterface)
                throw new ArgumentException($"{t} is not an interface");
            var plan = new List<(MethodInfo, string[])>();
            foreach (var i in t.GetInterfaces().Prepend(t))
            {
                if (i.GetEvents().Length > 0)
                    throw new NotSupportedException($"cannot bind {i}: it has events");
                var properties = new Dictionary<MethodInfo, PropertyInfo>();
                foreach (var p in i.GetProperties())
                foreach (var accessor in p.GetAccessors())
                    properties[accessor] = p;
                foreach (var m in i.GetMethods().Where(m => !m.IsStatic))
                {
                    if (m.IsGenericMethod || m.GetParameters().Any(p => p.ParameterType.IsByRef))
                        throw new NotSupportedException(
                            $"cannot bind {i}.{m.Name}: it is generic or has ref or out parameters"
                        );
                    // kept free for methods that will await Ruby
                    if (
                        typeof(Task).IsAssignableFrom(m.ReturnType)
                        || m.ReturnType == typeof(ValueTask)
                        || m.ReturnType.IsGenericType
                            && m.ReturnType.GetGenericTypeDefinition() == typeof(ValueTask<>)
                    )
                        throw new NotSupportedException(
                            $"cannot bind {i}.{m.Name}: methods that return a Task are not supported yet"
                        );
                    plan.Add((m, Names(m, properties.GetValueOrDefault(m))));
                }
            }
            return plan.ToArray();
        }

        /// <summary>The Ruby names a member may have, best first.</summary>
        static string[] Names(MethodInfo m, PropertyInfo p)
        {
            var member = (MemberInfo)p ?? m;
            bool setter = p != null && m == p.SetMethod;
            var suffix = setter ? "=" : "";
            if (member.GetCustomAttribute<RubyNameAttribute>() is { } given)
                return [given.Name + suffix];
            if (p != null && p.GetIndexParameters().Length > 0)
                return ["[]" + suffix];
            var name = NetClass.Snake(member.Name);
            var names = new List<string> { name + suffix };
            if (m.ReturnType == typeof(bool))
            {
                names.Insert(0, name + "?");
                if (name.StartsWith("is_"))
                    names.Insert(1, name[3..] + "?");
            }
            if (member.Name != name)
                names.Add(member.Name + suffix);
            return names.ToArray();
        }

        protected override object Invoke(MethodInfo method, object[] args)
        {
            if (IsVariadic(method.GetParameters()))
                args = [.. args[..^1], .. ((Array)args[^1])?.Cast<object>() ?? [null]];
            var result = HostCall.Invoke(Self, names[method], args ?? [], allowPrivate);
            if (method.ReturnType == typeof(void))
                return null;
            return RT.TryToNet(result.Inner, method.ReturnType, out var o) >= 0
                ? o
                : throw new InvalidCastException(
                    $"{method.DeclaringType}.{method.Name} should return {method.ReturnType}, but Ruby returned "
                        + (result.IsNil ? "nil" : result.ClassName ?? "an object")
                );
        }

        public override string ToString() => new RubyValue(Self).ToString();
    }
}
