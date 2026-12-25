using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Hotspot
{
    // EXILED is optional, so everything goes through reflection. A direct reference would keep
    // Hotspot from loading on servers without it.
    internal static class Exiled
    {
        private const BindingFlags Static = BindingFlags.Public | BindingFlags.Static;

        // Plugins EXILED loads itself. LabAPI doesn't know about them.
        public static Dictionary<Assembly, string> Plugins()
        {
            Dictionary<Assembly, string> found = new Dictionary<Assembly, string>();
            Type loader = Loader();
            if (loader == null)
                return found;

            foreach (object plugin in Items(loader, "Plugins"))
                AddPlugin(found, Read(plugin, "Assembly") as Assembly, plugin);

            foreach (object pair in Items(loader, "LabAPIPlugins"))
                AddPlugin(found, Read(pair, "Value") as Assembly, Read(pair, "Key"));

            return found;
        }

        // EXILED's own parts, such as Exiled.Events and Exiled.CustomItems.
        public static bool IsOwn(Assembly assembly) => assembly.GetName().Name.StartsWith("Exiled.", StringComparison.Ordinal);

        public static IEnumerable<Assembly> Dependencies()
        {
            Type loader = Loader();
            return loader == null ? Enumerable.Empty<Assembly>() : Items(loader, "Dependencies").OfType<Assembly>();
        }

        // Null until EXILED's own event plugin is enabled. Its event classes read that plugin's
        // config when they are first touched, so looking too early breaks them until a restart.
        public static List<KeyValuePair<object, string>> Events()
        {
            Assembly assembly = Find("Exiled.Events");
            if (assembly?.GetType("Exiled.Events.Events")?.GetProperty("Instance", Static)?.GetValue(null) == null)
                return null;

            Type marker = assembly.GetType("Exiled.Events.Features.IExiledEvent") ?? assembly.GetType("Exiled.Events.EventArgs.Interfaces.IExiledEvent");
            if (marker == null)
                throw new MissingMemberException("Exiled.Events", "IExiledEvent");

            List<KeyValuePair<object, string>> events = new List<KeyValuePair<object, string>>();
            foreach (Type type in assembly.GetTypes())
            {
                if (type.Namespace != "Exiled.Events.Handlers")
                    continue;

                foreach (PropertyInfo property in type.GetProperties(Static))
                {
                    if (marker.IsAssignableFrom(property.PropertyType) && property.GetValue(null) is object found)
                        events.Add(new KeyValuePair<object, string>(found, "Exiled " + type.Name + "." + property.Name));
                }
            }

            return events;
        }

        private static Type Loader() => Find("Exiled.Loader")?.GetType("Exiled.Loader.Loader");

        private static Assembly Find(string name) =>
            AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == name);

        private static IEnumerable<object> Items(Type loader, string property) =>
            (loader.GetProperty(property, Static)?.GetValue(null) as IEnumerable)?.Cast<object>() ?? Enumerable.Empty<object>();

        private static object Read(object from, string property) => from?.GetType().GetProperty(property)?.GetValue(from);

        private static void AddPlugin(Dictionary<Assembly, string> found, Assembly assembly, object plugin)
        {
            if (assembly != null && Read(plugin, "Name") is string name && name.Length > 0)
                found[assembly] = name;
        }
    }
}
