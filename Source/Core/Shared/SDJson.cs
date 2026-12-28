using System;
using System.Collections;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEngine;
using Verse;

namespace SuperDestroyer
{
    // Unity's Mono profile does not ship System.Web.Extensions. Native receipts use only
    // primitives, collections and anonymous immutable records, serialized without that dependency.
    internal static class SDJson
    {
        public static string Serialize(object value) => Serialize(value, 0);
        private static string Serialize(object value, int depth)
        {
            if (depth > 32) throw new InvalidOperationException("Native JSON receipt exceeds its bounded data depth.");
            if (value == null) return "null";
            if (value is string text) return Quote(text);
            if (value is bool flag) return flag ? "true" : "false";
            if (value is Enum) return Quote(value.ToString());
            if (value is IConvertible && !(value is char))
            {
                string number = Convert.ToString(value, CultureInfo.InvariantCulture);
                return number == "NaN" || number.Contains("Infinity") ? "null" : number;
            }
            // Unity vectors expose a normalized vector as a public property.
            // Reflecting it recursively never terminates. Receipts store their
            // coordinate values, never computed engine-object properties.
            if (value is Vector2 v2) return "{\"x\":" + Serialize(v2.x, depth + 1) + ",\"y\":" + Serialize(v2.y, depth + 1) + "}";
            if (value is Vector3 v3) return "{\"x\":" + Serialize(v3.x, depth + 1) + ",\"y\":" + Serialize(v3.y, depth + 1) + ",\"z\":" + Serialize(v3.z, depth + 1) + "}";
            if (value is IntVec3 cell) return "{\"x\":" + cell.x + ",\"y\":" + cell.y + ",\"z\":" + cell.z + "}";
            if (value is IDictionary dictionary)
                return "{" + string.Join(",", dictionary.Keys.Cast<object>().Select(k => Quote(k.ToString()) + ":" + Serialize(dictionary[k], depth + 1))) + "}";
            if (value is IEnumerable sequence)
                return "[" + string.Join(",", sequence.Cast<object>().Select(item => Serialize(item, depth + 1))) + "]";
            const BindingFlags instance = BindingFlags.Public | BindingFlags.Instance;
            var properties = value.GetType().GetProperties(instance).Where(p => p.CanRead && p.GetIndexParameters().Length == 0).ToArray();
            var fields = value.GetType().GetFields(instance).Where(f => !properties.Any(p => p.Name == f.Name));
            return "{" + string.Join(",", properties.Select(p => Quote(p.Name) + ":" + Serialize(p.GetValue(value, null), depth + 1))
                .Concat(fields.Select(f => Quote(f.Name) + ":" + Serialize(f.GetValue(value), depth + 1)))) + "}";
        }
        private static string Quote(string value)
        {
            StringBuilder builder = new StringBuilder("\"");
            foreach (char c in value)
            {
                if (c == '\\' || c == '"') builder.Append('\\').Append(c);
                else if (c < 32) builder.Append("\\u").Append(((int)c).ToString("x4"));
                else builder.Append(c);
            }
            return builder.Append('"').ToString();
        }
    }
}
