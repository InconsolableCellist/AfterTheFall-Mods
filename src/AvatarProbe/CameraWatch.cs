using System;
using System.Collections.Generic;
using System.Text;
using Il2CppVertigo.Snowbreed.Client;
using UnityEngine;
using UnityEngine.Rendering;

namespace AtfAvatarProbe
{
    /// <summary>
    /// Watches culling masks. The main camera and the mirror cameras are sampled in Update and
    /// LateUpdate. When <c>render_callback</c> is on, every camera is also sampled in
    /// <c>RenderPipelineManager.beginCameraRendering</c>, which is the mask the camera really
    /// renders with. Each change is logged with a timestamp.
    /// </summary>
    public static class CameraWatch
    {
        private const int MaxChangeLines = 60;
        private const int MaxHistory = 16;
        private static readonly string[] Phases = { "Update", "LateUpdate", "render" };

        private sealed class Record
        {
            public string Name;
            public bool IsMirror;
            public readonly int[] Last = { int.MinValue, int.MinValue, int.MinValue };
            public int Changes;
            public bool Enabled;
            public bool EnabledKnown;
            public bool Rendered;
            public readonly List<string> History = new List<string>();
            public int Union;
        }

        private sealed class MirrorRecord
        {
            public MirrorBehaviour Mirror;
            public int Mask = int.MinValue;
            public bool Enabled;
            public bool Known;
        }

        public static Camera Main { get; private set; }
        private static int _mainId;
        private static readonly List<Camera> MirrorCameras = new List<Camera>();
        private static readonly Dictionary<int, Record> Records = new Dictionary<int, Record>();
        private static readonly Dictionary<int, MirrorRecord> Mirrors = new Dictionary<int, MirrorRecord>();
        private static float _nextRefresh;

        public static float LastMirrorRender = -1000f;
        private static int _mirrorMask;

        /// <summary>The main camera's mask with the most layers seen this session (its normal one; the void intro narrows it).</summary>
        public static int WidestMainMask { get; private set; }

        /// <summary>Every layer a mirror camera or a MirrorBehaviour has drawn this session.</summary>
        public static int MirrorMask => _mirrorMask;

        public static bool MirrorRenderedRecently => Time.realtimeSinceStartup - LastMirrorRender < 1.5f;

        /// <summary>
        /// The layers any game camera has drawn, leaving out cameras whose mask is every layer
        /// (the hub's arcade cameras: they look at their own small stage).
        /// </summary>
        public static int UnionOfMasks()
        {
            var union = _mirrorMask | WidestMainMask;
            foreach (var pair in Records) union |= pair.Value.Union;
            return union;
        }

        private static int CountBits(int v)
        {
            var n = 0;
            for (var i = 0; i < 32; i++) if ((v & (1 << i)) != 0) n++;
            return n;
        }
        public static string CallbackState { get; private set; } = "not subscribed";
        public static bool CallbackActive { get; private set; }
        private static Il2CppSystem.Action<ScriptableRenderContext, Camera> _callback;
        private static int _placedFrame = -1;
        private static int _lagFrame = -1;

        public static void OnScene()
        {
            _nextRefresh = 0f;
        }

        /// <summary>Every two seconds: find the main camera, the mirror cameras and the mirrors.</summary>
        public static void Refresh(float now)
        {
            // Early only when the main camera we had was destroyed.
            if (now < _nextRefresh && (Main == null || Interop.Alive(Main))) return;
            _nextRefresh = now + 2f;

            var main = Camera.main;
            if (Interop.Alive(main))
            {
                var id = main.GetInstanceID();
                if (id != _mainId)
                {
                    _mainId = id;
                    ProbeLog.Line($"- {ProbeLog.Stamp} main camera is `{Interop.ScenePath(main.transform)}`");
                }
                Main = main;
            }
            else Main = null;

            MirrorCameras.Clear();
            var cams = Resources.FindObjectsOfTypeAll<Camera>();
            for (var i = 0; cams != null && i < cams.Length; i++)
            {
                var c = cams[i];
                if (!Interop.Alive(c)) continue;
                var scene = c.gameObject.scene;
                if (!scene.IsValid() || string.IsNullOrEmpty(scene.name)) continue;
                if (c.name.StartsWith("XRMirrorCamera", StringComparison.Ordinal)) MirrorCameras.Add(c);
            }

            var mirrors = Resources.FindObjectsOfTypeAll<MirrorBehaviour>();
            for (var i = 0; mirrors != null && i < mirrors.Length; i++)
            {
                var m = mirrors[i];
                if (!Interop.Alive(m)) continue;
                var scene = m.gameObject.scene;
                if (!scene.IsValid() || string.IsNullOrEmpty(scene.name)) continue;
                var id = m.GetInstanceID();
                if (!Mirrors.TryGetValue(id, out var rec)) Mirrors[id] = rec = new MirrorRecord { Mirror = m };
                var mask = m.layerMask.value;
                _mirrorMask |= mask;
                var enabled = m.isActiveAndEnabled;
                if (rec.Known && mask == rec.Mask && enabled == rec.Enabled) continue;
                ProbeLog.Line($"- {ProbeLog.Stamp} MirrorBehaviour `{Interop.ScenePath(m.transform)}`: active and enabled={enabled}, layerMask {MaskText(m.layerMask.value)}" +
                              $"{(rec.Known ? $" (was enabled={rec.Enabled}, layerMask 0x{rec.Mask:X8})" : "")}");
                rec.Known = true;
                rec.Mask = mask;
                rec.Enabled = enabled;
            }
        }

