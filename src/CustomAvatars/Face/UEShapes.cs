using System;
using System.Collections.Generic;

namespace CustomAvatars.Face
{
    /// <summary>
    /// The Unified Expressions shape names, copied from the Dungeons of Eternity mod
    /// (src/CustomAvatars/Face/UEShapes.cs). There the order is the wire contract of its peer
    /// face stream. This mod sends nothing, so here the list only tells a face shape name from
    /// any other parameter VRCFaceTracking sends. The order is kept anyway, so the two lists
    /// stay comparable line by line.
    /// </summary>
    public static class UEShapes
    {
        public static readonly string[] Canonical =
        {
            "EyeLookOutRight","EyeLookInRight","EyeLookUpRight","EyeLookDownRight",
            "EyeLookOutLeft","EyeLookInLeft","EyeLookUpLeft","EyeLookDownLeft",

            "EyeClosedRight","EyeClosedLeft","EyeSquintRight","EyeSquintLeft",
            "EyeWideRight","EyeWideLeft","EyeDilationRight","EyeDilationLeft",
            "EyeConstrictRight","EyeConstrictLeft",

            "BrowPinchRight","BrowPinchLeft","BrowLowererRight","BrowLowererLeft",
            "BrowInnerUpRight","BrowInnerUpLeft","BrowOuterUpRight","BrowOuterUpLeft",

            "NoseSneerRight","NoseSneerLeft","NasalDilationRight","NasalDilationLeft",
            "NasalConstrictRight","NasalConstrictLeft",

            "CheekSquintRight","CheekSquintLeft","CheekPuffRight","CheekPuffLeft",
            "CheekSuckRight","CheekSuckLeft",

            "JawOpen","MouthClosed","JawRight","JawLeft","JawForward","JawBackward",
            "JawClench","JawMandibleRaise",

            "LipSuckUpperRight","LipSuckUpperLeft","LipSuckLowerRight","LipSuckLowerLeft",
            "LipSuckCornerRight","LipSuckCornerLeft",
            "LipFunnelUpperRight","LipFunnelUpperLeft","LipFunnelLowerRight","LipFunnelLowerLeft",
            "LipPuckerUpperRight","LipPuckerUpperLeft","LipPuckerLowerRight","LipPuckerLowerLeft",

            "MouthUpperUpRight","MouthUpperUpLeft","MouthLowerDownRight","MouthLowerDownLeft",
            "MouthUpperDeepenRight","MouthUpperDeepenLeft",
            "MouthUpperRight","MouthUpperLeft","MouthLowerRight","MouthLowerLeft",
            "MouthCornerPullRight","MouthCornerPullLeft","MouthCornerSlantRight","MouthCornerSlantLeft",
            "MouthFrownRight","MouthFrownLeft","MouthStretchRight","MouthStretchLeft",
            "MouthDimpleRight","MouthDimpleLeft","MouthRaiserUpper","MouthRaiserLower",
            "MouthPressRight","MouthPressLeft","MouthTightenerRight","MouthTightenerLeft",

            "TongueOut","TongueUp","TongueDown","TongueRight","TongueLeft","TongueRoll",
            "TongueBendDown","TongueCurlUp","TongueSquish","TongueFlat",
            "TongueTwistRight","TongueTwistLeft",
        };

        public static int Count => Canonical.Length;

        private static readonly Dictionary<string, int> Index = Build();

        private static Dictionary<string, int> Build()
        {
            var map = new Dictionary<string, int>(Canonical.Length, StringComparer.Ordinal);
            for (var i = 0; i < Canonical.Length; i++) map[Canonical[i]] = i;
            return map;
        }

        /// <summary>The index of a shape name in <see cref="Canonical"/>, or -1 if it is not a Unified Expressions shape.</summary>
        public static int IdOf(string name) =>
            name != null && Index.TryGetValue(name, out var id) ? id : -1;
    }
}
