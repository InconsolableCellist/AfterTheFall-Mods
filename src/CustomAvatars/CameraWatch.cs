using System;
using System.Collections.Generic;
using System.Text;
using AtfAvatarProbe;
using Il2CppVertigo.Snowbreed.Client;
using UnityEngine;
using UnityEngine.Rendering;

namespace CustomAvatars
{
    /// <summary>
    /// The cameras, reduced from AtfAvatarProbe's CameraWatch. It finds the main camera, the
    /// mirror cameras and the mirrors, logs each culling mask once per distinct value, and with
    /// <c>render_callback = on</c> notes in <c>RenderPipelineManager.beginCameraRendering</c>
    /// when a mirror camera renders. That last fact is the mirror evidence the local-body
    /// decision in <see cref="Bodies"/> relies on.
    /// </summary>
    public static class CameraWatch
    {
        private const int MaxChangeLines = 40;

        private sealed class Record
        {
            public string Name;
            public bool IsMirror;
            public int Last = int.MinValue;
            public int Changes;
            public bool Rendered;
        }

        public static Camera Main { get; private set; }
        private static int _mainId;
        private static readonly List<Camera> MirrorCameras = new List<Camera>();
        private static readonly Dictionary<int, Record> Records = new Dictionary<int, Record>();
        private static readonly Dictionary<int, int> MirrorMasks = new Dictionary<int, int>();
        private static float _nextRefresh;

        public static float LastMirrorRender = -1000f;
        private static int _mirrorMask;

        /// <summary>The main camera's mask with the most layers seen this session (its normal one; the void intro narrows it).</summary>
        public static int WidestMainMask { get; private set; }

        /// <summary>Every layer a mirror camera or a MirrorBehaviour has drawn this session.</summary>
        public static int MirrorMask => _mirrorMask;

        public static bool MirrorRenderedRecently => Clock.Now - LastMirrorRender < 1.5f;

        public static string CallbackState { get; private set; } = "not subscribed";
        public static bool CallbackActive { get; private set; }
        private static Il2CppSystem.Action<ScriptableRenderContext, Camera> _callback;
        private static long _calls;

        public static void OnScene() { _nextRefresh = 0f; Scans.Trigger("mirrors", "a scene was initialised"); }

        /// <summary>Every two seconds: find the main camera, the mirror cameras and the mirrors.</summary>
        public static void Refresh(float now)
        {
            if (now < _nextRefresh && (Main == null || Interop.Alive(Main))) return;
            _nextRefresh = now + 2f + 0.17f;   // off the beat of the 1 s scans

            var main = Camera.main;
            if (Interop.Alive(main))
            {
                var id = main.GetInstanceID();
                if (id != _mainId)
                {
                    _mainId = id;
                    ModLog.Line($"- {ModLog.Stamp} main camera is `{Interop.ScenePath(main.transform)}`");
                    Scans.Trigger("mirrors", "the main camera changed");
                }
                Main = main;
            }
            else Main = null;

            if (Interop.Alive(Main)) Observe(Main, "Update");
            for (var i = 0; i < MirrorCameras.Count; i++) if (Interop.Alive(MirrorCameras[i])) Observe(MirrorCameras[i], "Update");
            // The two scene-wide searches for the mirror cameras and the mirrors: only after a scene
            // was initialised or the main camera changed, with back-off while there is no mirror,
            // giving up after about a minute (a mission has none). 0.8.2 ran them every 2 s.
            // The mirrors matter only for finding your body when the game does not name it, and only with your avatar on.
            if (!Settings.Current.Enabled || !Scans.Due("mirrors", out var why)) return;
            var t0 = Scans.Start();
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
                var mask = m.layerMask.value;
                _mirrorMask |= mask;
                if (MirrorMasks.TryGetValue(id, out var known) && known == mask) continue;
                MirrorMasks[id] = mask;
                ModLog.Line($"- {ModLog.Stamp} MirrorBehaviour `{Interop.ScenePath(m.transform)}`: layerMask {MaskText(mask)}");
            }
            Scans.Done("mirrors", why, t0, (cams?.Length ?? 0) + (mirrors?.Length ?? 0), MirrorCameras.Count > 0, MirrorCameras.Count > 0 ? $"{MirrorCameras.Count} mirror cameras" : "no mirror camera");
        }

        private static Record Get(Camera cam, int id)
        {
            if (Records.TryGetValue(id, out var rec)) return rec;
            var name = Interop.Name(cam);
            rec = new Record { Name = name, IsMirror = name.StartsWith("XRMirrorCamera", StringComparison.Ordinal) };
            Records[id] = rec;
            return rec;
        }

