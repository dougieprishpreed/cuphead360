using System;
using System.Collections.Generic;

namespace Cuphead360.Engine
{
    /// <summary>
    /// A converted object read field by field from its bytes, with no tree built. The records a level's load reads by the
    /// thousand (sprites, animation clips, animator controllers, sprite atlases) are read so: as trees, Cagney
    /// Carnation's 7,500 sprites, 600 clips (each parsed two or three times) and 150 controllers were ~28 MB of boxed
    /// numbers and dictionaries, and the console spent 13 of that load's 21 seconds collecting them.
    /// A value of another kind than the field's is taken as Tree's helpers take it (the default), but where the bytes
    /// can't be read the same way straight, Bad is set and the caller reads the tree instead. Nothing here reads another
    /// object: the bytes may be the block cache's own or the shared buffer's, gone at the next read.
    /// CH360_TREES=1: everything through the trees (a PC check; the player's "directcheck" compares the two).
    /// </summary>
    internal struct ChobCursor
    {
        byte[] d;
        int p;
        string[] strings;
        ushort[] keys;
        public bool Bad;

        internal static bool Trees = Environment.GetEnvironmentVariable("CH360_TREES") == "1";
        /// <summary>Objects read so (the load's report).</summary>
        public static int Objects;

        /// <summary>The object's bytes, or false: it has none to read (a tree set at run time).</summary>
        public static bool Open(ChobObject co, out ChobCursor c)
        {
            c = default;
            if (Trees || co == null || co.File == null) return false;
            if (!co.Bytes(out c.d, out c.p, out c.strings)) return false;
            c.keys = co.File.Keys(c.strings);
            Objects++;
            return true;
        }

        /// <summary>The names read this way; their numbers in a file's string table (ChobFile.Keys).</summary>
        public enum K : ushort
        {
            None,
            name, rect, border, pixelsToUnits, pivot, renderDataKey, atlasTags, spriteAtlas, rd, texture, textureRect, textureRectOffset,
            uvTransform, settingsRaw, vertexData, vertexCount, channels, dataSize, indexBuffer, stream, offset, format, dimension,
            x, y, z, w, width, height, data0, data1, data2, data3, tag, renderDataMap,
            sampleRate, muscleClip, startTime, stopTime, loopTime, clip, data, streamedClip, curveCount, denseClip, denseCurveCount, frameCount,
            beginTime, sampleArray, constantClip, clipBindingConstant, genericBindings, pptrCurveMapping, path, attribute, script, typeID,
            customType, isPPtrCurve, events, time, functionName, floatParameter, objectReferenceParameter, intParameter, messageOptions,
            tos, animationClips, controller, layerArray, stateMachineArray, values, defaultValues, stateMachineIndex, motionSetIndex, binding,
            defaultWeight, syncedTiming, stateArray, anyStateTransitions, selectorArray, defaultState, transitions, blendTreeIndices, blendTrees,
            nameID, pathID, fullPathID, tagID, speedParamID, speed, cycleOffset, writeDefaults, loop, conditions, destinationState, id, userID,
            transitionDuration, transitionOffset, exitTime, hasExitTime, hasFixedDuration, canTransitionToSelf, destination, isEntry,
            conditionMode, eventID, eventThreshold, nodeArray, blendType, blendEventID, childIndices, blend1dData, childThresholds, clipID,
            valueArray, type, index, floatValues, intValues, boolValues,
            Count
        }