        /// <summary>Update and LateUpdate: the main camera and every mirror camera.</summary>
        public static void Sample(int phase)
        {
            if (Interop.Alive(Main)) Observe(Main, phase);
            for (var i = 0; i < MirrorCameras.Count; i++)
                if (Interop.Alive(MirrorCameras[i])) Observe(MirrorCameras[i], phase);
        }

        private static Record Get(Camera cam, int id)
        {
            if (Records.TryGetValue(id, out var rec)) return rec;
            var name = Interop.Name(cam);
            rec = new Record { Name = name, IsMirror = name.StartsWith("XRMirrorCamera", StringComparison.Ordinal) };
            Records[id] = rec;
            return rec;
        }

        private static void Observe(Camera cam, int phase)
        {
            var id = cam.GetInstanceID();
            var rec = Get(cam, id);

            if (phase == 0)
            {
                var enabled = cam.isActiveAndEnabled;
                if (!rec.EnabledKnown || enabled != rec.Enabled)
                {
                    if (rec.EnabledKnown || rec.IsMirror)
                        ProbeLog.Line($"- {ProbeLog.Stamp} camera `{rec.Name}` {(enabled ? "enabled" : "disabled")} (active and enabled={enabled})");
                    rec.Enabled = enabled;
                    rec.EnabledKnown = true;
                }
            }

            var mask = cam.cullingMask;
            if (mask != -1) rec.Union |= mask;
            if (rec.IsMirror) _mirrorMask |= mask;
            if (id == _mainId && CountBits(mask) > CountBits(WidestMainMask)) WidestMainMask = mask;
            if (mask == rec.Last[phase]) return;
            var previous = rec.Last[phase];
            rec.Last[phase] = mask;
            rec.Changes++;
            var text = MaskText(mask);
            if (rec.Changes <= MaxChangeLines)
                ProbeLog.Line($"- {ProbeLog.Stamp} camera `{rec.Name}` cullingMask in {Phases[phase]}: {text}" +
                              $"{(previous == int.MinValue ? "" : $" (was 0x{previous:X8})")}");
            else if (rec.Changes == MaxChangeLines + 1)
                ProbeLog.Line($"- {ProbeLog.Stamp} camera `{rec.Name}`: more than {MaxChangeLines} mask changes, later ones are only counted");

            var entry = $"0x{mask:X8} in {Phases[phase]}";
            var known = false;
            for (var i = 0; i < rec.History.Count; i++) if (rec.History[i].StartsWith(entry, StringComparison.Ordinal)) { known = true; break; }
            if (!known && rec.History.Count < MaxHistory) rec.History.Add($"{entry}, first at {DateTime.Now:HH:mm:ss}: {text}");
        }

        /// <summary>"0x00C44000 = layers 14 18 22 23; body layer 29 OUT; figure layer 29 OUT".</summary>
        public static string MaskText(int mask)
        {
            var sb = new StringBuilder();
            sb.Append($"0x{mask:X8} = layers");
            var any = false;
            for (var i = 0; i < 32; i++)
                if ((mask & (1 << i)) != 0) { sb.Append(' ').Append(i); any = true; }
            if (!any) sb.Append(" none");
            var body = Bodies.ReferenceLayer;
            if (body >= 0) sb.Append($"; body layer {body} {((mask & (1 << body)) != 0 ? "IN" : "OUT")}");
            var fig = Bodies.LocalFigure?.Layer ?? -1;
            if (fig < 0)
                for (var i = 0; i < Bodies.List.Count && fig < 0; i++) fig = Bodies.List[i].Figure?.Layer ?? -1;
            if (fig >= 0) sb.Append($"; figure layer {fig} {((mask & (1 << fig)) != 0 ? "IN" : "OUT")}");
            return sb.ToString();
        }

