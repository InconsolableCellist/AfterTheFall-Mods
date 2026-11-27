using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using NeutralAvatar;

namespace CustomAvatars
{
    /// <summary>
    /// UserData/CustomAvatars/status.md, rewritten every five seconds and on quit. One page
    /// that answers the session's questions; the session log has the timeline behind it.
    /// </summary>
    public static class Status
    {
        private const float Interval = 5f;
        private static float _next;
        private static volatile bool _writing;

        public static string FilePath => Path.Combine(ModLog.OutputDir, "status.md");

        public static void Tick(float now)
        {
            if (now < _next) return;
            _next = now + Interval;
            Write(false);
        }

        public static void Write(bool synchronous)
        {
            string text;
            try { text = Build(); }
            catch (Exception e) { ModLog.Fail("building status.md", e); return; }

            if (synchronous)
            {
                try { File.WriteAllText(FilePath, text, Encoding.UTF8); } catch { }
                return;
            }
            if (_writing) return;
            _writing = true;
            Task.Run(() =>
            {
                try { File.WriteAllText(FilePath, text, Encoding.UTF8); }
                catch { /* the next write tries again */ }
                finally { _writing = false; }
            });
        }

        private static string Short(string s, int max) => s.Length <= max ? s : s.Substring(0, max) + " ...";

        /// <summary>One section: a failure inside it is written into the page and the rest of the page is still built.</summary>
        private static void Part(StringBuilder sb, Action body)
        {
            try { body(); }
            catch (Exception e)
            {
                sb.AppendLine($"- (this section could not be built: {e.GetType().Name}: {e.Message.Split('\n')[0]})");
                sb.AppendLine();
            }
        }

