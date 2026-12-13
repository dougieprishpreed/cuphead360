using System;
using System.Reflection;

namespace Cuphead360.Player
{
    /// <summary>
    /// The attack read-ahead's watch of a boss fight (the host's side: console/ch360_imports.c, "the attack read-ahead").
    /// A boss's attacks come in an order its level fixes as it starts: LevelProperties' states each pick an attack list
    /// and a place in it at random once (AbstractLevelState), and the fight takes the next (NextPattern) as an attack
    /// begins; the state changes with the boss's health (AbstractLevelProperties.DealDamage, a state's healthTrigger).
    /// Every few frames this reads the level's properties (Level.Current's field of an AbstractLevelProperties type: its
    /// state, the state's place in its list) and tells the host which attack plays now and which comes next, so the
    /// next attack's first pages are read while this one plays, and each attack's later pages as their time nears
    /// (the host's attack_tick). Only the order is read: the fight plays as it would.
    ///
    /// An attack: its pattern's value; a state's opening (its frames before its first attack): -1 - its name's value.
    /// CH360_ATTACK_AHEAD (the player's environment; the console's env.txt): 0 off; learn: lists learned, nothing asked
    /// (the PC's traces for tools/readahead_sim.py). CH360_ATTACK_LEAD: frames each page is asked for ahead of its frame
    /// in its attack (the host's attack_tick; 60: tools/readahead_sim.py found 45-90 alike). CH360_ATTACK_SOON: the
    /// share of the boss's health above the next state's trigger at which that state's opening and first attack are
    /// asked for. The host asks only in the scenes readahead.txt names ("attack <scene>"); it learns in every one.
    /// </summary>
    internal static class AttackAhead
    {
        /// <summary>The host's "attack" import (what 1: plays now, 2: comes next, 3: may come soon (the next state near),
        /// 0: no fight; the attack; lead frames).</summary>
        public static Action<int, int, int> Host;

        static readonly string mode = Environment.GetEnvironmentVariable("CH360_ATTACK_AHEAD");
        static readonly int lead = int.TryParse(Environment.GetEnvironmentVariable("CH360_ATTACK_LEAD"), out var l) ? l : 60;
        static readonly float soon = float.TryParse(Environment.GetEnvironmentVariable("CH360_ATTACK_SOON"),
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s) ? s : 0.05f;
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        const BindingFlags Static = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

        static PropertyInfo levelCurrent;
        static bool looked, failed, fight;
        static object level, props;
        static FieldInfo statesF, stateIndexF, totalF, patternsF, patternIndexF, triggerF, nameF;
        static PropertyInfo healthP;
        static int lastState = -1, lastIndex = -1, nextAttack, soonState = -1, polls;

        /// <summary>Every few frames in play (ConsoleHost's loop).</summary>
        public static void Watch()
        {
            if (mode == "0" || failed || Host == null) return;
            try
            {
                Poll();
            }
            catch (Exception e)
            {
                failed = true;
                Console.WriteLine("ATTACK watch: " + e.GetType().Name + ": " + e.Message);
                End();
            }
        }

        static void End()
        {
            if (fight) Host?.Invoke(0, 0, 0);
            fight = false;
            lastState = lastIndex = soonState = -1;
        }

        static void Poll()
        {
            if (!looked)
            {
                looked = true;
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    var t = asm.GetType("Level");
                    if (t == null) continue;
                    levelCurrent = t.GetProperty("Current", Static);
                    break;
                }
                if (levelCurrent == null) Console.WriteLine("ATTACK watch: Level.Current not found");
            }
            object lv = levelCurrent?.GetValue(null);
            if (lv is UnityEngine.Object uo && uo == null) lv = null;
            if (!ReferenceEquals(lv, level))
            {
                End();
                level = lv;
                props = lv != null ? Properties(lv) : null;
            }
            if (props == null) return;
            var states = (Array)statesF.GetValue(props);
            if (states == null || states.Length == 0) return;
            int si = Math.Clamp((int)stateIndexF.GetValue(props), 0, states.Length - 1);
            object st = states.GetValue(si);
            // A state without an attack list (the Devil's hands and tears, the clown's rides: its own script) plays
            // as its opening throughout.
            var patterns = (Array)patternsF.GetValue(st);
            bool listed = patterns != null && patterns.Length > 0;
            int pi = listed ? (int)patternIndexF.GetValue(st) : 0;
            int ask = mode == "learn" ? 0 : lead;
            if (si != lastState)
            {   // the level's start or a new state: its opening plays until its first attack
                lastState = si;
                lastIndex = pi;
                fight = true;
                soonState = -1;
                Host(1, Opening(st), ask);
                if (listed)
                {
                    nextAttack = Attack(patterns, pi + 1);
                    Host(2, nextAttack, ask);
                }
                polls = 0;
            }
            else if (listed && pi != lastIndex)
            {   // an attack begins (NextPattern)
                lastIndex = pi;
                Host(1, Attack(patterns, pi), ask);
                nextAttack = Attack(patterns, pi + 1);
                Host(2, nextAttack, ask);
                polls = 0;
            }
            else if (++polls % 5 == 0 && listed) Host(2, nextAttack, ask);   // every 20 frames while it waits: kept
            if (si + 1 < states.Length)
            {   // the next state near: its opening and first attack
                float total = (float)totalF.GetValue(props), health = (float)healthP.GetValue(props);
                object ns = states.GetValue(si + 1);
                if (total > 0f && health / total - (float)triggerF.GetValue(ns) < soon && (soonState != si + 1 || polls % 5 == 0))
                {
                    soonState = si + 1;
                    Host(3, Opening(ns), ask);
                    var np = (Array)patternsF.GetValue(ns);
                    if (np != null && np.Length > 0) Host(3, Attack(np, (int)patternIndexF.GetValue(ns) + 1), ask);
                }
            }
        }

        static int Attack(Array patterns, int i) => Convert.ToInt32(patterns.GetValue(((i % patterns.Length) + patterns.Length) % patterns.Length));

        static int Opening(object state) => -1 - Convert.ToInt32(nameF.GetValue(state));

        /// <summary>The level's properties: its field of an AbstractLevelProperties type (null for a level without).</summary>
        static object Properties(object lv)
        {
            for (var t = lv.GetType(); t != null && t.Name != "Level"; t = t.BaseType)
                foreach (var f in t.GetFields(Any | BindingFlags.DeclaredOnly))
                {
                    var b = Generic(f.FieldType, "AbstractLevelProperties`3");
                    if (b == null) continue;
                    object p = f.GetValue(lv);
                    if (p == null) continue;
                    statesF = b.GetField("states", Any);
                    stateIndexF = b.GetField("stateIndex", Any);
                    totalF = b.GetField("TotalHealth", Any);
                    healthP = b.GetProperty("CurrentHealth", Any);
                    var sb = Generic(b.GetGenericArguments()[0], "AbstractLevelState`2");
                    if (statesF == null || stateIndexF == null || totalF == null || healthP == null || sb == null) return null;
                    patternsF = sb.GetField("patterns", Any);
                    patternIndexF = sb.GetField("patternIndex", Any);
                    triggerF = sb.GetField("healthTrigger", Any);
                    nameF = sb.GetField("stateName", Any);
                    if (patternsF == null || patternIndexF == null || triggerF == null || nameF == null) return null;
                    return p;
                }
            return null;
        }

        /// <summary>The type's base (or itself) made from the named generic type, or null.</summary>
        static Type Generic(Type t, string name)
        {
            for (; t != null; t = t.BaseType)
                if (t.IsGenericType && t.GetGenericTypeDefinition().Name == name) return t;
            return null;
        }
    }
}
