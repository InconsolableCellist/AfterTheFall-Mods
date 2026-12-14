using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Il2CppVertigo.Audio;
using UnityEngine;
using VisualCues.Game;
using VisualCues.Hud;

namespace VisualCues.Cues
{
    /// <summary>
    /// Every positioned sound the game plays. The game's audio is FMOD behind its own
    /// <c>Vertigo.Audio</c> layer: <c>AudioUtils.PlayOneShotAt</c>, the audio groups and pools
    /// and the per-object audio classes all end in an <c>FmodAudioInstance</c> that is started with
    /// <c>PlayAt(Vector3, float)</c> or <c>PlayAttached(Transform, float)</c> (inferred from the
    /// types: the provider's one-shot path builds an instance with <c>CreateOneshotInstance</c>;
    /// the log's first-sound line confirms it at run time). Each instance carries its FMOD event
    /// path (<c>eventPath</c>, e.g. <c>event:/...</c>), which is what makes a category possible
    /// without a table of sounds.
    ///
    /// For each sound within reach of a marker: the path is matched against
    /// <c>sound_rule_words</c> (a rule sound gets its own marker, unless you made it), otherwise
    /// it is offered to <see cref="NoiseCue"/> as an enemy's noise. With <c>log_sounds</c> on,
    /// each one is written to the session log with its distance, bearing and decision, and the
    /// paths heard are counted and listed at every scene change and at quit. That list and the
    /// Ctrl+Shift+4 dump (<see cref="Dev.FmodDump"/>) are the tuning input for the rules.
    ///
    /// Both postfixes return at once off the main thread, when the mod is off, and for a sound
    /// out of reach, before any interop call.
    /// </summary>
    public static class SoundHook
    {
        private static readonly List<(string word, string label)> Rules = new List<(string, string)>();
        private static string _rulesFrom;
        private static readonly Dictionary<string, int> PathCounts = new Dictionary<string, int>();
        private static readonly Dictionary<string, float> LastLogged = new Dictionary<string, float>();
        private static int _logFrame, _logLinesThisFrame;
        private static bool _firstLogged;
        public static long Seen { get; private set; }
        public static long RuleHits { get; private set; }

        public static void Install()
        {
            Hooks.Patch(Hooks.Exact(typeof(FmodAudioInstance), "PlayAt", typeof(Vector3), typeof(float)),
                null, Hooks.Of(typeof(SoundHook), nameof(PlayAtPostfix)), "FmodAudioInstance.PlayAt(Vector3, float)");
            Hooks.Patch(Hooks.Exact(typeof(FmodAudioInstance), "PlayAttached", typeof(Transform), typeof(float)),
                null, Hooks.Of(typeof(SoundHook), nameof(PlayAttachedPostfix)), "FmodAudioInstance.PlayAttached(Transform, float)");
        }

        private static int _quiet;
        private static void Quiet(string where, Exception e)
        {
            if (_quiet++ < 5) CueLog.Headline($"Sound hook {where} threw: {e.GetType().Name}: {e.Message}");
        }

        private static float Reach => Mathf.Max(Settings.NoiseRangeMeters + Settings.NoiseAttributeRadius + 3f, Settings.SoundRules ? Settings.SoundRuleRangeMeters : 0f);

        private static void PlayAtPostfix(FmodAudioInstance __instance, Vector3 __0)
        {
            try
            {
                if (!Core.OnMainThread || !Settings.Enabled || !GameRefs.HeadValid) return;
                if ((__0 - GameRefs.HeadPosition).sqrMagnitude > Reach * Reach) return;
                Handle(__instance, __0, "at");
            }
            catch (Exception e) { Quiet("PlayAt", e); }
        }

        private static void PlayAttachedPostfix(FmodAudioInstance __instance, Transform __0)
        {
            try
            {
                if (!Core.OnMainThread || !Settings.Enabled || !GameRefs.HeadValid || __0 == null) return;
                var pos = __0.position;
                if ((pos - GameRefs.HeadPosition).sqrMagnitude > Reach * Reach) return;
                Handle(__instance, pos, "attached");
            }
            catch (Exception e) { Quiet("PlayAttached", e); }
        }

