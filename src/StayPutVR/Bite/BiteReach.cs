using System;

namespace StayPutVR.Bite
{
    /// <summary>
    /// Whether a point on another player's body is within biting reach of your head. Pure, so the
    /// tests run it; positions are plain floats.
    ///
    /// The rule is DoE's, horizontal distance plus a vertical window plus a facing cone, with the
    /// numbers re-derived for this game. DoE needed a 0.9 m vertical window because its remote
    /// puppet pinned the head at 1.48 m; here the remote body is posed from the other player's
    /// tracked head and hands (PlayerBodyBehaviour.GetBonePosition), so the points are where they
    /// look, and the window can be tight. The points tried are the other player's head and both
    /// hands, which is what you can actually reach with your mouth in VR.
    /// </summary>
    public static class BiteReach
    {
        /// <summary>Horizontal reach from your head (the camera) to the point.</summary>
        public const float Horizontal = 0.40f;
        /// <summary>How far above or below your head the point may be.</summary>
        public const float Vertical = 0.40f;
        /// <summary>How far off your gaze, measured horizontally, in degrees.</summary>
        public const float FacingDegrees = 70f;
        /// <summary>Closer than this the direction is meaningless, so the facing test is skipped.</summary>
        public const float FacingMinDistance = 0.12f;

        /// <summary>Null when the point is in reach; otherwise why not. <paramref name="flat"/> is the horizontal distance.</summary>
        public static string Test(float hx, float hy, float hz, float fx, float fz, float px, float py, float pz, out float flat)
        {
            float dx = px - hx, dy = py - hy, dz = pz - hz;
            flat = (float)Math.Sqrt(dx * dx + dz * dz);
            if (float.IsNaN(flat)) return "no position";
            if (flat > Horizontal) return $"{flat:0.00} m away (reach {Horizontal:0.00} m)";
            if (Math.Abs(dy) > Vertical) return $"{Math.Abs(dy):0.00} m above or below your head (window {Vertical:0.00} m)";
            var fl = (float)Math.Sqrt(fx * fx + fz * fz);
            if (flat >= FacingMinDistance && fl > 1e-3f)
            {
                var cos = (dx * fx + dz * fz) / (flat * fl);
                var limit = (float)Math.Cos(FacingDegrees * Math.PI / 180.0);
                if (cos < limit) return $"{Math.Acos(Math.Clamp(cos, -1f, 1f)) * 180.0 / Math.PI:0} degrees off your gaze (limit {FacingDegrees:0})";
            }
            return null;
        }
    }
}
