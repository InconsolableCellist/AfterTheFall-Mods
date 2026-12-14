namespace CustomAvatars
{
    /// <summary>
    /// How the first-person avatar's hips follow the head over the floor. Pure (no Unity), so
    /// src/MathTest runs it.
    ///
    /// A lean moves the head and not the hips, so the hips have a dead zone. Up to 0.9.3 walking
    /// with the stick counted as a lean too: going backward left the hips in front of the head,
    /// and they stayed at the edge of the zone after stopping, with the torso over the ammo
    /// pouches until the player walked forward. Now the play space's own movement carries the
    /// hips along, and walking brings them back under the head.
    /// </summary>
    public static class HipsFollow
    {
        public const float FollowRate = 3f;      // 1/s
        public const float WalkSpeed = 0.5f;     // m/s of the play space, from which the hips go back under the head
        public const float Teleport = 1.5f;      // m in one frame

        /// <summary>Moves a point with the play space: its step over the floor and its turn, both since the last frame.</summary>
        public static Vector3 Carry(Vector3 point, Vector3 oldBase, Vector3 newBase, float turn)
        {
            var moved = newBase + Quaternion.AngleAxis(turn, Vector3.up) * (point - oldBase);
            return new Vector3(moved.x, point.y, moved.z);
        }

        /// <summary>One frame. <paramref name="desired"/> is the place under the head, <paramref name="zone"/> the dead zone's radius.</summary>
        public static Vector3 Step(Vector3 hips, Vector3 desired, float zone, bool walking, float dt)
        {
            var share = 1f - Mathf.Exp(-FollowRate * dt);
            if (walking) hips = Vector3.Lerp(hips, desired, share);
            var lag = hips - desired;
            if (lag.magnitude <= zone) return hips;
            // Outside the zone they are pulled to its edge, and never lag more than twice the zone.
            hips = Vector3.Lerp(hips, desired + lag.normalized * zone, share);
            lag = hips - desired;
            return lag.magnitude > 2f * zone ? desired + lag.normalized * 2f * zone : hips;
        }
    }
}
