using System;
using System.Text;
using Il2CppTMPro;
using UnityEngine;

namespace Stats
{
    /// <summary>
    /// The panel: one world-space text object on the forearm, on the layer of the game's hands
    /// (14, PlayerPawn), which the head camera draws and the mirror cameras do not.
    ///
    /// It is the game's own TextMeshPro (3D, a MeshRenderer, no canvas) with a font asset the game
    /// has loaded and that asset's own material, so the shader is the one the game's UI already
    /// draws in the headset. Rich text does the rest: <c>&lt;mspace&gt;</c> lines up the columns,
    /// <c>&lt;color&gt;</c> marks you and the leaders, <c>&lt;mark&gt;</c> draws the dark backing
    /// with the same material. If TextMeshPro cannot be made, Unity's TextMesh with a loaded Font
    /// is the fallback (no monospace or backing).
    ///
    /// Cost: the pose is a few vector operations a frame. The text is rebuilt only when the table
    /// changed (at most every <c>refresh</c> seconds) and handed to the renderer only when it
    /// differs, so a frame normally allocates nothing.
    /// </summary>
    public static class Panel
    {
        private static GameObject _go;
        private static TextMeshPro _tmp;
        private static TextMesh _mesh;
        private static MeshRenderer _renderer;
        private static bool _isTmp, _failed, _visible;
        private static int _layer = -1, _shownVersion = -1;
        private static Settings _seenSettings;
        private static string _text = "";
        private static readonly StringBuilder Sb = new StringBuilder(1024);
        private static double _retryAt;

        public static string State { get; private set; } = "not made yet";

        public static void Update(double now)
        {
            var s = Settings.Current;
            var want = s.Enabled && (Game.InMission || (s.ShowInHub && Game.Players != null)) && Anchor.Ready;
            if (want && s.Show == ShowMode.Glance) want = Anchor.Facing(s.GlanceAngle);
            if (!want) { SetVisible(false); return; }

            if (!Game.Alive(_go))
            {
                if (_failed && now < _retryAt) return;
                Make(now);
                if (!Game.Alive(_go)) return;
            }

            if (!ReferenceEquals(s, _seenSettings))
            {
                // Settings.Poll makes a new snapshot only when the file changed.
                var remake = _seenSettings != null && (_seenSettings.Renderer != s.Renderer || _seenSettings.Font != s.Font);
                _seenSettings = s;
                _shownVersion = -1;
                if (remake) { Destroy("the renderer or font setting changed"); return; }
            }

            var t = _go.transform;
            t.SetPositionAndRotation(Anchor.Position, Anchor.Rotation);
            var scale = (_isTmp ? 0.006f : 1f) * s.Scale;
            if (Math.Abs(t.localScale.x - scale) > 1e-6f) t.localScale = new Vector3(scale, scale, scale);
            if (Anchor.Layer != _layer) { _layer = Anchor.Layer; _go.layer = _layer; }

            if (Board.Version != _shownVersion || !_visible)
            {
                _shownVersion = Board.Version;
                Board.Build(Sb, _isTmp, s.Background);
                if (!Sb.Equals(_text.AsSpan()))
                {
                    _text = Sb.ToString();
                    try
                    {
                        if (_isTmp) _tmp.text = _text; else _mesh.text = _text;
                    }
                    catch (Exception e) { Log.Fail("setting the panel's text", e); }
                }
            }
            SetVisible(true);
        }

        private static void SetVisible(bool on)
        {
            if (on == _visible) return;
            _visible = on;
            try { if (Game.Alive(_renderer)) _renderer.enabled = on; } catch { }
        }

        private static void Make(double now)
        {
            var s = Settings.Current;
            _failed = false;
            try
            {
                if (s.Renderer != "textmesh" && MakeTmp(s)) return;
                if (s.Renderer != "tmp" && MakeTextMesh(s)) return;
            }
            catch (Exception e) { Log.Fail("making the panel", e); }
            _failed = true;
            _retryAt = now + 10.0;
            State = "could not be made (see the log); trying again in 10 s";
        }

