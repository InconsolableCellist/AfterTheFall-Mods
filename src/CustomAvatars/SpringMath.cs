using System;

namespace AtfGloveMath
{
    /// <summary>
    /// The pure part of one spring bone step (<see cref="CustomAvatars.SpringBones"/>), with no
    /// Unity type, so src/GloveTest can run it: the Verlet move of a bone's tip under inertia,
    /// the pull back toward the animated direction and gravity, then the bone kept rigid and,
    /// for an Angle limit, kept inside its cone. The forces are the Dungeons of Eternity mod's
    /// (src/CustomAvatars/Avatars/SpringBones.cs): accelerations in metres per second times dt,
    /// scaled with the avatar's size.
    /// </summary>
    public static class SpringMath
    {
        public struct Tuning
        {
            public float StiffnessScale, GravityScale, DragBase, DragFromSpring;
            public static Tuning Default => new Tuning { StiffnessScale = 2.0f, GravityScale = 0.6f, DragBase = 0.55f, DragFromSpring = 0.35f };
        }

        /// <summary>The time step used: a hitch with an unclamped dt sends a Verlet chain away.</summary>
        public static float ClampDt(float dt) => Math.Max(0.001f, Math.Min(0.05f, dt));

        /// <summary>
        /// The next tip of a bone at <paramref name="origin"/> of length <paramref name="length"/>
        /// whose animated direction is <paramref name="restDir"/> (unit). <paramref name="maxAngle"/>
        /// below 0 means no cone.
        /// </summary>
        public static V3 Step(V3 origin, V3 restDir, float length, V3 current, V3 previous, float dt,
                              float stiffness01, float spring01, float gravity01, float immobile01, float forceScale,
                              float maxAngle, Tuning t)
        {
            dt = ClampDt(dt);
            var stiffness = restDir * (stiffness01 * t.StiffnessScale * dt * forceScale);
            var gravity = new V3(0f, -1f, 0f) * (gravity01 * t.GravityScale * dt * forceScale);
            var drag = Math.Max(0.05f, Math.Min(0.95f, t.DragBase - spring01 * t.DragFromSpring + immobile01 * 0.3f));
            var inertia = (current - previous) * (1f - drag);
            var next = current + inertia + stiffness + gravity;
            var dir = (next - origin).Normalized;
            if (dir.Length < 0.5f) dir = restDir;
            if (maxAngle >= 0f)
            {
                var angle = V3.Angle(restDir, dir);
                if (angle > maxAngle)
                {
                    // Turn the rest direction toward dir by the cone's angle, in their plane.
                    var axis = V3.Cross(restDir, dir).Normalized;
                    if (axis.Length < 0.5f) dir = restDir;
                    else
                    {
                        var a = maxAngle * Math.PI / 180.0;
                        var perp = V3.Cross(axis, restDir);
                        dir = (restDir * (float)Math.Cos(a) + perp * (float)Math.Sin(a)).Normalized;
                    }
                }
            }
            return origin + dir * length;
        }
    }
}