        public static string MirrorState()
        {
            var since = Time.realtimeSinceStartup - LastMirrorRender;
            var cams = new StringBuilder();
            for (var i = 0; i < MirrorCameras.Count; i++)
            {
                var c = MirrorCameras[i];
                if (!Interop.Alive(c)) continue;
                if (cams.Length > 0) cams.Append(", ");
                cams.Append($"{c.name} enabled={c.isActiveAndEnabled}");
            }
            return $"mirror cameras: {(cams.Length == 0 ? "none found" : cams.ToString())}; " +
                   $"a mirror camera rendered {(LastMirrorRender < 0f ? "never" : since < 1.5f ? "within the last second" : $"{since:0} s ago")}" +
                   $"{(CallbackActive ? "" : " (render callback off, so not measured)")}";
        }

        public static void Subscribe()
        {
            if (CallbackActive) return;
            try
            {
                ProbeLog.Line($"- {ProbeLog.Stamp} subscribing to RenderPipelineManager.beginCameraRendering. If the game crashes right after this line, set render_callback = off.");
                ProbeLog.FlushNow();
                _callback = (Action<ScriptableRenderContext, Camera>)OnBeginCamera;
                RenderPipelineManager.add_beginCameraRendering(_callback);
                CallbackActive = true;
                CallbackState = $"subscribed at {DateTime.Now:HH:mm:ss}, no call yet";
                ProbeLog.Line($"- {ProbeLog.Stamp} subscribed to RenderPipelineManager.beginCameraRendering");
            }
            catch (Exception e)
            {
                CallbackState = $"subscribing failed: {e.GetType().Name}: {e.Message}";
                ProbeLog.Fail("subscribing to RenderPipelineManager.beginCameraRendering", e);
            }
        }

        public static void Unsubscribe()
        {
            if (!CallbackActive) return;
            CallbackActive = false;
            try
            {
                RenderPipelineManager.remove_beginCameraRendering(_callback);
                CallbackState = $"unsubscribed at {DateTime.Now:HH:mm:ss}";
                ProbeLog.Line($"- {ProbeLog.Stamp} unsubscribed from RenderPipelineManager.beginCameraRendering");
            }
            catch (Exception e) { ProbeLog.Fail("unsubscribing from RenderPipelineManager.beginCameraRendering", e); }
        }

        private static long _calls;

        private static void OnBeginCamera(ScriptableRenderContext context, Camera cam)
        {
            try
            {
                if (!CallbackActive || !Interop.Alive(cam)) return;
                var id = cam.GetInstanceID();
                if (id == ShaderAudit.CameraId) return;   // the mod's own audit camera
                if (_calls++ == 0)
                {
                    CallbackState = $"working, first call at {DateTime.Now:HH:mm:ss}";
                    ProbeLog.Line($"- {ProbeLog.Stamp} beginCameraRendering called for the first time (camera `{Interop.Name(cam)}`)");
                }

                var rec = Get(cam, id);
                if (!rec.Rendered)
                {
                    rec.Rendered = true;
                    ProbeLog.Line($"- {ProbeLog.Stamp} camera `{rec.Name}` renders for the first time: stereoTargetEye {cam.stereoTargetEye}, depth {cam.depth}, " +
                                  $"target {(Interop.Alive(cam.targetTexture) ? cam.targetTexture.name : "screen")}, cullingMask {MaskText(cam.cullingMask)}");
                }
                Observe(cam, 2);
                if (rec.IsMirror) LastMirrorRender = Time.realtimeSinceStartup;

                var frame = Time.frameCount;
                if (Settings.Current.PlaceAtRender && frame != _placedFrame)
                {
                    _placedFrame = frame;
                    Bodies.PlaceFigures();
                }
                if (id == _mainId && frame != _lagFrame)
                {
                    _lagFrame = frame;
                    Lag.Sample(cam, true);
                }
            }
            catch (Exception e) { ProbeLog.Fail("beginCameraRendering callback", e); }
        }

