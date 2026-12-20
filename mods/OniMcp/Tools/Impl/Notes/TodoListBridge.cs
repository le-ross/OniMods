using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace OniMcp.Tools
{
    /// <summary>
    /// Bridge to the Todo List mod (staticID CameraListMod). Exposes its per-save task list as
    /// /active/notes/TODO.md using reflection, so OniMcp has no compile-time dependency on that mod.
    /// Reading renders one "- #ID Title @(x,y) [selected] | remark" line per task. Editing the text
    /// (SEARCH/REPLACE or write) adds lines without an #ID, edits lines whose title/remark changed,
    /// and deletes tasks whose line was removed.
    /// </summary>
    public static class TodoListBridge
    {
        public const string FileName = "TODO.md";
        private const string ListTypeName = "CameraListMod.CameraList";
        private const string ItemTypeName = "CameraListMod.CameraItem";
        private const string EmptyMarker = "(no tasks)";
        private const BindingFlags AnyMember = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        private static readonly Regex TaskLine = new Regex(
            @"^\s*-\s+(?:#(?<id>\d+)\s+)?(?<title>.*?)(?:\s+@\(-?\d+,-?\d+\))?(?:\s+\[selected\])?(?:\s*\|\s*(?<remark>.*))?\s*$",
            RegexOptions.Compiled);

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
            if (!TryGetList(out Type listType, out object instance, out IList items, out string error))
                return "# Todo List\n\n" + error + "\n";

            var sb = new StringBuilder();
            sb.AppendLine("# Todo List");
            sb.AppendLine();
            sb.AppendLine("Tasks from the Todo List mod. Edit with SEARCH/REPLACE: a new line '- Title | remark' adds a task, changing a line's title or remark edits it, replacing a line with a non-task marker such as '(removed)' deletes it (an empty REPLACE is rejected by the edit parser). Keep the #ID on existing lines. Position is the pinned camera cell.");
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

            if (count == 0) sb.AppendLine(EmptyMarker);
            return sb.ToString();
        }

        /// <summary>
        /// Applies an edited TODO.md text to the live task list. Returns null and a summary on success,
        /// or an error message. With dryRun, only validates and reports what would change.
        /// </summary>
        public static bool TryApply(string newText, bool dryRun, out string summary)
        {
            summary = null;
            if (!TryGetList(out Type listType, out object instance, out IList items, out string error))
            {
                summary = error;
                return false;
            }

            Type itemType = listType.Assembly.GetType(ItemTypeName, false);
            if (itemType == null)
            {
                summary = "Todo List mod item type not found (mod version changed?).";
                return false;
            }

            var wanted = new List<KeyValuePair<int, string[]>>();
            foreach (string raw in (newText ?? string.Empty).Replace("\r", "").Split('\n'))
            {
                Match m = TaskLine.Match(raw);
                if (!m.Success) continue;
                string title = m.Groups["title"].Value.Trim();
                if (title.Length == 0) continue;
                int id = m.Groups["id"].Success ? int.Parse(m.Groups["id"].Value) : 0;
                wanted.Add(new KeyValuePair<int, string[]>(id, new[] { title, m.Groups["remark"].Value.Trim() }));
            }

            var existing = new Dictionary<int, object>();
            foreach (object item in items)
                if (item != null) existing[Get<int>(item, item.GetType(), "ID")] = item;

            if (wanted.Count == 0 && existing.Count > 0 && (newText ?? string.Empty).IndexOf(EmptyMarker, StringComparison.Ordinal) < 0)
            {
                summary = "Refusing to delete every task: the new text has no task lines and no '" + EmptyMarker + "' marker.";
                return false;
            }

            var keep = new HashSet<int>();
            int added = 0, edited = 0, deleted = 0;
            var toAdd = new List<string[]>();
            var toEdit = new List<KeyValuePair<object, string[]>>();
            foreach (var w in wanted)
            {
                if (w.Key != 0 && existing.TryGetValue(w.Key, out object cur))
                {
                    keep.Add(w.Key);
                    Type t = cur.GetType();
                    if (Get<string>(cur, t, "Title") != w.Value[0] || (Get<string>(cur, t, "Remark") ?? "") != w.Value[1])
                        toEdit.Add(new KeyValuePair<object, string[]>(cur, w.Value));
                }
                else if (w.Key == 0)
                {
                    toAdd.Add(w.Value);
                }
                else
                {
                    summary = "Unknown task id #" + w.Key + ". New tasks must have no #ID.";
                    return false;
                }
            }

            var toDelete = new List<object>();
            foreach (var kv in existing)
                if (!keep.Contains(kv.Key)) toDelete.Add(kv.Value);

            added = toAdd.Count; edited = toEdit.Count; deleted = toDelete.Count;
            if (!dryRun)
            {
                try
                {
                    foreach (object item in toDelete) DeleteItem(listType, instance, items, item);
                    foreach (var e in toEdit) EditItem(listType, instance, e.Key, e.Value[0], e.Value[1]);
                    foreach (string[] a in toAdd) AddItem(listType, instance, items, itemType, a[0], a[1]);
                }
                catch (Exception ex)
                {
                    summary = "Todo update failed: " + (ex.InnerException ?? ex).Message;
                    return false;
                }
            }

            summary = (dryRun ? "Would change: " : "Applied: ") + "added " + added + ", edited " + edited + ", deleted " + deleted + ".";
            return true;
        }

        /// <summary>Appends tasks from text lines ("Title" or "Title | remark"), one task per non-empty line.</summary>
        public static bool TryAppend(string text, out string summary)
        {
            var sb = new StringBuilder(Render());
            if (sb.Length > 0 && sb[sb.Length - 1] != '\n') sb.AppendLine();
            foreach (string raw in (text ?? string.Empty).Replace("\r", "").Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("- ", StringComparison.Ordinal)) line = line.Substring(2).Trim();
                sb.Append("- ").AppendLine(line);
            }
            return TryApply(sb.ToString(), false, out summary);
        }

        private static void AddItem(Type listType, object instance, IList items, Type itemType, string title, string remark)
        {
            object item = Activator.CreateInstance(itemType);
            int id = (int)listType.GetMethod("GetNextID", AnyMember).Invoke(instance, null);
            Set(item, itemType, "ID", id);
            Set(item, itemType, "Title", title);
            Set(item, itemType, "Remark", remark ?? string.Empty);
            try { listType.GetMethod("UpdateCameraData", AnyMember).Invoke(instance, new[] { item }); } catch { }
            items.Add(item);
            TryInvoke(listType, instance, "CreateNotification", item, items.Count - 1);
        }

        private static void EditItem(Type listType, object instance, object item, string title, string remark)
        {
            Type t = item.GetType();
            Set(item, t, "Title", title);
            Set(item, t, "Remark", remark ?? string.Empty);
            TryInvoke(listType, instance, "UpdateNotification", item);
        }

        private static void DeleteItem(Type listType, object instance, IList items, object item)
        {
            try
            {
                listType.GetMethod("DeleteItem", AnyMember).Invoke(instance, new[] { item });
            }
            catch
            {
                items.Remove(item);
                TryInvoke(listType, instance, "RemoveNotification", item);
            }
        }

        private static void TryInvoke(Type listType, object instance, string method, params object[] args)
        {
            try { listType.GetMethod(method, AnyMember)?.Invoke(instance, args); }
            catch (Exception ex) { OniMcp.Support.OniMcpLog.Warning("[TodoListBridge] " + method + " failed: " + (ex.InnerException ?? ex).Message); }
        }

        private static bool TryGetList(out Type listType, out object instance, out IList items, out string error)
        {
            instance = null;
            items = null;
            error = null;
            listType = FindListType();
            if (listType == null)
            {
                error = "The Todo List mod (CameraListMod) is not loaded.";
                return false;
            }

            instance = listType.GetProperty("Instance", AnyMember)?.GetValue(null, null);
            if (instance == null)
            {
                error = "No Todo List data: no colony is loaded.";
                return false;
            }

            items = listType.GetField("Items", AnyMember)?.GetValue(instance) as IList;
            if (items == null)
            {
                error = "The Todo List mod's task list could not be read (field 'Items' not found; mod version changed?).";
                return false;
            }

            return true;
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

        private static void Set(object obj, Type type, string field, object value)
        {
            type.GetField(field, AnyMember).SetValue(obj, value);
        }
    }
}