        private static string Build()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"# CustomAvatars {Core.Version} status, {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine();
            sb.AppendLine($"Session log: `{Path.GetFileName(ModLog.CurrentFile ?? "")}` in this folder. Search it for `first person:`, `floor:`, `local body scale`, `equipment`, `handedness`, `mirror axis`, `rebuilding`, `key`, `local hands`, `glove states`, `Blocker`, `decided as`, `layout`, `pose:`, `mirror correction`, `built in`, `Net sync`, `FAILED`.");
            if (Core.ProbeLoaded) sb.AppendLine("\n**AtfAvatarProbe is loaded too.** Both mods hide your body and draw something in its place. Remove `AtfAvatarProbe.dll` from `Mods` for a clean test.");
            sb.AppendLine();
            Part(sb, () =>
            {
                sb.AppendLine("## The panel");
                foreach (var l in Overlay.Lines()) sb.AppendLine($"    {l}");
                sb.AppendLine();
            });
            Part(sb, () =>
            {
                sb.AppendLine("## Frame time (last 10 s)");
                sb.AppendLine($"- {Perf.LastLine}");
                sb.AppendLine($"- scene searches (each runs only when triggered, with back-off): {Scans.Schedule.Describe()}");
                sb.AppendLine($"- fast transform access: {Fast.State}; your body and hands come from {LocalRig.HintSource}");
                sb.AppendLine();
            });
            Part(sb, () =>
            {
                sb.AppendLine("## Net sync (what this mod sends to and gets from other players)");
                sb.Append(Net.NetSync.Describe());
                sb.AppendLine();
            });
            Part(sb, () =>
            {
                sb.AppendLine("## Settings in effect");
                sb.AppendLine(Settings.Current.Describe());
                sb.AppendLine($"Keys (F2, F3): {Hotkeys.State}");
                sb.AppendLine();

            });
            Part(sb, () =>
            {
                sb.AppendLine("## Avatar file");
                sb.AppendLine($"- state: {AvatarSource.StateText}");
                sb.AppendLine($"- this mod reads format version {AvatarFile.Version}");
                foreach (var l in AvatarSource.Summary) sb.AppendLine($"- {l}");
                var assets = AvatarSource.Building;
                if (assets != null)
                {
                    foreach (var l in assets.StageLines) sb.AppendLine($"- {l}");
                    var notLoaded = 0;
                    foreach (var l in assets.TextureLines) if (l.Contains("NOT LOADED")) notLoaded++;
                    sb.AppendLine($"- textures: {assets.TextureLines.Count} made, {notLoaded} not loaded (each one's format and size is in the session log under `Textures`)");
                    foreach (var l in assets.TextureLines) if (l.Contains("NOT LOADED")) sb.AppendLine($"  - {l}");
                    foreach (var l in assets.MeshLines) sb.AppendLine($"- {l}");
                }
                sb.AppendLine();
            });
            Part(sb, () =>
            {
                sb.AppendLine("## Materials (every property value is in the session log)");
                sb.AppendLine($"- neutral _ONNR texture: {MaterialBinder.OnnrText}");
                if (MaterialBinder.StatusLines.Count == 0) sb.AppendLine("- none yet");
                foreach (var l in MaterialBinder.StatusLines) sb.AppendLine($"- {Short(l, 220)}");
                sb.AppendLine();

            });
            Part(sb, () =>
            {
                sb.AppendLine("## First-person avatar");
                sb.Append(FirstPerson.Describe());
                sb.AppendLine();
            });
            Part(sb, () =>
            {
                sb.AppendLine("## Local hands and gloves");
                sb.Append(Gloves.Describe());
                sb.AppendLine();
            });
            Part(sb, () =>
            {
                sb.AppendLine("## Glove hiding");
                sb.Append(Hider.Describe());
                sb.AppendLine();
            });
            Part(sb, () =>
            {
                sb.AppendLine("## Face tracking (search the session log for `face`)");
                sb.Append(Face.FaceTracking.Describe());
                sb.AppendLine();

            });
            Part(sb, () =>
            {
                sb.AppendLine("## Mirror instance: humanoid bones (first avatar built; the full table is in the session log)");
                if (AvatarInstance.FirstBoneLines.Count == 0) sb.AppendLine("- no avatar built yet");
                else sb.AppendLine($"- {AvatarInstance.FirstFrameLine}");
                foreach (var l in AvatarInstance.FirstBoneLines) if (l.Contains("not driven")) sb.AppendLine($"- {l}");
                sb.AppendLine();

            });
            Part(sb, () =>
            {
                sb.AppendLine("## Net (NetWatch, read only; see docs/NETWORK.md)");
                sb.Append(NetWatch.Describe());
                sb.AppendLine();
            });
            Part(sb, () =>
            {
                sb.AppendLine("## Other players' avatars");
                sb.AppendLine($"- {Bodies.OthersWearing} other bodies wear an avatar (only players with the mod who announced one); files: {AvatarLibrary.Describe()}");
                foreach (var l in AvatarLibrary.Lines) sb.AppendLine($"  - {l}");
                for (var i = 0; i < Bodies.List.Count; i++)
                {
                    var t = Bodies.List[i];
                    if (t == Bodies.Local || t.Avatar == null) continue;
                    sb.AppendLine($"- {t.Avatar.OthersLine()}");
                    sb.AppendLine($"  - {t.Avatar.CorrectionLine}");
                }
                sb.AppendLine();

            });
            Part(sb, () =>
            {
                sb.AppendLine("## Avatars on bodies");
                sb.AppendLine($"- built this session: {Bodies.AvatarsCreated}, removed: {Bodies.AvatarsDestroyed}");
                sb.Append(Bodies.Describe());
                for (var i = 0; i < Bodies.List.Count; i++)
                {
                    var a = Bodies.List[i].Avatar;
                    if (a == null) continue;
                    sb.AppendLine($"- avatar #{a.Number}: {a.BuildLine}");
                    sb.AppendLine($"  - scale: {a.ScaleLine}");
                    sb.AppendLine($"  - last pose sample: {a.PoseLine}");
                    sb.AppendLine($"  - {a.WorstLine}");
                    sb.AppendLine($"  - {a.CorrectionLine}");
                }
                sb.AppendLine();

            });
            Part(sb, () =>
            {
                sb.AppendLine("## Local body");
                sb.AppendLine($"- now: {Bodies.LocalDecision}");
                sb.AppendLine("- decisions, oldest first (only changes are listed):");
                for (var i = 0; i < Bodies.DecisionHistory.Count; i++) sb.AppendLine($"  - {Bodies.DecisionHistory[i]}");
                sb.AppendLine();
            });
            Part(sb, () =>
            {
                sb.AppendLine("## Body layer changes");
                if (Bodies.LayerChanges.Count == 0) sb.AppendLine("- none seen");
                for (var i = 0; i < Bodies.LayerChanges.Count; i++) sb.AppendLine($"- {Bodies.LayerChanges[i]}");
                sb.AppendLine();
            });
            Part(sb, () =>
            {
                sb.AppendLine("## Cameras");
                sb.AppendLine($"- render callback: {CameraWatch.CallbackState}; {CameraWatch.MirrorState()}");
                sb.Append(CameraWatch.Describe());
                sb.AppendLine();
            });
            Part(sb, () =>
            {
                sb.AppendLine("## Failures (each written in full once in the session log)");
                var failures = ModLog.FailureCounts();
                if (failures.Count == 0) sb.AppendLine("- none");
                for (var i = 0; i < failures.Count; i++) sb.AppendLine($"- {failures[i].Key}: {failures[i].Value} times");
            });
            return sb.ToString();
        }
    }
}
