using System;
using System.Collections.Generic;
using System.Reflection;
using LabApi.Loader;
using LabApi.Loader.Features.Plugins;

namespace Hotspot
{
    // Works out which plugin a piece of code belongs to.
    internal static class Owners
    {
        public const string Game = "SCP:SL";

        private static readonly HashSet<string> GameAssemblies = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Assembly-CSharp", "Assembly-CSharp-firstpass", "Northwood.SCPSL", "LabApi", "Mirror",
            "DigitalDust", "Pooling", "NorthwoodLib", "LiteNetLib4Mirror", "Northwood.Centrals",
        };

        private static readonly Dictionary<Assembly, string> Cache = new Dictionary<Assembly, string>();

        public static string Of(MethodInfo method) => Of(method?.DeclaringType);

        public static string Of(Type type) => type == null ? "?" : Of(type.Assembly);

        public static string Of(Assembly assembly)
        {
            if (Cache.TryGetValue(assembly, out string name))
                return name;

            name = Resolve(assembly);
            Cache[assembly] = name;
            return name;
        }

        // A plugin can be loaded after Hotspot, so a miss isn't cached for good.
        public static void Forget() => Cache.Clear();

        private static string Resolve(Assembly assembly)
        {
            foreach (KeyValuePair<Plugin, Assembly> pair in PluginLoader.Plugins)
            {
                if (pair.Value == assembly)
                    return pair.Key.Name;
            }

            if (Exiled.Plugins().TryGetValue(assembly, out string exiled))
                return exiled;

            string name = assembly.GetName().Name;
            if (GameAssemblies.Contains(name) || name.StartsWith("Unity", StringComparison.Ordinal))
                return Game;

            return name;
        }

        public static string Describe(MethodInfo method)
        {
            if (method == null)
                return "?";

            Type type = method.DeclaringType;
            string typeName = type == null ? "?" : Readable(type);
            return typeName + "." + Readable(method.Name);
        }

        public static string Readable(Type type)
        {
            // Lambdas and iterators live in compiler generated nested types such as
            // MyHandler+<>c or MyHandler+<Loop>d__4. Show the class the author wrote.
            while (type.DeclaringType != null && type.Name.StartsWith("<", StringComparison.Ordinal))
                type = type.DeclaringType;

            return type.Name;
        }

        public static string Readable(string member)
        {
            // <OnRoundStarted>b__3_0 -> OnRoundStarted (lambda), <Loop>d__4 -> Loop
            if (member.Length > 2 && member[0] == '<')
            {
                int end = member.IndexOf('>');
                if (end > 1)
                    return member.Substring(1, end - 1) + (member.IndexOf(">b__", StringComparison.Ordinal) >= 0 ? " (lambda)" : string.Empty);
            }

            return member;
        }
    }
}
