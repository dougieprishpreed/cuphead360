using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Cuphead360.Engine;

namespace Cuphead360.Player
{
    /// <summary>
    /// directcheck [PART PARTS]: every sprite, animation clip, animator controller and sprite atlas of the converted game,
    /// read from its bytes (ChobCursor) and from its tree, compared field by field. PC only (not in the console's build).
    /// </summary>
    internal static class DirectCheck
    {
        const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        static readonly Dictionary<Type, FieldInfo[]> fields = new Dictionary<Type, FieldInfo[]>();

        static MethodInfo M(Type t, string name, params Type[] args) =>
            t.GetMethods(All).Single(m => m.Name == name && m.GetParameters().Select(p => p.ParameterType).SequenceEqual(args));

        /// <summary>Where two values differ, or null.</summary>
        static string Differ(object a, object b, string at, HashSet<object> seen)
        {
            if (ReferenceEquals(a, b)) return null;
            if (a == null || b == null) return $"{at}: {a ?? "null"} | {b ?? "null"}";
            var t = a.GetType();
            if (t != b.GetType()) return $"{at}: {t} | {b.GetType()}";
            if (a is float fa) return BitConverter.SingleToInt32Bits(fa) == BitConverter.SingleToInt32Bits((float)b) ? null : $"{at}: {a} | {b}";
            if (t.IsPrimitive || t.IsEnum || a is string || a is Type) return a.Equals(b) ? null : $"{at}: {a} | {b}";
            if (a is UnityEngine.Object || a is ChobFile || a is WeakReference || a is Delegate) return $"{at}: another {t.Name}";
            if (!t.IsValueType && !seen.Add(a)) return null;
            if (a is IDictionary da)
            {
                var dbb = (IDictionary)b;
                if (da.Count != dbb.Count) return $"{at}: {da.Count} entries | {dbb.Count}";
                foreach (var k in da.Keys)
                {
                    if (!dbb.Contains(k)) return $"{at}: no {k}";
                    if (Differ(da[k], dbb[k], at + "[" + k + "]", seen) is string s) return s;
                }
                return null;
            }
            if (a is IList la)
            {
                var lb = (IList)b;
                if (la.Count != lb.Count) return $"{at}: {la.Count} long | {lb.Count}";
                for (int i = 0; i < la.Count; i++) if (Differ(la[i], lb[i], at + "[" + i + "]", seen) is string s) return s;
                return null;
            }
            if (!fields.TryGetValue(t, out var fs)) fields[t] = fs = t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            foreach (var f in fs) if (Differ(f.GetValue(a), f.GetValue(b), at + "." + f.Name, seen) is string s) return s;
            return null;
        }

