using System;
using System.Collections.Generic;
using System.Globalization;

namespace CustomAvatars.Face
{
    /// <summary>
    /// The face tracking keys of settings.txt. <see cref="ModSettings"/> holds one of these in
    /// its <c>Face</c> field, and <see cref="Settings"/> hands every key it does not know to
    /// <see cref="TryParse"/>. The defaults and the ports are the Dungeons of Eternity mod's
    /// (FaceOscListenPort 9000, FaceOscSendPort 9001, FaceSmoothing, FaceShapeScale,
    /// FaceEyePitchDegrees, FaceEyeYawDegrees, FaceEyeLidOpenPoint, FaceStaleSeconds,
    /// FaceForceRelevant).
    /// </summary>
    public sealed class FaceSettings
    {
        public bool On = true;
        public int Port = 9000;
        public int VrcftPort = 9001;
        public bool ForceRelevant = true;
        public float Smoothing = 0.5f;
        public float Scale = 1f;
        public float EyePitch = 50f;
        public float EyeYaw = 60f;
        public float EyelidOpen = 0.75f;
        public float StaleSeconds = 3f;

        public string Describe() =>
            $"face={(On ? "on" : "off")}, face_port={Port}, face_vrcft_port={VrcftPort}, face_force_relevant={(ForceRelevant ? "on" : "off")}, " +
            $"face_smoothing={F(Smoothing)}, face_scale={F(Scale)}, face_eye_pitch={F(EyePitch)}, face_eye_yaw={F(EyeYaw)}, " +
            $"face_eyelid_open={F(EyelidOpen)}, face_stale_seconds={F(StaleSeconds)}";

        private static string F(float f) => f.ToString("0.###", CultureInfo.InvariantCulture);

        /// <summary>The face blocks of the default settings.txt, appended to its end.</summary>
        /// <summary>The `face` key, for the player section at the top of settings.txt.</summary>
        public const string PlayerText =
@"
# Face tracking from VRCFaceTracking on this PC (on or off). Your avatar's face follows it, and
# other players who have the mod and your avatar file see it too.
face = on
";

        /// <summary>The other face keys, for the advanced section.</summary>
        public const string AdvancedText =
@"
# The port the mod listens on, 127.0.0.1 only. Set VRCFaceTracking's OSCOutPort to the same
# number (9000 is its default and VRChat's). If VRChat or another mod holds the port, face
# tracking stays off and the log says so.
face_port = 9000

# VRCFaceTracking's OSCInPort. The mod sends one message there, on 127.0.0.1, asking it to send
# every face parameter. The mod also reads the OSCInPort from VRCFaceTracking's own
# LocalSettings.json and sends there too, so this normally needs no change.
face_vrcft_port = 9001

# Ask VRCFaceTracking to send every face parameter instead of only those a VRChat avatar
# declared (on or off). Off leaves only the eye values VRCFaceTracking always sends.
face_force_relevant = on

# How quickly the face follows the tracking, 0.1 to 10. Lower is smoother and slower.
face_smoothing = 0.5

# Strength of every face shape, 0 to 2 (1 = as tracked).
face_scale = 1

# How far the eye bones turn at full gaze, in degrees: up and down, then left and right.
face_eye_pitch = 50

face_eye_yaw = 60

# The eyelid value VRCFaceTracking sends for a fully open eye, 0.05 to 1. Values above it widen
# the eye.
face_eyelid_open = 0.75

# After this many seconds without face data the face eases back to rest.
face_stale_seconds = 3
";

        public const string DefaultText = PlayerText + AdvancedText;

        /// <summary>Parses one face key. Returns false when <paramref name="key"/> is not a face key.</summary>
        public static bool TryParse(FaceSettings s, string key, string value, List<string> problems)
        {
            switch (key)
            {
                case "face": s.On = Bool(value, true, key, problems); return true;
                case "face_force_relevant": s.ForceRelevant = Bool(value, true, key, problems); return true;
                case "face_port": s.Port = PortNumber(value, s.Port, key, problems); return true;
                case "face_vrcft_port": s.VrcftPort = PortNumber(value, s.VrcftPort, key, problems); return true;
                case "face_smoothing": s.Smoothing = Float(value, s.Smoothing, 0.1f, 10f, key, problems); return true;
                case "face_scale": s.Scale = Float(value, s.Scale, 0f, 2f, key, problems); return true;
                case "face_eye_pitch": s.EyePitch = Float(value, s.EyePitch, 0f, 90f, key, problems); return true;
                case "face_eye_yaw": s.EyeYaw = Float(value, s.EyeYaw, 0f, 90f, key, problems); return true;
                case "face_eyelid_open": s.EyelidOpen = Float(value, s.EyelidOpen, 0.05f, 1f, key, problems); return true;
                case "face_stale_seconds": s.StaleSeconds = Float(value, s.StaleSeconds, 0.2f, 60f, key, problems); return true;
                default: return false;
            }
        }

        private static bool Bool(string value, bool fallback, string key, List<string> problems)
        {
            var v = value.ToLowerInvariant();
            if (v == "on" || v == "true" || v == "yes" || v == "1") return true;
            if (v == "off" || v == "false" || v == "no" || v == "0") return false;
            problems.Add($"{key} `{value}` is not on or off; using {(fallback ? "on" : "off")}");
            return fallback;
        }

        private static float Float(string value, float fallback, float min, float max, string key, List<string> problems)
        {
            if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && f >= min && f <= max) return f;
            problems.Add($"{key} `{value}` is not a number from {min} to {max}; using {fallback}");
            return fallback;
        }

        private static int PortNumber(string value, int fallback, string key, List<string> problems)
        {
            if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) && p >= 1 && p <= 65535) return p;
            problems.Add($"{key} `{value}` is not a port number from 1 to 65535; using {fallback}");
            return fallback;
        }
    }
}
