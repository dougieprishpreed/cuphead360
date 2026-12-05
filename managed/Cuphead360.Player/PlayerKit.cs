using System;
using System.Collections;
using System.Reflection;

namespace Cuphead360.Player
{
    /// <summary>
    /// What the player's buttons make in a level, read ahead at its hold (ConsoleHost): the equipped weapons' shots,
    /// their EX shots and effects, and the equipped super. The game makes these from prefabs at the press, and a first
    /// EX or super waited for its pages from the drive (the forty-fifth run: the chaser's EX hitched the first time
    /// each level). Found by reflection on the game's own classes, as the bot finds them.
    ///
    /// Only what this player can show: the weapon managers make every weapon at a level's start
    /// (LevelPlayerWeaponManager.WeaponPrefabs.Init: all eleven; PlanePlayerWeaponManager.Weapons.Init: Cuphead's two
    /// and Ms. Chalice's two), and a super carries both Cuphead's and Mugman's frames (AbstractPlayerSuper.Create
    /// switches the other one off). Read whole, the kit was 87 MB of pages at Saltbaker's hold with the fiftieth run's
    /// loadout (Chaser, Peashooter, the ghost super), the warm start's room: it stopped at 42 MB ("no more room") and
    /// the Devil's hold ended with its read-ahead held back (340 pages still coming).
    /// CH360_TRACE_KIT=1: a line per piece read.
    /// </summary>
    static class PlayerKit
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        static Type levelManager, planeManager, playerManager;
        static bool looked;
        static readonly bool trace = Environment.GetEnvironmentVariable("CH360_TRACE_KIT") == "1";

        static Type GameType(string name)
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                var t = asm.GetType(name);
                if (t != null) return t;
            }
            return null;
        }

        static object Member(object o, string name)
        {
            for (var t = o?.GetType(); t != null; t = t.BaseType)
            {
                var f = t.GetField(name, Any);
                if (f != null) return f.GetValue(o);
                var p = t.GetProperty(name, Any);
                if (p != null && p.GetIndexParameters().Length == 0) return p.GetValue(o);
            }
            return null;
        }

        static object Static(Type t, string name)
        {
            const BindingFlags s = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            var f = t?.GetField(name, s);
            if (f != null) return f.GetValue(null);
            var p = t?.GetProperty(name, s);
            return p?.GetValue(null);
        }

        /// <summary>A weapon's prefabs (its fields named ...Prefab: shots, EX, effects).</summary>
        static int Weapon(object w, string what)
        {
            if (w == null) return 0;
            int n = 0;
            for (var t = w.GetType(); t != null && t != typeof(UnityEngine.MonoBehaviour); t = t.BaseType)
                foreach (var f in t.GetFields(Any | BindingFlags.DeclaredOnly))
                    if (f.Name.EndsWith("Prefab", StringComparison.Ordinal) && typeof(UnityEngine.Object).IsAssignableFrom(f.FieldType))
                        n += Cuphead360.Engine.RenderList.AheadHierarchy(f.GetValue(w) as UnityEngine.Object);
            if (trace) Console.WriteLine($"PLAYER kit: {what} {(w as UnityEngine.Object)?.name}: {n} sprites and clips");
            return n;
        }

        /// <summary>The sprites and clips asked for (0 when there is no player yet).</summary>
        public static int Ahead()
        {
            if (!looked)
            {
                looked = true;
                levelManager = GameType("LevelPlayerWeaponManager");
                planeManager = GameType("PlanePlayerWeaponManager");
                playerManager = GameType("PlayerManager");
            }
            int n = 0;
            try
            {
                if (levelManager != null)
                    foreach (var m in UnityEngine.Object.FindObjectsOfType(levelManager))
                    {
                        var player = Member(m, "player");
                        var loadout = Member(Member(player, "stats"), "Loadout");
                        // the loadout's two weapons, of the eleven the manager made (WeaponPrefabs.weapons)
                        if (Member(Member(m, "weaponPrefabs"), "weapons") is IDictionary made)
                            foreach (var slot in new[] { "primaryWeapon", "secondaryWeapon" })
                            {
                                var id = Member(loadout, slot);
                                if (id != null && made.Contains(id)) n += Weapon(made[id], slot);
                            }
                        // the super the loadout has: LevelPlayerWeaponManager.superPrefabs.GetPrefab(player.stats.Loadout.super),
                        // without the other character's frames (AbstractPlayerSuper.Create)
                        var supers = Member(m, "superPrefabs");
                        var super = Member(loadout, "super");
                        var get = supers?.GetType().GetMethod("GetPrefab", Any);
                        if (get != null && super != null && get.Invoke(supers, new[] { super }) is UnityEngine.Object prefab)
                        {
                            UnityEngine.Object other = null;
                            if (!(Member(prefab, "isChaliceSuper") is bool chalice && chalice))
                            {
                                bool mugman = Static(playerManager, "player1IsMugman") is bool b && b;
                                bool two = Member(player, "id")?.ToString() == "PlayerTwo";
                                // player one plays Mugman if player1IsMugman; player two the other one
                                other = Member(prefab, (mugman != two) ? "cuphead" : "mugman") as UnityEngine.Object;
                            }
                            int s = Cuphead360.Engine.RenderList.AheadHierarchy(prefab, other);
                            if (trace) Console.WriteLine($"PLAYER kit: super {prefab.name}: {s} sprites and clips (left out: {other?.name ?? "nothing"})");
                            n += s;
                        }
                    }
                if (planeManager != null)
                    foreach (var m in UnityEngine.Object.FindObjectsOfType(planeManager))
                    {
                        // Cuphead's or Ms. Chalice's two (the manager makes all four: PlanePlayerWeaponManager.Weapons)
                        var made = Member(m, "weapons");
                        var player = Member(m, "player");
                        bool chalice = Member(Member(player, "stats"), "isChalice") is bool c && c;
                        foreach (var name in chalice ? new[] { "chalice3Way", "chaliceBomb" } : new[] { "peashot", "bomb" })
                            n += Weapon(Member(made, name), name);
                        // and the super (PlanePlayerWeaponManager.super_cr: chaliceSuper for Ms. Chalice), without the other
                        // character's frames (AbstractPlaneSuper.Create switches that child off): Esther's fight waited
                        // for 13 MB of the plane's pages at the first super (the simulation of a long-phase trace)
                        if (Member(m, chalice ? "chaliceSuper" : "super") is UnityEngine.Object super)
                        {
                            UnityEngine.Object other = null;
                            if (!chalice)
                            {
                                bool mugman = Static(playerManager, "player1IsMugman") is bool b && b;
                                bool two = Member(player, "id")?.ToString() == "PlayerTwo";
                                other = Member(super, (mugman != two) ? "cuphead" : "mugman") as UnityEngine.Object;
                            }
                            int s = Cuphead360.Engine.RenderList.AheadHierarchy(super, other);
                            if (trace) Console.WriteLine($"PLAYER kit: plane super {super.name}: {s} sprites and clips (left out: {other?.name ?? "nothing"})");
                            n += s;
                        }
                    }
            }
            catch (Exception e)
            {
                Console.WriteLine("PLAYER kit read-ahead: " + e.GetType().Name + ": " + e.Message);
            }
            return n;
        }
    }
}