        private static bool MakeTmp(Settings s)
        {
            TMP_FontAsset font = null;
            try
            {
                var all = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
                var names = new StringBuilder();
                for (var i = 0; all != null && i < all.Length; i++)
                {
                    var f = all[i];
                    if (!Game.Alive(f)) continue;
                    names.Append(names.Length > 0 ? ", " : "").Append('`').Append(f.name).Append('`');
                    if (font == null && s.Font != "auto" && f.name.IndexOf(s.Font, StringComparison.OrdinalIgnoreCase) >= 0 && Game.Alive(f.material)) font = f;
                }
                Log.Line($"panel: TextMeshPro fonts loaded: {(names.Length > 0 ? names.ToString() : "none")}");
                if (font == null) { try { font = TMP_Settings.defaultFontAsset; } catch { } if (!Game.Alive(font)) font = null; }
                for (var i = 0; font == null && all != null && i < all.Length; i++) if (Game.Alive(all[i]) && Game.Alive(all[i].material)) font = all[i];
            }
            catch (Exception e) { Log.Fail("listing TextMeshPro fonts", e); }
            if (font == null) { Log.Line("panel: no TextMeshPro font with a material is loaded"); return false; }

            GameObject go = null;
            try
            {
                go = new GameObject("Stats panel");
                UnityEngine.Object.DontDestroyOnLoad(go);
                go.layer = Anchor.Layer;
                var tmp = go.AddComponent<TextMeshPro>();
                tmp.font = font;
                tmp.fontSharedMaterial = font.material;
                tmp.fontSize = 10f;
                tmp.richText = true;
                tmp.enableWordWrapping = false;
                tmp.overflowMode = TextOverflowModes.Overflow;
                tmp.alignment = TextAlignmentOptions.Center;
                tmp.color = Color.white;
                tmp.rectTransform.sizeDelta = new Vector2(80f, 30f);
                tmp.text = "";
                var r = go.GetComponent<MeshRenderer>();
                if (!Game.Alive(r)) throw new InvalidOperationException("TextMeshPro made no MeshRenderer");
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                r.receiveShadows = false;
                _go = go; _tmp = tmp; _mesh = null; _renderer = r; _isTmp = true;
                _layer = -1; _shownVersion = -1; _text = ""; _visible = true;
                string shader = "?";
                try { shader = font.material.shader.name; } catch { }
                State = $"TextMeshPro, font `{font.name}`, shader `{shader}`";
                Log.Headline($"panel: made with {State}");
                return true;
            }
            catch (Exception e)
            {
                Log.Fail("making the TextMeshPro panel", e);
                if (go != null) { try { UnityEngine.Object.Destroy(go); } catch { } }
                return false;
            }
        }

        private static bool MakeTextMesh(Settings s)
        {
            Font font = null;
            try
            {
                var all = Resources.FindObjectsOfTypeAll<Font>();
                var names = new StringBuilder();
                for (var i = 0; all != null && i < all.Length; i++)
                {
                    var f = all[i];
                    if (!Game.Alive(f)) continue;
                    names.Append(names.Length > 0 ? ", " : "").Append('`').Append(f.name).Append('`');
                    if (!Game.Alive(f.material)) continue;
                    if (font == null && (s.Font == "auto" || f.name.IndexOf(s.Font, StringComparison.OrdinalIgnoreCase) >= 0)) font = f;
                }
                Log.Line($"panel: Unity fonts loaded: {(names.Length > 0 ? names.ToString() : "none")}");
            }
            catch (Exception e) { Log.Fail("listing Unity fonts", e); }
            if (font == null) { Log.Line("panel: no Unity font with a material is loaded"); return false; }

            GameObject go = null;
            try
            {
                go = new GameObject("Stats panel");
                UnityEngine.Object.DontDestroyOnLoad(go);
                go.layer = Anchor.Layer;
                var tm = go.AddComponent<TextMesh>();
                tm.font = font;
                tm.fontSize = 48;
                tm.characterSize = 0.0012f;
                tm.anchor = TextAnchor.MiddleCenter;
                tm.alignment = TextAlignment.Left;
                tm.richText = true;
                tm.color = Color.white;
                tm.text = "";
                var r = go.GetComponent<MeshRenderer>();
                if (!Game.Alive(r)) throw new InvalidOperationException("TextMesh made no MeshRenderer");
                r.sharedMaterial = font.material;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                r.receiveShadows = false;
                _go = go; _tmp = null; _mesh = tm; _renderer = r; _isTmp = false;
                _layer = -1; _shownVersion = -1; _text = ""; _visible = true;
                string shader = "?";
                try { shader = font.material.shader.name; } catch { }
                State = $"TextMesh, font `{font.name}`, shader `{shader}`";
                Log.Headline($"panel: made with {State}");
                return true;
            }
            catch (Exception e)
            {
                Log.Fail("making the TextMesh panel", e);
                if (go != null) { try { UnityEngine.Object.Destroy(go); } catch { } }
                return false;
            }
        }

        public static void Destroy(string why)
        {
            if (Game.Alive(_go)) { try { UnityEngine.Object.Destroy(_go); } catch { } Log.Line($"panel: removed ({why})"); }
            _go = null; _tmp = null; _mesh = null; _renderer = null; _visible = false; _text = ""; _shownVersion = -1;
            State = "removed";
        }
    }
}