        private static void Handle(FmodAudioInstance inst, Vector3 pos, string how)
        {
            Seen++;
            string path = null;
            try { path = inst.eventPath; } catch { }
            if (string.IsNullOrEmpty(path)) { try { path = inst.Name; } catch { } }
            if (string.IsNullOrEmpty(path)) path = "<no path>";
            if (!_firstLogged) { _firstLogged = true; CueLog.Headline($"First positioned sound seen ({how}): `{path}`. The sound hooks work."); }
            if (PathCounts.Count < 4000 || PathCounts.ContainsKey(path)) PathCounts[path] = PathCounts.TryGetValue(path, out var c) ? c + 1 : 1;

            var dist = Vector3.Distance(pos, GameRefs.HeadPosition);
            string decision;
            var rule = Match(path);
            if (rule != null)
            {
                var mine = GameRefs.DistanceToLocalPlayer(pos);
                if (mine < 1.5f) decision = $"rule {rule}, but it is yours ({mine:0.0} m)";
                else if (dist > Settings.SoundRuleRangeMeters) decision = $"rule {rule}, too far";
                else
                {
                    RuleHits++;
                    decision = $"RULE {rule}";
                    var key = $"rule:{rule}:{Mathf.RoundToInt(pos.x / 4f)}:{Mathf.RoundToInt(pos.z / 4f)}";
                    PointCues.Add(key, pos, null, rule, CueHud.RuleColor, 4f, 45);
                    CueLog.Line($"cue sound rule {rule}: `{path}` at {dist:0.0} m, {NoiseCue.Bearing(pos)}");
                }
            }
            else NoiseCue.OnPositionedSound(pos, path, out decision);

            if (!Settings.LogSounds) return;
            var now = Clock.Now;
            if (LastLogged.TryGetValue(path, out var last) && now - last < 1f) return; // a looping or rapid sound: once a second
            LastLogged[path] = now;
            if (LastLogged.Count > 4000) LastLogged.Clear();
            if (_logFrame != Time.frameCount) { _logFrame = Time.frameCount; _logLinesThisFrame = 0; }
            if (_logLinesThisFrame++ >= 12) return;
            CueLog.Line($"sound `{path}` ({how}) {dist:0.0} m {NoiseCue.Bearing(pos)}: {decision}");
        }

        private static string Match(string path)
        {
            if (!Settings.SoundRules) return null;
            var words = Settings.SoundRuleWords ?? "";
            if (!ReferenceEquals(words, _rulesFrom))
            {
                _rulesFrom = words;
                Rules.Clear();
                foreach (var part in words.Split(','))
                {
                    var p = part.Trim();
                    if (p.Length == 0) continue;
                    var eq = p.IndexOf('=');
                    var w = (eq < 0 ? p : p.Substring(0, eq)).Trim();
                    var l = (eq < 0 ? w.ToUpperInvariant() : p.Substring(eq + 1).Trim());
                    if (w.Length > 0) Rules.Add((w, l.Length == 0 ? w.ToUpperInvariant() : l));
                }
                CueLog.Line($"sound rules: {(Rules.Count == 0 ? "none" : string.Join(", ", Rules.Select(r => $"{r.word}={r.label}")))}");
            }
            foreach (var r in Rules) if (path.IndexOf(r.word, StringComparison.OrdinalIgnoreCase) >= 0) return r.label;
            return null;
        }

        /// <summary>The paths heard so far, most frequent first, into the session log.</summary>
        public static void LogPathCounts(string why)
        {
            if (PathCounts.Count == 0) return;
            var sb = new StringBuilder();
            sb.Append($"sounds heard within reach ({why}), {PathCounts.Count} distinct paths, most frequent first:");
            foreach (var kv in PathCounts.OrderByDescending(k => k.Value).Take(80)) sb.Append($"\n    {kv.Value,6}  {kv.Key}");
            CueLog.Line(sb.ToString());
            PathCounts.Clear();
        }

        public static string Describe() => $"positioned sounds in reach {Seen}, rule cues {RuleHits}";
    }
}
