using System;
using System.Collections;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace OniMcp.Tools
{
    /// <summary>
    /// Read-only bridge to the Todo List mod (staticID CameraListMod). Exposes its per-save task list as
    /// /active/notes/TODO.md using reflection, so OniMcp has no compile-time dependency on that mod.
    /// </summary>
    public static class TodoListBridge
    {
        public const string FileName = "TODO.md";
        private const string ListTypeName = "CameraListMod.CameraList";
        private const BindingFlags AnyMember = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        public static bool IsTodoPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string clean = path.Trim().Replace('\\', '/');
            if (clean.StartsWith("/active/notes/", StringComparison.OrdinalIgnoreCase))
                clean = clean.Substring("/active/notes/".Length);
            else if (clean.StartsWith("notes/", StringComparison.OrdinalIgnoreCase))
                clean = clean.Substring("notes/".Length);
            return string.Equals(clean, FileName, StringComparison.OrdinalIgnoreCase);
        }

        public static string Render()
        {
            Type listType = FindListType();
            if (listType == null)
                return "# Todo List\n\nThe Todo List mod (CameraListMod) is not loaded.\n";

            object instance = listType.GetProperty("Instance", AnyMember)?.GetValue(null, null);
            if (instance == null)
                return "# Todo List\n\nNo Todo List data: no colony is loaded.\n";

            IEnumerable items = listType.GetField("Items", AnyMember)?.GetValue(instance) as IEnumerable;
            if (items == null)
                return "# Todo List\n\nThe Todo List mod's task list could not be read (field 'Items' not found; mod version changed?).\n";

            var sb = new StringBuilder();
            sb.AppendLine("# Todo List");
            sb.AppendLine();
            sb.AppendLine("Read-only view of the Todo List mod. Add or edit tasks in the game UI. Position is the pinned camera cell.");
            sb.AppendLine();

            int count = 0;
            foreach (object item in items)
            {
                if (item == null) continue;
                count++;
                Type t = item.GetType();
                string title = Get<string>(item, t, "Title") ?? "";
                string remark = Get<string>(item, t, "Remark") ?? "";
                int id = Get<int>(item, t, "ID");
                bool selected = Get<bool>(item, t, "Selected");
                Vector3 pos = Get<Vector3>(item, t, "Position");

                sb.Append("- #").Append(id).Append(' ').Append(title);
                sb.Append(" @(").Append(Mathf.FloorToInt(pos.x)).Append(',').Append(Mathf.FloorToInt(pos.y)).Append(')');
                if (selected) sb.Append(" [selected]");
                if (!string.IsNullOrWhiteSpace(remark))
                    sb.Append(" | ").Append(remark.Replace("\r", " ").Replace("\n", " "));
                sb.AppendLine();
            }

            if (count == 0) sb.AppendLine("(no tasks)");
            return sb.ToString();
        }

        private static Type FindListType()
        {
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type t = null;
                try { t = asm.GetType(ListTypeName, false); } catch { }
                if (t != null) return t;
            }
            return null;
        }

        private static T Get<T>(object obj, Type type, string field)
        {
            try
            {
                object v = type.GetField(field, AnyMember)?.GetValue(obj);
                return v is T typed ? typed : default(T);
            }
            catch
            {
                return default(T);
            }
        }
    }
}
