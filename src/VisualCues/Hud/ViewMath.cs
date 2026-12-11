using System;

namespace VisualCues.Hud
{
    /// <summary>
    /// What counts as "in view" and where an indicator for something outside it goes. Pure
    /// arithmetic on flat (x, z) directions, so the test project can compile it without Unity.
    ///
    /// 0.3.0 rule, from the second headset session (2026-12-11, "circles over every enemy, ones
    /// crawling on the ceiling"): only the left-right angle counts. A source within
    /// <c>view_angle</c> degrees either side of where you face is in view and gets nothing
    /// drawn, whether you can see it, it is behind a wall, or it is on the ceiling above you;
    /// a source almost straight above or below you counts as in view too, because it has no
    /// side to turn to. Anything else gets an arc on the edge ring: right of the view on the
    /// right side of the ring, behind you at the bottom, left on the left. The 0.2.0 rule (a
    /// view cone plus a line-of-sight ray) put circles on enemies you were looking at through
    /// a wall or at the ceiling.
    /// </summary>
    public static class ViewMath
    {
        /// <summary>Closer than this, measured flat, the source is above or below you: in view.</summary>
        public const float OverheadMeters = 1.0f;

        /// <summary>Sectors are this wide. Sources in one sector share one indicator.</summary>
        public const float SectorDegrees = 45f;
        public const int Sectors = 8;

        /// <summary>Yaw of a flat direction in degrees, 0 = +z, +90 = +x.</summary>
        public static float Yaw(float x, float z) => (float)(Math.Atan2(x, z) * 180.0 / Math.PI);

        /// <summary>Signed angle from <paramref name="a"/> to <paramref name="b"/> in -180..180.</summary>
        public static float DeltaAngle(float a, float b)
        {
            var d = (b - a) % 360f;
            if (d > 180f) d -= 360f;
            if (d <= -180f) d += 360f;
            return d;
        }

        /// <summary>
        /// Degrees from the flat forward (<paramref name="fx"/>, <paramref name="fz"/>) to the flat
        /// direction (<paramref name="dx"/>, <paramref name="dz"/>): positive to the right
        /// (clockwise seen from above, Unity's left-handed y-up), 180 straight behind.
        /// </summary>
        public static float Bearing(float fx, float fz, float dx, float dz) => DeltaAngle(Yaw(fx, fz), Yaw(dx, dz));

        /// <summary>In view: within <paramref name="viewAngle"/> left or right, or straight above or below you.</summary>
        public static bool InView(float bearing, float flatDistance, float viewAngle)
            => flatDistance < OverheadMeters || Math.Abs(bearing) <= viewAngle;

        /// <summary>
        /// The unit direction on the ring, x right and y up, for a bearing: 90 (right) is the right
        /// side, 180 (behind) the bottom, -90 the left side.
        /// </summary>
        public static void RingDirection(float bearing, out float x, out float y)
        {
            var r = bearing * Math.PI / 180.0;
            x = (float)Math.Sin(r);
            y = (float)Math.Cos(r);
        }

        /// <summary>Which of the eight 45-degree sectors a bearing is in: 0 ahead, 2 right, 4 behind, 6 left.</summary>
        public static int Sector(float bearing)
        {
            var s = (int)Math.Round(bearing / SectorDegrees, MidpointRounding.AwayFromZero);
            return ((s % Sectors) + Sectors) % Sectors;
        }

        /// <summary>"behind-left" and so on, for the log.</summary>
        public static string SectorWord(int sector) => sector switch
        {
            0 => "ahead",
            1 => "ahead-right",
            2 => "right",
            3 => "behind-right",
            4 => "behind",
            5 => "behind-left",
            6 => "left",
            _ => "ahead-left",
        };
    }
}
