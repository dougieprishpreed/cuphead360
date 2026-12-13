using System;
using System.Text;

namespace Cuphead360.Engine
{
    /// <summary>
    /// Decoded strings shared: a name decoded again (an atlas's name in each of its sprites, an event's type name in
    /// each UI graphic, an animator's names in each copy) returns the copy made before instead of a new one. The Devil's
    /// heap held 4.2 MB of such copies (work/t67/devil_strings.txt: 139k strings, 65k distinct). A direct-mapped table
    /// of recent strings by their bytes' hash: a miss is the old decode; emptied at each unload pass (Unload.Run), so it
    /// keeps no string past the scene that read it.
    /// </summary>
    public static class SharedText
    {
        const int Bits = 14;
        static readonly string[] slots = new string[1 << Bits];
        static readonly uint[] hashes = new uint[1 << Bits];

        public static string Get(byte[] b, int at, int n)
        {
            if (n <= 0) return "";
            if (n > 200) return Encoding.UTF8.GetString(b, at, n);
            uint h = 2166136261;
            int high = 0;
            for (int i = 0; i < n; i++) { byte c = b[at + i]; h = (h ^ c) * 16777619; high |= c; }
            if (high >= 0x80) return Encoding.UTF8.GetString(b, at, n);   // not ASCII: compared as bytes below, so not kept
            int k = (int)(h >> (32 - Bits));
            var s = slots[k];
            if (s != null && hashes[k] == h && s.Length == n)
            {
                int i = 0;
                while (i < n && s[i] == (char)b[at + i]) i++;
                if (i == n) return s;
            }
            s = Encoding.UTF8.GetString(b, at, n);
            slots[k] = s;
            hashes[k] = h;
            return s;
        }

        public static void Clear() => Array.Clear(slots, 0, slots.Length);
    }
}