        static readonly string[] names =
        {
            null,
            "m_Name", "m_Rect", "m_Border", "m_PixelsToUnits", "m_Pivot", "m_RenderDataKey", "m_AtlasTags", "m_SpriteAtlas", "m_RD", "texture", "textureRect", "textureRectOffset",
            "uvTransform", "settingsRaw", "m_VertexData", "m_VertexCount", "m_Channels", "m_DataSize", "m_IndexBuffer", "stream", "offset", "format", "dimension",
            "x", "y", "z", "w", "width", "height", "data[0]", "data[1]", "data[2]", "data[3]", "m_Tag", "m_RenderDataMap",
            "m_SampleRate", "m_MuscleClip", "m_StartTime", "m_StopTime", "m_LoopTime", "m_Clip", "data", "m_StreamedClip", "curveCount", "m_DenseClip", "m_CurveCount", "m_FrameCount",
            "m_BeginTime", "m_SampleArray", "m_ConstantClip", "m_ClipBindingConstant", "genericBindings", "pptrCurveMapping", "path", "attribute", "script", "typeID",
            "customType", "isPPtrCurve", "m_Events", "time", "functionName", "floatParameter", "objectReferenceParameter", "intParameter", "messageOptions",
            "m_TOS", "m_AnimationClips", "m_Controller", "m_LayerArray", "m_StateMachineArray", "m_Values", "m_DefaultValues", "m_StateMachineIndex", "m_StateMachineMotionSetIndex", "m_Binding",
            "m_DefaultWeight", "m_SyncedLayerAffectsTiming", "m_StateConstantArray", "m_AnyStateTransitionConstantArray", "m_SelectorStateConstantArray", "m_DefaultState", "m_TransitionConstantArray", "m_BlendTreeConstantIndexArray", "m_BlendTreeConstantArray",
            "m_NameID", "m_PathID", "m_FullPathID", "m_TagID", "m_SpeedParamID", "m_Speed", "m_CycleOffset", "m_WriteDefaultValues", "m_Loop", "m_ConditionConstantArray", "m_DestinationState", "m_ID", "m_UserID",
            "m_TransitionDuration", "m_TransitionOffset", "m_ExitTime", "m_HasExitTime", "m_HasFixedDuration", "m_CanTransitionToSelf", "m_Destination", "m_IsEntry",
            "m_ConditionMode", "m_EventID", "m_EventThreshold", "m_NodeArray", "m_BlendType", "m_BlendEventID", "m_ChildIndices", "m_Blend1dData", "m_ChildThresholdArray", "m_ClipID",
            "m_ValueArray", "m_Type", "m_Index", "m_FloatValues", "m_IntValues", "m_BoolValues",
        };

        static Dictionary<string, ushort> numbers;

        /// <summary>A string table's names as numbers (None: not one of them).</summary>
        public static ushort[] Number(string[] table)
        {
            if (numbers == null)
            {
                if (names.Length != (int)K.Count) throw new InvalidOperationException("ChobCursor's names don't match their numbers");
                numbers = new Dictionary<string, ushort>(names.Length, StringComparer.Ordinal);
                for (int i = 1; i < names.Length; i++) numbers.Add(names[i], (ushort)i);
            }
            var n = new ushort[table.Length];
            for (int i = 0; i < n.Length; i++) if (table[i] != null && numbers.TryGetValue(table[i], out var k)) n[i] = k;
            return n;
        }

        public byte[] Buffer => d;
        public int Pos { get => p; set => p = value; }

        uint U32()
        {
            uint v = BitConverter.ToUInt32(d, p);
            p += 4;
            return BitConverter.IsLittleEndian ? v : System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(v);
        }

        /// <summary>A map's entry's name (its value comes next).</summary>
        public K Key() => (K)keys[U32()];

        /// <summary>A map's entries' count (another value is stepped over: none).</summary>
        public int Map()
        {
            if (d[p] == 9) { p++; return (int)U32(); }
            Skip();
            return 0;
        }

        /// <summary>A list's elements' count (another value is stepped over: none; bytes aren't read as a list here).</summary>
        public int List()
        {
            if (d[p] == 8) { p++; return (int)U32(); }
            if (d[p] == 7) Bad = true;
            Skip();
            return 0;
        }

        public void Skip()
        {
            byte tag = d[p++];
            switch (tag)
            {
                case 0: case 1: case 2: return;
                case 3: while ((d[p++] & 0x80) != 0) { } return;
                case 4: p += 4; return;
                case 5: p += 8; return;
                case 6: case 7: { int n = (int)U32(); p += n; return; }
                case 8: { int n = (int)U32(); for (int i = 0; i < n; i++) Skip(); return; }
                case 9: { int n = (int)U32(); for (int i = 0; i < n; i++) { p += 4; Skip(); } return; }
                case 10: p += 12; return;
            }
            throw new System.IO.InvalidDataException("bad CHOB value tag " + tag + " at " + (p - 1));
        }

        long Number()
        {
            uint b = d[p++];
            if (b < 0x80) return (int)(b >> 1) ^ -(int)(b & 1);
            // most numbers here are 32 bits (hashes, floats' words) in five bytes: no 64-bit shifts for them
            uint lo = b & 0x7F;
            int shift = 7;
            for (; ; )
            {
                b = d[p++];
                if (shift == 28) break;
                lo |= (b & 0x7F) << shift;
                if (b < 0x80) return (int)(lo >> 1) ^ -(int)(lo & 1);
                shift += 7;
            }
            ulong z = lo | (ulong)(b & 0x7F) << 28;
            shift = 35;
            while (b >= 0x80) { b = d[p++]; z |= (ulong)(b & 0x7F) << shift; shift += 7; }
            return (long)(z >> 1) ^ -(long)(z & 1);
        }

        public long Int(long def = 0)
        {
            switch (d[p])
            {
                case 3: p++; return Number();
                case 1: p++; return 0;
                case 2: p++; return 1;
            }
            Skip();
            return def;
        }