        public static string Describe()
        {
            var sb = new StringBuilder();
            foreach (var pair in Records)
            {
                var r = pair.Value;
                if (r.History.Count == 0) continue;
                sb.AppendLine($"- `{r.Name}`{(r.IsMirror ? " (mirror)" : "")}, rendered={(r.Rendered ? "yes" : CallbackActive ? "not seen" : "unknown")}, {r.Changes} mask changes:");
                for (var i = 0; i < r.History.Count; i++) sb.AppendLine($"  - {r.History[i]}");
            }
            foreach (var pair in Mirrors)
                sb.AppendLine($"- MirrorBehaviour: enabled={pair.Value.Enabled}, layerMask {MaskText(pair.Value.Mask)}");
            return sb.Length == 0 ? "- (none yet)\n" : sb.ToString();
        }
    }

    /// <summary>
    /// How far behind the camera the body's pose is. For the local figure, each frame: the head
    /// bone as placed, expressed in this frame's camera space and in the previous frame's.
    /// Whichever stays steadier while the head moves is the frame the pose belongs to.
    /// At render time it also re-reads the head bone to see whether the game moved it after
    /// LateUpdate.
    /// </summary>
    public static class Lag
    {
        private static Vector3 _prevPos;
        private static Quaternion _prevRot;
        private static bool _hasPrev;
        private static int _n;
        private static Vector3 _sumNow, _sumPrev;
        private static float _sumSqNow, _sumSqPrev, _sumDist, _maxDist, _sumSpeed, _maxDrift, _sumDrift;
        private static float _windowStart = -1f;
        private static int _lines;
        private static bool _atRender;

        public static string LastLine { get; private set; } = "no measurement yet (the local figure has not been shown)";

        public static void Sample(Camera cam, bool atRender)
        {
            var f = Bodies.LocalFigure;
            if (f == null || !f.Shown || f.HeadBone < 0 || f.LastHeadFrame != Time.frameCount) { _hasPrev = false; return; }

            var ct = cam.transform;
            var camPos = ct.position;
            var camRot = ct.rotation;
            var head = f.LastHead;
            var now = Time.realtimeSinceStartup;
            if (_windowStart < 0f) _windowStart = now;
            _atRender = atRender;

            var local = Quaternion.Inverse(camRot) * (head - camPos);
            var dist = local.magnitude;
            if (_hasPrev)
            {
                var prevLocal = Quaternion.Inverse(_prevRot) * (head - _prevPos);
                _n++;
                _sumNow += local; _sumSqNow += local.sqrMagnitude;
                _sumPrev += prevLocal; _sumSqPrev += prevLocal.sqrMagnitude;
                _sumDist += dist;
                if (dist > _maxDist) _maxDist = dist;
                var dt = Time.unscaledDeltaTime;
                if (dt > 1e-4f) _sumSpeed += (camPos - _prevPos).magnitude / dt;
                if (atRender)
                {
                    f.Owner.Body.GetBonePosition(f.HeadBone, out var renderHead, out _);
                    var drift = (renderHead - head).magnitude;
                    _sumDrift += drift;
                    if (drift > _maxDrift) _maxDrift = drift;
                }
            }
            _prevPos = camPos;
            _prevRot = camRot;
            _hasPrev = true;

            if (now - _windowStart < 1f) return;
            if (_n > 0)
            {
                var spreadNow = Spread(_sumNow, _sumSqNow, _n);
                var spreadPrev = Spread(_sumPrev, _sumSqPrev, _n);
                LastLine = $"{ProbeLog.Stamp} lag, local figure #{f.Number}, {_n} frames measured at {(_atRender ? "render" : "LateUpdate")}: " +
                           $"head bone {_sumDist / _n:0.000} m from the camera (max {_maxDist:0.000}); " +
                           $"spread of the head in camera space {spreadNow * 1000f:0.0} mm against this frame's camera, {spreadPrev * 1000f:0.0} mm against the previous frame's; " +
                           $"camera speed {_sumSpeed / _n:0.00} m/s" +
                           (_atRender ? $"; head bone moved between LateUpdate and rendering by {_sumDrift / _n * 1000f:0.0} mm on average, {_maxDrift * 1000f:0.0} mm at most" : "");
                if (_lines++ < 600) ProbeLog.Line("- " + LastLine);
            }
            _windowStart = now;
            _n = 0;
            _sumNow = _sumPrev = Vector3.zero;
            _sumSqNow = _sumSqPrev = _sumDist = _maxDist = _sumSpeed = _maxDrift = _sumDrift = 0f;
        }

        private static float Spread(Vector3 sum, float sumSq, int n)
        {
            var mean = sum / n;
            var variance = sumSq / n - mean.sqrMagnitude;
            return variance > 0f ? Mathf.Sqrt(variance) : 0f;
        }
    }
}
