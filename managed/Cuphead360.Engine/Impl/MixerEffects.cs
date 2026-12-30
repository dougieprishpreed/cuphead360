using System;
using System.Collections.Generic;

namespace Cuphead360.Engine
{
    /// <summary>
    /// The game's AudioMixer as the host mixes it (console/ch360_fx.h): its groups with effects are buses, ordered so
    /// each comes after the groups below it and after those sending to its Duck Volume, the master last; a bus's
    /// effects run in the mixer's order. A group's attenuation comes before its effects where the mixer lists it (the
    /// game always lists it first), after them where it doesn't (the master). Their values are the snapshots' own,
    /// sent when they change.
    /// </summary>
    sealed class MixerEffects
    {
        const int Attenuation = -2, Send = -3, Duck = -5;
        public readonly MixerState Mixer;
        readonly int[] parents, volumes, busOf;
        readonly bool[] before;             // the group's attenuation comes before its effects
        readonly List<int> buses = new List<int>();
        readonly List<int[]> gains = new List<int[]>();   // each bus's volumes into the one above it
        int[] topology;
        float[] values;
        int sent = -1;
        bool moved;

        static int Index(object t, string name) { long v = Tree.Int(t, name); return v < 0 || v >= int.MaxValue ? -1 : (int)v; }

        public MixerEffects(MixerState mixer, object constant)
        {
            Mixer = mixer;
            var groups = Tree.List(constant, "groups");
            var effects = Tree.List(constant, "effects");
            int n = groups.Count;
            parents = new int[n]; volumes = new int[n]; busOf = new int[n]; before = new bool[n];
            var has = new bool[n];
            for (int g = 0; g < n; g++)
            {
                parents[g] = Index(groups[g], "parentConstantIndex");
                volumes[g] = Index(groups[g], "volumeIndex");
                busOf[g] = -1;
            }
            var units = new List<int>();    // the effects handed on, by their index in the mixer
            for (int e = 0; e < effects.Count; e++)
            {
                int g = Index(effects[e], "groupConstantIndex"), type = (int)Tree.Int(effects[e], "type");
                if (g < 0 || g >= n) continue;
                if (type == Attenuation) before[g] = true;
                else if (!Tree.Bool(effects[e], "bypass")) { units.Add(e); has[g] = true; }
            }
            // the master closes the list even without effects of its own
            for (int g = 0; g < n; g++) if (parents[g] < 0) has[g] = true;
            var waits = new HashSet<int>[n];
            for (int g = 0; g < n; g++) waits[g] = new HashSet<int>();
            for (int g = 0; g < n; g++) if (has[g] && parents[g] >= 0) waits[Above(g, has)].Add(g);
            foreach (int e in units)
            {
                if ((int)Tree.Int(effects[e], "type") != Send) continue;
                int target = Index(effects[e], "sendTargetEffectIndex");
                if (target >= 0) waits[Index(effects[target], "groupConstantIndex")].Add(Index(effects[e], "groupConstantIndex"));
            }
            for (bool more = true; more;)
            {
                more = false;
                for (int g = n - 1; g >= 0; g--)
                {
                    if (!has[g] || busOf[g] >= 0) continue;
                    bool ready = true;
                    foreach (int w in waits[g]) if (busOf[w] < 0) { ready = false; break; }
                    if (!ready) continue;
                    busOf[g] = buses.Count;
                    buses.Add(g);
                    more = true;
                }
            }
            int count = 0;
            for (int g = 0; g < n; g++) if (has[g]) count++;
            if (buses.Count != count) { AssetDb.Problem("AudioMixer: its sends go round in a circle, no effects"); buses.Clear(); return; }

            var topo = new List<int> { buses.Count, units.Count, mixer.To.Length };
            foreach (int g in buses)
            {
                var path = new List<int>();
                if (!before[g]) path.Add(volumes[g]);
                int up = parents[g];
                for (; up >= 0 && !has[up]; up = parents[up]) path.Add(volumes[up]);
                if (up >= 0 && before[up]) path.Add(volumes[up]);
                topo.Add(up < 0 ? -1 : busOf[up]);
                gains.Add(path.ToArray());
            }
            foreach (int e in units)
            {
                var ps = Tree.List(effects[e], "parameterIndices");
                topo.Add((int)Tree.Int(effects[e], "type"));
                topo.Add(busOf[Index(effects[e], "groupConstantIndex")]);
                topo.Add(Index(effects[e], "wetMixLevelIndex"));
                topo.Add(units.IndexOf(Index(effects[e], "sendTargetEffectIndex")));
                topo.Add(ps.Count);
                foreach (var p in ps) topo.Add((int)(long)p);
            }
            topology = topo.ToArray();
            values = new float[mixer.To.Length + buses.Count];
        }

        int Above(int g, bool[] has)
        {
            int up = parents[g];
            while (!has[up]) up = parents[up];
            return up;
        }

        /// <summary>The bus a group's voices mix into, and how many of the group's volumes (its own first, up the chain) come before it.</summary>
        public void Place(int group, out int bus, out int near)
        {
            bus = -1; near = 0;
            if (buses.Count == 0) return;
            for (int g = group; g >= 0; g = parents[g])
            {
                if (busOf[g] >= 0) { bus = busOf[g]; if (before[g]) near++; return; }
                near++;
            }
        }

        public void Update(Audio.IHostMixer host)
        {
            if (buses.Count == 0) return;
            bool moving = Mixer.Moving;
            if (sent == Mixer.Version && !moving && !moved) return;
            sent = Mixer.Version;
            moved = moving;                 // once more when a transition has ended, at its end
            int n = values.Length - buses.Count;
            for (int i = 0; i < n; i++) values[i] = Mixer.Value(i);
            for (int b = 0; b < buses.Count; b++)
            {
                float db = 0f;
                foreach (int v in gains[b]) db += values[v];
                values[n + b] = db <= -80f ? 0f : (float)Math.Pow(10.0, db / 20.0);
            }
            host.Effects(topology, values);
            topology = null;
        }
    }
}
