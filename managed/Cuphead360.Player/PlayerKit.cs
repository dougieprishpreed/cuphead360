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

        /// <summary>A player's super, read ahead again while their meter is full (Watch).</summary>
        sealed class SuperAsk { public object Stats; public UnityEngine.Object Prefab, Other; public bool Logged; }
        static readonly System.Collections.Generic.List<SuperAsk> supers = new System.Collections.Generic.List<SuperAsk>();
        static string supersScene;
        static bool watchFailed;
        /// <summary>
        /// CH360_SUPER_AHEAD_CARDS: Watch asks for the super once the meter has this many cards less than full (0: full,
        /// the default; -1: never).
        /// </summary>
        static readonly int superCards = int.TryParse(Environment.GetEnvironmentVariable("CH360_SUPER_AHEAD_CARDS"), out int c) ? c : 0;

        /// <summary>
        /// CH360_SUPER_AT_HOLD=1: the super read at a level's hold too, as before the fifty-fourth run's build. Off: its
        /// pages (the ghost super's 30 MB with its intro's effects) sat undrawn through a level's first minute and outlasted
        /// the warm start's (an undrawn warm page gives way first): Saltbaker's first attacks waited for pages read under
        /// the hold and let go before they came. Watch reads it when the meter is full, as it did already.
        /// </summary>
        static readonly bool superAtHold = Environment.GetEnvironmentVariable("CH360_SUPER_AT_HOLD") == "1";

        /// <summary>
        /// In play, a few times a second: the super of each player whose meter is full asked for again (the game starts
        /// it at the press with a full meter: LevelPlayerWeaponManager's HandleWeaponSuper, PlanePlayerWeaponManager's).
        /// Read at the hold only, its pages were the first to go in a tight fight: the Devil's first ghost super, 69 s
        /// in, waited for its pages (simulated: 106 ms and four frames over 60), and Esther's plane super's 13 MB were
        /// read again with no lead. Asked while the meter is full, they're in (and kept) by the press.
        /// </summary>
        public static void Watch()
        {
            RefreshSkips();
            if (supers.Count == 0 || superCards < 0 || watchFailed) return;
            if (Cuphead360.Engine.Scenes.Active?.Name != supersScene) { supers.Clear(); return; }
            try
            {
                foreach (var s in supers)
                {
                    if (s.Stats is UnityEngine.Object o && o == null) continue;
                    float meter = Member(s.Stats, "SuperMeter") is float m ? m : 0f, max = Member(s.Stats, "SuperMeterMax") is float x ? x : 0f;
                    if (max <= 0f || meter < max - 10f * superCards - 0.01f) continue;
                    int n = Cuphead360.Engine.RenderList.AheadHierarchy(s.Prefab, s.Other);
                    if (trace && !s.Logged) Console.WriteLine($"PLAYER kit: {s.Prefab?.name} read ahead at a full meter: {n} sprites and clips");
                    s.Logged = true;
                }
            }
            catch (Exception e)
            {
                watchFailed = true;
                Console.WriteLine("PLAYER kit super watch: " + e.GetType().Name + ": " + e.Message);
            }
        }

        /// <summary>
        /// The player's animator drives three children together, Cuphead, Mugman and Ms. Chalice
        /// (LevelPlayerAnimationController's GameObjects, PlanePlayerAnimationController's Transforms), and the game switches
        /// one on. Its read-ahead asked for all three's frames: in a PC trace of Saltbaker with Cuphead, 10 MB of Mugman's
        /// and Ms. Chalice's pages at every level's hold, never drawn, and the console's level starts held 68 MB of the
        /// player's art (the fifty-fourth run). Each such animator is found at its first read-ahead (RenderList.FirstAheadOf)
        /// and told which children are off (RenderList.SkipInactiveParts), again under a level's hold and with Watch
        /// (Ms. Chalice's charm switches her on as a level starts).
        /// </summary>
        sealed class SkipParts { public Cuphead360.Engine.NAnimator Animator; public UnityEngine.Object[] Parts; }
        static readonly System.Collections.Generic.List<SkipParts> skips = new System.Collections.Generic.List<SkipParts>();
        static Type levelAnim, planeAnim;
        static bool animLooked, skipFailed;

        public static void FirstAhead(Cuphead360.Engine.NAnimator a)
        {
            if (skipFailed || a?.GameObject == null) return;
            try
            {
                if (!animLooked)
                {
                    animLooked = true;
                    levelAnim = GameType("LevelPlayerAnimationController");
                    planeAnim = GameType("PlanePlayerAnimationController");
                }
                if (levelAnim == null && planeAnim == null) return;
                foreach (var c in a.GameObject.Components)
                {
                    var m = c.Managed;
                    if (m == null) continue;
                    var t = m.GetType();
                    if (t != levelAnim && t != planeAnim) continue;
                    var parts = new UnityEngine.Object[] {
                        Member(m, "cuphead") as UnityEngine.Object, Member(m, "mugman") as UnityEngine.Object, Member(m, "chalice") as UnityEngine.Object };
                    skips.RemoveAll(s => s.Animator == null || s.Animator.Destroyed || s.Animator == a);
                    skips.Add(new SkipParts { Animator = a, Parts = parts });
                    Cuphead360.Engine.RenderList.SkipInactiveParts(a, parts);
                    if (trace) Console.WriteLine($"PLAYER kit: {t.Name} on {a.GameObject.Name}: the characters switched off left out of its read-ahead ({a.AheadSkipCount} paths)");
                    return;
                }
            }
            catch (Exception e)
            {
                skipFailed = true;
                Console.WriteLine("PLAYER kit characters: " + e.GetType().Name + ": " + e.Message);
            }
        }

        /// <summary>The player animators' children switched off, looked at again (a level's hold, Watch).</summary>
        public static void RefreshSkips()
        {
            if (skips.Count == 0 || skipFailed) return;
            try
            {
                for (int i = skips.Count - 1; i >= 0; i--)
                {
                    var s = skips[i];
                    if (s.Animator == null || s.Animator.Destroyed) { skips.RemoveAt(i); continue; }
                    Cuphead360.Engine.RenderList.SkipInactiveParts(s.Animator, s.Parts);
                }
            }
            catch (Exception e)
            {
                skipFailed = true;
                Console.WriteLine("PLAYER kit characters: " + e.GetType().Name + ": " + e.Message);
            }
        }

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
            supers.Clear();
            supersScene = Cuphead360.Engine.Scenes.Active?.Name;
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
                        var superPrefabs = Member(m, "superPrefabs");
                        var super = Member(loadout, "super");
                        var get = superPrefabs?.GetType().GetMethod("GetPrefab", Any);
                        if (get != null && super != null && get.Invoke(superPrefabs, new[] { super }) is UnityEngine.Object prefab)
                        {
                            UnityEngine.Object other = null;
                            if (!(Member(prefab, "isChaliceSuper") is bool chalice && chalice))
                            {
                                bool mugman = Static(playerManager, "player1IsMugman") is bool b && b;
                                bool two = Member(player, "id")?.ToString() == "PlayerTwo";
                                // player one plays Mugman if player1IsMugman; player two the other one
                                other = Member(prefab, (mugman != two) ? "cuphead" : "mugman") as UnityEngine.Object;
                            }
                            // read when the meter is full (Watch), not here (SuperAtHold)
                            int s = superAtHold ? Cuphead360.Engine.RenderList.AheadHierarchy(prefab, other) : 0;
                            if (trace) Console.WriteLine($"PLAYER kit: super {prefab.name}: {s} sprites and clips (left out: {other?.name ?? "nothing"})");
                            n += s;
                            if (Member(loadout, "charm")?.ToString() != "charm_EX")   // the EX charm takes the super's place
                                supers.Add(new SuperAsk { Stats = Member(player, "stats"), Prefab = prefab, Other = other });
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
                            int s = superAtHold ? Cuphead360.Engine.RenderList.AheadHierarchy(super, other) : 0;
                            if (trace) Console.WriteLine($"PLAYER kit: plane super {super.name}: {s} sprites and clips (left out: {other?.name ?? "nothing"})");
                            n += s;
                            if (Member(Member(Member(player, "stats"), "Loadout"), "charm")?.ToString() != "charm_EX")
                                supers.Add(new SuperAsk { Stats = Member(player, "stats"), Prefab = super, Other = other });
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