        public static int Run(string[] a)
        {
            int part = a.Length > 1 ? int.Parse(a[0]) : 0, parts = a.Length > 1 ? int.Parse(a[1]) : 1;
            Platform.SaveRoot = Path.GetFullPath("work/managed/save_directcheck" + part);
            string root = Path.GetFullPath("work/GameData");
            AssetDb.Init(root);
            var engine = typeof(ChobFile).Assembly;
            Type cursor = engine.GetType("Cuphead360.Engine.ChobCursor"), clip = engine.GetType("Cuphead360.Engine.ClipData"),
                 controller = engine.GetType("Cuphead360.Engine.ControllerData"), sprites = engine.GetType("Cuphead360.Engine.Sprites"),
                 atlases = engine.GetType("Cuphead360.Engine.Atlases");
            var trees = cursor.GetField("Trees", All);
            var co1 = new[] { typeof(ChobObject) };
            MethodInfo spriteBytes = M(sprites, "FromBytes", co1), spriteTree = M(sprites, "FromData", co1), nameOf = M(cursor, "NameOf", co1),
                 straight = M(atlases, "Straight", typeof(ChobObject), typeof(string).MakeByRefType()), key = M(sprites, "Key", typeof(object));
            var counts = new SortedDictionary<string, (int n, int bad, int fell)>();
            int told = 0;
            var files = Directory.GetFiles(Path.Combine(root, "objects"), "*.chob", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            // the largest files spread over the parts
            files = files.OrderByDescending(x => new FileInfo(x).Length).ThenBy(x => x, StringComparer.Ordinal).Where((x, i) => i % parts == part).ToArray();
            foreach (var path in files)
            {
                var f = AssetDb.File(Path.GetFileNameWithoutExtension(path)) ?? AssetDb.File(Path.GetFileName(path));
                if (f == null) { Console.WriteLine("no file " + path); return 1; }
                foreach (var o in f.Ordered)
                {
                    object fast, slow;
                    bool fell = false;
                    if (o.Type != "Sprite" && o.Type != "AnimationClip" && o.Type != "AnimatorController" && o.Type != "SpriteAtlas") continue;
                    trees.SetValue(null, false);
                    string n1 = (string)nameOf.Invoke(null, new object[] { o });
                    if (o.Type == "Sprite") fast = spriteBytes.Invoke(null, new object[] { o });
                    else if (o.Type == "SpriteAtlas")
                    {
                        var args = new object[] { o, null };
                        var l = (IEnumerable)straight.Invoke(null, args);
                        fast = l == null ? null : (args[1] as string, l.Cast<object>().ToList());
                    }
                    else
                    {
                        var t = o.Type == "AnimationClip" ? clip : controller;
                        fast = M(t, "Parsed", co1).Invoke(null, new object[] { o });
                        ((IDictionary)t.GetField("parsed", All).GetValue(null)).Remove(o);
                        if (fast != null) M(t, "Finish", co1).Invoke(fast, new object[] { o });
                    }
                    if (fast == null) fell = true;
                    trees.SetValue(null, true);
                    string n2 = Tree.Str(o.Tree, "m_Name");
                    if (o.Type == "Sprite") slow = spriteTree.Invoke(null, new object[] { o });
                    else if (o.Type == "SpriteAtlas")
                    {
                        var l = new List<object>();
                        var bt = atlases.GetNestedType("Binding", BindingFlags.NonPublic);
                        var pair2 = typeof(ValueTuple<,>).MakeGenericType(typeof(string), bt);
                        foreach (var e in Tree.List(o.Tree, "m_RenderDataMap"))
                            if (e is List<object> pair && pair.Count == 2)
                            {
                                var b = Activator.CreateInstance(bt, true);
                                Sprites.ReadBinding(pair[1], out var rect, out _, out var uv, out int settings);
                                bt.GetField("Texture").SetValue(b, Tree.Ptr(pair[1], "texture"));
                                bt.GetField("TextureRect").SetValue(b, rect);
                                bt.GetField("UvTransform").SetValue(b, uv);
                                bt.GetField("Settings").SetValue(b, settings);
                                l.Add(Activator.CreateInstance(pair2, key.Invoke(null, new[] { pair[0] }), b));
                            }
                        slow = (Tree.Str(o.Tree, "m_Tag"), l);
                    }
                    else
                    {
                        var t = o.Type == "AnimationClip" ? clip : controller;
                        slow = Activator.CreateInstance(t, true);
                        M(t, "Read", co1).Invoke(slow, new object[] { o });
                    }
                    string d = fell ? null : n1 != n2 ? $"name {n1} | {n2}" : Differ(fast, slow, "", new HashSet<object>(ReferenceEqualityComparer.Instance));
                    counts.TryGetValue(o.Type, out var c);
                    counts[o.Type] = (c.n + 1, c.bad + (d != null ? 1 : 0), c.fell + (fell ? 1 : 0));
                    if ((d != null || fell) && told++ < 20) Console.WriteLine($"{(fell ? "READ FROM ITS TREE" : "DIFFERS")} {o.Type} {f.Name} {o.PathId} {n2}: {d}");
                }
                typeof(ChobObject).GetMethod("DropTrees", All).Invoke(null, null);
            }
            foreach (var kv in counts) Console.WriteLine($"DIRECTCHECK {kv.Key}: {kv.Value.n} read, {kv.Value.bad} differ, {kv.Value.fell} read from their trees");
            return counts.Values.Any(c => c.bad > 0) ? 1 : 0;
        }
    }
}
