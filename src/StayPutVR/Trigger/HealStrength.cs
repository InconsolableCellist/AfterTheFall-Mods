using System;

namespace StayPutVR.Trigger
{
    /// <summary>
    /// How strong the vibration for a syringe heal is, as a magnitude from 0 to 1 for the StayPutVR
    /// app's float <c>SPVR_Vibrate</c> parameter (app 1.5.6 and up), which vibrates at that fraction
    /// of its own vibrate max.
    ///
    /// The measure is the share of your max health the syringe gave back, with the same square-root
    /// curve as <see cref="Severity"/> so a small top-up is not lost, and a floor so it is always
    /// felt. A syringe that heals half your bar sends 0.71, a tenth sends 0.32, anything under about
    /// 6 % sends the floor. No UnityEngine dependency, so the tests compile it.
    /// </summary>
    public static class HealStrength
    {
        /// <summary>The lightest vibration sent for a heal.</summary>
        public const float Floor = 0.25f;
        public const float Curve = 0.5f;

        /// <param name="healed">Health the heal gave back.</param>
        /// <param name="maxHealth">Max health. Zero or less reads as "unknown" and sends the floor.</param>
        public static float Compute(float healed, float maxHealth)
        {
            if (!(maxHealth > 0.0001f) || !(healed > 0f)) return Floor;
            var share = healed / maxHealth;
            if (share > 1f) share = 1f;
            var magnitude = (float)Math.Pow(share, Curve);
            if (magnitude < Floor) magnitude = Floor;
            if (magnitude > 1f) magnitude = 1f;
            return magnitude;
        }
    }
}
