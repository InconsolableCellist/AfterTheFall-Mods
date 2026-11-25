using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace CustomAvatars.Face
{
    /// <summary>
    /// How a Unified Expressions shape value is read from what VRCFaceTracking sends. No Unity
    /// types, so src/FaceTest runs it without the game.
    ///
    /// This is the read path of the Dungeons of Eternity mod's FaceDriver
    /// (src/CustomAvatars/Face/FaceDriver.cs: <c>Read</c>, <c>TryRaw</c>, <c>Closure</c>,
    /// <c>Widen</c> and the <c>Combined</c> table), moved into its own class. Changed:
    ///   - Mathf became System.Math, and the eyelid open point is an argument, not a ModConfig entry;
    ///   - <see cref="TryRead"/> also says whether anything was found, for the status page;
    ///   - four combined parameters VRCFaceTracking sends and the other mod's table lacks were
    ///     added: LipSuckUpper, LipSuckLower, MouthDimple and MouthPress (seen in that mod's
    ///     parameter dump of 2026-08-31), each feeding its left and right shapes;
    ///   - <see cref="ParametersRead"/>, <see cref="BaseName"/> and <see cref="Classify"/> are new.
    ///     They tell which incoming parameters an avatar does not use.
    /// </summary>
    public static class FaceParams
    {
        public readonly struct CombinedSource
        {
            public readonly string Parameter;
            /// <summary>+1 takes the positive half, -1 the negative half, 0 the whole unsigned value.</summary>
            public readonly int Sign;
            public CombinedSource(string parameter, int sign) { Parameter = parameter; Sign = sign; }
        }

        /// <summary>
        /// Raw Unified Expressions name to the combined parameter that carries it, and which half.
        /// Taken from VRCFaceTracking's own combined-shape definitions.
        /// </summary>
        public static readonly Dictionary<string, CombinedSource> Combined =
            new Dictionary<string, CombinedSource>(StringComparer.Ordinal)
        {
            { "MouthCornerPullLeft",   new CombinedSource("SmileFrownLeft", 1) },
            { "MouthCornerSlantLeft",  new CombinedSource("SmileFrownLeft", 1) },
            { "MouthFrownLeft",        new CombinedSource("SmileFrownLeft", -1) },
            { "MouthCornerPullRight",  new CombinedSource("SmileFrownRight", 1) },
            { "MouthCornerSlantRight", new CombinedSource("SmileFrownRight", 1) },
            { "MouthFrownRight",       new CombinedSource("SmileFrownRight", -1) },

            { "MouthUpperRight", new CombinedSource("MouthX", 1) },
            { "MouthLowerRight", new CombinedSource("MouthX", 1) },
            { "MouthUpperLeft",  new CombinedSource("MouthX", -1) },
            { "MouthLowerLeft",  new CombinedSource("MouthX", -1) },

            { "JawRight", new CombinedSource("JawX", 1) },
            { "JawLeft",  new CombinedSource("JawX", -1) },

            { "LipFunnelUpperLeft",  new CombinedSource("LipFunnel", 0) },
            { "LipFunnelUpperRight", new CombinedSource("LipFunnel", 0) },
            { "LipFunnelLowerLeft",  new CombinedSource("LipFunnel", 0) },
            { "LipFunnelLowerRight", new CombinedSource("LipFunnel", 0) },

            { "LipPuckerUpperLeft",  new CombinedSource("LipPucker", 0) },
            { "LipPuckerUpperRight", new CombinedSource("LipPucker", 0) },
            { "LipPuckerLowerLeft",  new CombinedSource("LipPucker", 0) },
            { "LipPuckerLowerRight", new CombinedSource("LipPucker", 0) },

            { "MouthUpperUpLeft",    new CombinedSource("MouthUpperUp", 0) },
            { "MouthUpperUpRight",   new CombinedSource("MouthUpperUp", 0) },
            { "MouthLowerDownLeft",  new CombinedSource("MouthLowerDown", 0) },
            { "MouthLowerDownRight", new CombinedSource("MouthLowerDown", 0) },

            { "NoseSneerLeft",  new CombinedSource("NoseSneer", 0) },
            { "NoseSneerRight", new CombinedSource("NoseSneer", 0) },

            { "BrowInnerUpLeft",  new CombinedSource("BrowExpressionLeft", 1) },
            { "BrowOuterUpLeft",  new CombinedSource("BrowExpressionLeft", 1) },
            { "BrowLowererLeft",  new CombinedSource("BrowExpressionLeft", -1) },
            { "BrowPinchLeft",    new CombinedSource("BrowExpressionLeft", -1) },
            { "BrowInnerUpRight", new CombinedSource("BrowExpressionRight", 1) },
            { "BrowOuterUpRight", new CombinedSource("BrowExpressionRight", 1) },
            { "BrowLowererRight", new CombinedSource("BrowExpressionRight", -1) },
            { "BrowPinchRight",   new CombinedSource("BrowExpressionRight", -1) },

            { "CheekPuffLeft",  new CombinedSource("CheekPuffSuckLeft", 1) },
            { "CheekSuckLeft",  new CombinedSource("CheekPuffSuckLeft", -1) },
            { "CheekPuffRight", new CombinedSource("CheekPuffSuckRight", 1) },
            { "CheekSuckRight", new CombinedSource("CheekPuffSuckRight", -1) },

            { "TongueRight", new CombinedSource("TongueX", 1) },
            { "TongueLeft",  new CombinedSource("TongueX", -1) },
            { "TongueUp",    new CombinedSource("TongueY", 1) },
            { "TongueDown",  new CombinedSource("TongueY", -1) },

            // Added in this mod (see the class comment).
            { "LipSuckUpperLeft",  new CombinedSource("LipSuckUpper", 0) },
            { "LipSuckUpperRight", new CombinedSource("LipSuckUpper", 0) },
            { "LipSuckLowerLeft",  new CombinedSource("LipSuckLower", 0) },
            { "LipSuckLowerRight", new CombinedSource("LipSuckLower", 0) },
            { "MouthDimpleLeft",   new CombinedSource("MouthDimple", 0) },
            { "MouthDimpleRight",  new CombinedSource("MouthDimple", 0) },
            { "MouthPressLeft",    new CombinedSource("MouthPress", 0) },
            { "MouthPressRight",   new CombinedSource("MouthPress", 0) },
        };

        /// <summary>The eye parameters VRCFaceTracking sends in place of the EyeClosed, EyeWide and EyeLook shapes.</summary>
        public static readonly string[] EyeParameters = { "EyeLidLeft", "EyeLidRight", "EyeLeftX", "EyeRightX", "EyeY" };

        /// <summary>The address prefixes a parameter can arrive on, longest first.</summary>
        public static readonly string[] Prefixes = { "/avatar/parameters/FT/v2/", "/avatar/parameters/v2/", "/avatar/parameters/" };

        /// <summary>
        /// Reads one Unified Expressions shape, 0 to 1. Returns false when nothing VRCFaceTracking
        /// sent feeds it, and then <paramref name="value"/> is 0.
        /// </summary>
        public static bool TryRead(FaceState state, string ueName, float lidOpenPoint, out float value)
        {
            if (TryRaw(state, ueName, out value)) return true;

            // VRCFaceTracking's combined parameters pack a pair of opposing raw shapes into one
            // signed value (`SmileFrownLeft` is `MouthCornerPullLeft - MouthFrownLeft`). Avatars
            // built on the face-tracking templates use those names.
            if (Combined.TryGetValue(ueName, out var source) && TryRaw(state, source.Parameter, out var combined))
            {
                value = source.Sign >= 0 ? Clamp01(combined) : Clamp01(-combined);
                return true;
            }

            // VRCFaceTracking has no raw EyeClosed or EyeLook shapes. Eye openness and gaze go
            // out as EyeLidLeft/Right and EyeLeftX/EyeRightX/EyeY.
            switch (ueName)
            {
                // EyeLid rests at about 0.75 with the eye fully open; above that is a wide stare.
                case "EyeClosedLeft": return Lid(state, "EyeLidLeft", lidOpenPoint, false, out value);
                case "EyeClosedRight": return Lid(state, "EyeLidRight", lidOpenPoint, false, out value);
                case "EyeWideLeft": return Lid(state, "EyeLidLeft", lidOpenPoint, true, out value);
                case "EyeWideRight": return Lid(state, "EyeLidRight", lidOpenPoint, true, out value);

                // Gaze arrives signed on one axis per eye; the four UE directions are its halves.
                // The halves are as in the other mod's FaceDriver.
                case "EyeLookOutLeft": return Half(state, "EyeLeftX", 1, out value);
                case "EyeLookInLeft": return Half(state, "EyeLeftX", -1, out value);
                case "EyeLookOutRight": return Half(state, "EyeRightX", -1, out value);
                case "EyeLookInRight": return Half(state, "EyeRightX", 1, out value);
                case "EyeLookUpLeft":
                case "EyeLookUpRight": return Half(state, "EyeY", 1, out value);
                case "EyeLookDownLeft":
                case "EyeLookDownRight": return Half(state, "EyeY", -1, out value);
            }
            value = 0f;
            return false;
        }

        /// <summary>Eyelid value to how shut the eye is (or, for <paramref name="wide"/>, how far past open).</summary>
        public static float Closure(float lid, float openPoint)
        {
            var open = Math.Clamp(openPoint, 0.05f, 1f);
            return Clamp01((open - lid) / open);
        }

        public static float Widen(float lid, float openPoint)
        {
            var open = Math.Clamp(openPoint, 0.05f, 1f);
            if (lid <= open || open >= 0.999f) return 0f;
            return Clamp01((lid - open) / (1f - open));
        }

        private static bool Lid(FaceState state, string parameter, float openPoint, bool wide, out float value)
        {
            if (!TryRaw(state, parameter, out var lid)) { value = 0f; return false; }
            value = wide ? Widen(lid, openPoint) : Closure(lid, openPoint);
            return true;
        }

        private static bool Half(FaceState state, string parameter, int sign, out float value)
        {
            if (!TryRaw(state, parameter, out var v)) { value = 0f; return false; }
            value = Clamp01(sign * v);
            return true;
        }

        // The three addresses a name can arrive on, built once per name.
        private static readonly ConcurrentDictionary<string, string[]> Addresses =
            new ConcurrentDictionary<string, string[]>(StringComparer.Ordinal);

        /// <summary>The value of one parameter, tried on /avatar/parameters/v2/, then FT/v2/, then the bare name, as the other mod does.</summary>
        public static bool TryRaw(FaceState state, string name, out float value)
        {
            var keys = Addresses.GetOrAdd(name, static n => new[]
            {
                "/avatar/parameters/v2/" + n,
                "/avatar/parameters/FT/v2/" + n,
                "/avatar/parameters/" + n,
            });
            if (state.TryGet(keys[0], out value)) return true;
            if (state.TryGet(keys[1], out value)) return true;
            if (state.TryGet(keys[2], out value)) return true;
            value = 0f;
            return false;
        }

        public static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : float.IsNaN(v) ? 0f : v;

        /// <summary>
        /// Every parameter name that feeds at least one of <paramref name="mappedShapes"/>, and the
        /// three gaze parameters when <paramref name="eyeBones"/> is set.
        /// </summary>
        public static HashSet<string> ParametersRead(IEnumerable<string> mappedShapes, bool eyeBones)
        {
            var read = new HashSet<string>(StringComparer.Ordinal);
            foreach (var ue in mappedShapes)
            {
                if (string.IsNullOrEmpty(ue)) continue;
                read.Add(ue);
                if (Combined.TryGetValue(ue, out var c)) read.Add(c.Parameter);
                if (ue == "EyeClosedLeft" || ue == "EyeWideLeft") read.Add("EyeLidLeft");
                if (ue == "EyeClosedRight" || ue == "EyeWideRight") read.Add("EyeLidRight");
                if (ue == "EyeLookOutLeft" || ue == "EyeLookInLeft") read.Add("EyeLeftX");
                if (ue == "EyeLookOutRight" || ue == "EyeLookInRight") read.Add("EyeRightX");
                if (ue.StartsWith("EyeLookUp", StringComparison.Ordinal) || ue.StartsWith("EyeLookDown", StringComparison.Ordinal)) read.Add("EyeY");
            }
            if (eyeBones) { read.Add("EyeLeftX"); read.Add("EyeRightX"); read.Add("EyeY"); }
            return read;
        }

        /// <summary>The parameter name of an OSC address without its prefix, or null for an address that is not an avatar parameter.</summary>
        public static string BaseName(string address)
        {
            if (address == null) return null;
            for (var i = 0; i < Prefixes.Length; i++)
                if (address.StartsWith(Prefixes[i], StringComparison.Ordinal)) return address.Substring(Prefixes[i].Length);
            return null;
        }

        /// <summary>A Unified Expressions shape, a combined parameter or an eye parameter.</summary>
        public static bool IsFaceParameter(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            if (UEShapes.IdOf(name) >= 0) return true;
            if (Array.IndexOf(EyeParameters, name) >= 0) return true;
            foreach (var c in Combined.Values) if (c.Parameter == name) return true;
            return false;
        }

        public enum Kind
        {
            /// <summary>Not an avatar parameter address (for example /tracking/eye/...).</summary>
            NotAParameter,
            /// <summary>A face parameter this avatar reads.</summary>
            Used,
            /// <summary>A face parameter no shape or eye bone of this avatar reads.</summary>
            Lacking,
            /// <summary>A bit of VRCFaceTracking's binary encoding of a face parameter (`JawOpen1`, `JawXNegative`); never read.</summary>
            Binary,
            /// <summary>An avatar parameter that is not a face shape (`EyeTrackingActive` and the like).</summary>
            Other,
        }

        /// <summary>
        /// Sorts one incoming address. <paramref name="name"/> is the parameter name, or for a
        /// binary bit the face parameter it belongs to.
        /// </summary>
        public static Kind Classify(string address, HashSet<string> read, out string name)
        {
            name = BaseName(address);
            if (name == null) { name = address; return Kind.NotAParameter; }
            if (IsFaceParameter(name)) return read != null && read.Contains(name) ? Kind.Used : Kind.Lacking;

            var stem = name;
            if (stem.EndsWith("Negative", StringComparison.Ordinal)) stem = stem.Substring(0, stem.Length - 8);
            else
            {
                var end = stem.Length;
                while (end > 0 && char.IsDigit(stem[end - 1])) end--;
                if (end < stem.Length) stem = stem.Substring(0, end);
            }
            if (stem != name && IsFaceParameter(stem)) { name = stem; return Kind.Binary; }
            return Kind.Other;
        }
    }
}