        private static void Observe(Camera cam, string phase)
        {
            var id = cam.GetInstanceID();
            var rec = Get(cam, id);
            var mask = cam.cullingMask;
            if (rec.IsMirror) _mirrorMask |= mask;
            if (id == _mainId && CountBits(mask) > CountBits(WidestMainMask)) WidestMainMask = mask;
            if (mask == rec.Last) return;
            rec.Last = mask;
            rec.Changes++;
            if (rec.Changes <= MaxChangeLines)
                ModLog.Line($"- {ModLog.Stamp} camera `{rec.Name}` cullingMask ({phase}): {MaskText(mask)}");
        }

        private static int CountBits(int v)
        {
            var n = 0;
            for (var i = 0; i < 32; i++) if ((v & (1 << i)) != 0) n++;
            return n;
        }

        /// <summary>"0x08000E01 = layers 0 9 10 11 27; avatar layer 27 IN".</summary>
        public static string MaskText(int mask)
        {
            var sb = new StringBuilder();
            sb.Append($"0x{mask:X8} = layers");
            var any = false;
            for (var i = 0; i < 32; i++)
                if ((mask & (1 << i)) != 0) { sb.Append(' ').Append(i); any = true; }
            if (!any) sb.Append(" none");
            var layer = Bodies.LocalAvatarLayer;
            if (layer >= 0) sb.Append($"; avatar layer {layer} {((mask & (1 << layer)) != 0 ? "IN" : "OUT")}");
            return sb.ToString();
        }

        public static string MirrorState()
        {
            var since = Clock.Now - LastMirrorRender;
            return $"a mirror camera rendered {(LastMirrorRender < 0f ? "never" : since < 1.5f ? "within the last second" : $"{since:0} s ago")}" +
                   $"{(CallbackActive ? "" : " (render callback off, so not measured)")}";
        }

        public static void Subscribe()
        {
            if (CallbackActive) return;
            try
            {
                ModLog.Line($"- {ModLog.Stamp} subscribing to RenderPipelineManager.beginCameraRendering. If the game crashes right after this line, set render_callback = off.");
                ModLog.FlushNow();
                _callback = (Action<ScriptableRenderContext, Camera>)OnBeginCamera;
                RenderPipelineManager.add_beginCameraRendering(_callback);
                CallbackActive = true;
                CallbackState = $"subscribed at {DateTime.Now:HH:mm:ss}, no call yet";
            }
            catch (Exception e)
            {
                CallbackState = $"subscribing failed: {e.GetType().Name}: {e.Message}";
                ModLog.Fail("subscribing to RenderPipelineManager.beginCameraRendering", e);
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
                ModLog.Line($"- {ModLog.Stamp} unsubscribed from RenderPipelineManager.beginCameraRendering");
            }
            catch (Exception e) { ModLog.Fail("unsubscribing from RenderPipelineManager.beginCameraRendering", e); }
        }

        private static void OnBeginCamera(ScriptableRenderContext context, Camera cam)
        {
            try
            {
                if (!CallbackActive || !Interop.Alive(cam)) return;
                if (_calls++ == 0) CallbackState = $"working, first call at {DateTime.Now:HH:mm:ss}";
                var id = cam.GetInstanceID();
                var rec = Get(cam, id);
                if (!rec.Rendered)
                {
                    rec.Rendered = true;
                    ModLog.Line($"- {ModLog.Stamp} camera `{rec.Name}` renders for the first time, cullingMask {MaskText(cam.cullingMask)}");
                }
                if (rec.IsMirror)
                {
                    LastMirrorRender = Clock.Now;
                    Observe(cam, "render");
                }
                else if (id == _mainId) Observe(cam, "render");
            }
            catch (Exception e) { ModLog.Fail("beginCameraRendering callback", e); }
        }

        public static string Describe()
        {
            var sb = new StringBuilder();
            foreach (var pair in Records)
            {
                var r = pair.Value;
                if (!r.IsMirror && pair.Key != _mainId) continue;
                sb.AppendLine($"- `{r.Name}`{(r.IsMirror ? " (mirror)" : " (main)")}: rendered={(r.Rendered ? "yes" : CallbackActive ? "not seen" : "unknown")}, " +
                              $"last mask {(r.Last == int.MinValue ? "none" : MaskText(r.Last))}, {r.Changes} changes");
            }
            foreach (var pair in MirrorMasks) sb.AppendLine($"- MirrorBehaviour layerMask {MaskText(pair.Value)}");
            return sb.Length == 0 ? "- (none yet)\n" : sb.ToString();
        }
    }
}
