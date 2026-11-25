using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace AtfAvatarProbe
{
    /// <summary>
    /// UserData/AtfAvatarProbe/status.md, rewritten every five seconds and on quit. It answers
    /// the session's questions in one page; the session log has the timeline behind it.
    /// </summary>
    public static class Status
    {
        private const float Interval = 5f;
        private static float _next;
        private static volatile bool _writing;

        public static string FilePath => Path.Combine(ProbeLog.OutputDir, "status.md");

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
            catch (Exception e) { ProbeLog.Fail("building status.md", e); return; }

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

        private static string Build()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"# AtfAvatarProbe {Core.Version} status, {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine();
            sb.AppendLine($"Session log: `{Path.GetFileName(ProbeLog.CurrentFile ?? "")}` in this folder.");
            sb.AppendLine();
            sb.AppendLine("## Settings in effect");
            sb.AppendLine(Settings.Current.Describe());
            sb.AppendLine();
            sb.AppendLine("## Shader");
            sb.AppendLine($"- the figure uses: {ProbeMaterials.ShaderName}");
            sb.AppendLine($"- candidates: {ProbeMaterials.ShaderReport}");
            sb.AppendLine();
            sb.AppendLine("## Figures");
            sb.AppendLine($"- created this session: {Bodies.FiguresCreated}, destroyed: {Bodies.FiguresDestroyed}");
            sb.Append(Bodies.Describe());
            sb.AppendLine();
            sb.AppendLine("## Local body");
            sb.AppendLine($"- now: {Bodies.LocalDecision}");
            sb.AppendLine("- decisions, oldest first (only changes are listed):");
            for (var i = 0; i < Bodies.DecisionHistory.Count; i++) sb.AppendLine($"  - {Bodies.DecisionHistory[i]}");
            sb.AppendLine();
            sb.AppendLine("## Body layer changes");
            if (Bodies.LayerChanges.Count == 0) sb.AppendLine("- none seen");
            for (var i = 0; i < Bodies.LayerChanges.Count; i++) sb.AppendLine($"- {Bodies.LayerChanges[i]}");
            sb.AppendLine();
            sb.AppendLine("## Camera culling masks (each distinct value, when first seen, and in which phase)");
            sb.AppendLine($"- render callback: {CameraWatch.CallbackState}");
            sb.AppendLine($"- {CameraWatch.MirrorState()}");
            sb.Append(CameraWatch.Describe());
            sb.AppendLine();
            sb.AppendLine("## Audit (offscreen render of every candidate shader, one eye)");
            sb.Append(ShaderAudit.StatusText());
            sb.AppendLine();
            sb.AppendLine("## Gallery (for your eyes: left to right as listed)");
            sb.Append(Gallery.StatusText());
            sb.AppendLine();
            sb.AppendLine("## Lag (the last full second the local figure was shown)");
            sb.AppendLine($"- {Lag.LastLine}");
            sb.AppendLine();
            sb.AppendLine("## Self-tests");
            sb.Append(string.IsNullOrEmpty(SelfTests.Summary) ? "- none\n" : SelfTests.Summary.EndsWith("\n") ? SelfTests.Summary : "- " + SelfTests.Summary + "\n");
            sb.AppendLine();
            sb.AppendLine("## Failures (each written in full once in the session log)");
            var failures = ProbeLog.FailureCounts();
            if (failures.Count == 0) sb.AppendLine("- none");
            for (var i = 0; i < failures.Count; i++) sb.AppendLine($"- {failures[i].Key}: {failures[i].Value} times");
            return sb.ToString();
        }
    }
}