        public float Float(float def = 0)
        {
            switch (d[p])
            {
                case 4: p++; return BitConverter.Int32BitsToSingle((int)U32());
                case 3: p++; return Number();
                case 5: { p++; ulong lo = U32(), hi = U32(); return (float)BitConverter.Int64BitsToDouble((long)(lo | hi << 32)); }
            }
            Skip();
            return def;
        }

        public bool Bool(bool def = false)
        {
            switch (d[p])
            {
                case 1: p++; return false;
                case 2: p++; return true;
                case 3: p++; return Number() != 0;
            }
            Skip();
            return def;
        }

        /// <summary>A text, or null for another value.</summary>
        public string StrOrNull()
        {
            if (d[p] != 6) { Skip(); return null; }
            p++;
            int n = (int)U32();
            var s = SharedText.Get(d, p, n);
            p += n;
            return s;
        }
        public string Str() => StrOrNull() ?? "";

        public PPtr Ptr()
        {
            if (d[p] != 10) { Skip(); return default; }
            p++;
            int f = (int)U32();
            ulong lo = U32(), hi = U32();
            return new PPtr(f, (long)(lo | hi << 32));
        }

        /// <summary>Bytes: where they lie in Buffer (false: another value, stepped over; a list that could be bytes sets Bad).</summary>
        public bool Bytes(out int at, out int count)
        {
            at = count = 0;
            if (d[p] != 7)
            {
                if (d[p] == 8) Bad = true;
                Skip();
                return false;
            }
            p++;
            count = (int)U32();
            at = p;
            p += count;
            return true;
        }

        /// <summary>A list of numbers as floats.</summary>
        public float[] Floats()
        {
            int n = List();
            if (n == 0) return Array.Empty<float>();
            var r = new float[n];
            for (int i = 0; i < n; i++) r[i] = Float();
            return r;
        }

        static uint[] words = new uint[4096];
        /// <summary>A list of whole numbers' low 32 bits in a shared array (overwritten by the next call).</summary>
        public uint[] Words(out int n)
        {
            n = List();
            if (words.Length < n) words = new uint[n + n / 2];
            for (int i = 0; i < n; i++) words[i] = d[p] == 3 ? NextWord() : (uint)Int();
            return words;
        }
        uint NextWord() { p++; return (uint)Number(); }

        public UnityEngine.Vector2 Vec2()
        {
            float x = 0, y = 0;
            for (int n = Map(); n > 0; n--)
                switch (Key())
                {
                    case K.x: x = Float(); break;
                    case K.y: y = Float(); break;
                    default: Skip(); break;
                }
            return new UnityEngine.Vector2(x, y);
        }

        public UnityEngine.Vector4 Vec4()
        {
            float x = 0, y = 0, z = 0, w = 0;
            for (int n = Map(); n > 0; n--)
                switch (Key())
                {
                    case K.x: x = Float(); break;
                    case K.y: y = Float(); break;
                    case K.z: z = Float(); break;
                    case K.w: w = Float(); break;
                    default: Skip(); break;
                }
            return new UnityEngine.Vector4(x, y, z, w);
        }

        public UnityEngine.Rect Rect()
        {
            float x = 0, y = 0, w = 0, h = 0;
            for (int n = Map(); n > 0; n--)
                switch (Key())
                {
                    case K.x: x = Float(); break;
                    case K.y: y = Float(); break;
                    case K.width: w = Float(); break;
                    case K.height: h = Float(); break;
                    default: Skip(); break;
                }
            return new UnityEngine.Rect(x, y, w, h);
        }

        /// <summary>
        /// Into the "data" of an offset pointer ({data = ...}), its value next: true, and the entries after it are left
        /// to EndData. False: no data (stepped over).
        /// </summary>
        public bool Data(out int after)
        {
            after = 0;
            int n = Map();
            while (n > 0)
            {
                n--;
                if (Key() == K.data) { after = n; return true; }
                Skip();
            }
            return false;
        }
        public void EndData(int after) { for (; after > 0; after--) { p += 4; Skip(); } }

        /// <summary>
        /// An asset's m_Name: read straight for the kinds whose tree nothing else asks for, from the tree for the others
        /// (their other fields are read from it next).
        /// </summary>
        public static string NameOf(ChobObject co)
        {
            if (co.Parsed == null && (co.Type == "Sprite" || co.Type == "AnimationClip" || co.Type == "AnimatorController" || co.Type == "SpriteAtlas") && Open(co, out var c))
            {
                for (int n = c.Map(); n > 0; n--)
                {
                    if (c.Key() == K.name) return c.Str();
                    c.Skip();
                }
                return "";
            }
            return Tree.Str(co.Tree, "m_Name");
        }
    }
}
