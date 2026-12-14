using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Il2CppVertigo.ECS;
using Il2CppVertigo.Snowbreed.Client;
using ESessionState = Il2CppVertigo.Snowbreed.SessionGameSystem.ESessionState;
using PlayerScore = Il2Cpp.PlayerScore;

namespace Stats
{
    /// <summary>One player in the table.</summary>
    public sealed class Row
    {
        public const int Unknown = -1;
        public IntPtr Pawn;
        public ClientPlayerEntity Entity;
        public string Name = "";
        public bool Local, Present, IdKnown, WasDowned, Final;
        public uint Id;
        public int Downs;
        /// <summary>One value per <see cref="Col"/>, <see cref="Unknown"/> when the game does not share it yet.</summary>
        public readonly int[] V = new int[ColCount];
        public readonly bool[] Lead = new bool[ColCount];
        /// <summary>Where each value came from (<see cref="Src"/>), for the log.</summary>
        public readonly Src[] S = new Src[ColCount];
        /// <summary>The row shows numbers that player's own Stats shared (share = on).</summary>
        public bool Shared;
        // Sources, for the log.
        public int HookKills, ScoreKills = Unknown, ScoreDeaths = Unknown, TrackingKills = Unknown;
        public int Rank;
        public const int ColCount = 8;
    }

    /// <summary>
    /// The live table. Refreshed at most every <c>refresh</c> seconds (0.5 by default):
    ///
    /// - You: the game's own end-screen counters, live, from <c>SessionTrackingModule.Data</c>
    ///   (<c>TrackingData.TryGetValue(StatKey)</c> with keys built once: kills, damage applied,
    ///   headshots, hits and misses for accuracy, heals that are revives, harvest collected, times
    ///   frozen). These are what the end screen shows for you.
    /// - Everyone: kills from the enemy death events (<see cref="KillHook"/>), downs counted from
    ///   each pawn's health module (<c>IsDowned</c> going true), and the server's per-player kills
    ///   and deaths (<c>PlayerScoreSystem</c>) for the log.
    /// - Other players' damage, headshots, accuracy, revives, harvest and frozen: the game sends
    ///   them only when the session ends (<c>ClientSessionGameSystem.playerSessionDataByPawn</c>,
    ///   filled from <c>EndScreenSessionResultsNetworkMessage</c>). Before that, a player whose
    ///   own Stats shares its counters (<see cref="Share"/>, matched by the entity id in the
    ///   packet, as the kills are) shows those, live, while they are fresh; anyone else shows "-".
    ///   The end-screen results win once they arrive, and the row is marked final.
    /// </summary>
    public static class Board
    {
        public static readonly List<Row> Rows = new List<Row>(8);
        private static readonly Dictionary<IntPtr, Row> ByPawn = new Dictionary<IntPtr, Row>();
        private static readonly List<Row> Scratch = new List<Row>(8);
        private static readonly Dictionary<uint, int> KillsById = new Dictionary<uint, int>();
        private static readonly Dictionary<int, int> KillBones = new Dictionary<int, int>();
        private static readonly Dictionary<IntPtr, double> LastDeath = new Dictionary<IntPtr, double>();
        private static readonly Action<KillHook.Death> OnDeath = Count;
        private static int _deaths, _duplicates;

        private static IntPtr _trackingPtr, _dataPtr;
        private static bool _wasActive, _wasEnded;
        private static double _nextRefresh, _endedAt;
        private static int _endLogs;

        public static bool Final { get; private set; }
        public static int Version { get; private set; }

        /// <summary>Your entity id, 0 while unknown.</summary>
        public static uint LocalId { get; private set; }
        private static Row _local;
        private static bool _localExact;

        // ------------------------------------------------------------------ refresh

        public static void Tick(double now)
        {
            if (now < _nextRefresh) return;
            _nextRefresh = now + Settings.Current.Refresh;
            try { Refresh(now); }
            catch (Exception e) { Log.Fail("refreshing the table", e); }
        }

        private static void Refresh(double now)
        {
            CheckNewMission();
            KillHook.Drain(OnDeath);
            if (Game.Players == null) { if (Rows.Count > 0) { Rows.Clear(); Version++; } return; }

            CollectRows();
            ReadLocal();
            ReadOthers();
            Rank();
            Version++;
            CheckSessionEnd(now);
        }

        private static void CheckNewMission()
        {
            var t = Game.Tracking;
            var tp = t?.Pointer ?? IntPtr.Zero;
            IntPtr dp = IntPtr.Zero;
            try { dp = t?.Data?.Pointer ?? IntPtr.Zero; } catch { }
            var active = Game.SessionKnown && Game.SessionState == ESessionState.Active;
            // A new TrackingData is the game's own reset of the end-screen counters; a session going
            // active is the other sign. A new pawn alone (a respawn) keeps the table.
            var newMission = (dp != _dataPtr && dp != IntPtr.Zero) || (active && !_wasActive && !_wasEnded);
            if (active) _wasActive = true;
            if (Game.SessionKnown && Game.SessionState == ESessionState.Inactive) { _wasActive = false; _wasEnded = false; }
            _trackingPtr = tp;
            _dataPtr = dp;
            if (!newMission) return;
            KillsById.Clear(); KillBones.Clear(); LastDeath.Clear(); ByPawn.Clear(); Rows.Clear();
            _deaths = _duplicates = 0; Final = false; _endLogs = 0; _wasEnded = false;
            _local = null; _localExact = false; LocalId = 0;
            Share.OnNewMission();
            Log.Headline("new mission: the table starts from zero");
        }

        private static void Count(KillHook.Death d)
        {
            var now = Clock.Now;
            // A pooled zombie can die again later, so a repeat only counts after a second.
            if (d.Entity != IntPtr.Zero && LastDeath.TryGetValue(d.Entity, out var at) && now - at < 1.0) { _duplicates++; return; }
            if (d.Entity != IntPtr.Zero) LastDeath[d.Entity] = now;
            _deaths++;
            KillsById.TryGetValue(d.Killer, out var n);
            KillsById[d.Killer] = n + 1;
            KillBones.TryGetValue(d.Bone, out var b);
            KillBones[d.Bone] = b + 1;
        }

        private static void CollectRows()
        {
            foreach (var r in ByPawn.Values) r.Present = false;
            Add(Game.LocalPawn, true);
            try
            {
                var list = Game.Players.remotePawns;
                if (list != null)
                    for (var i = 0; i < list.Count; i++)
                    {
                        ClientPlayerEntity p = null;
                        try { p = list[i]?.TryCast<ClientPlayerEntity>(); } catch { }
                        Add(p, false);
                    }
            }
            catch (Exception e) { Log.Fail("reading the remote players", e); }

            Rows.Clear();
            foreach (var r in ByPawn.Values) if (r.Present) Rows.Add(r);
        }

        private static void Add(ClientPlayerEntity pawn, bool local)
        {
            if (pawn == null || pawn.Pointer == IntPtr.Zero) return;
            if (!ByPawn.TryGetValue(pawn.Pointer, out var r))
            {
                r = new Row { Pawn = pawn.Pointer, Entity = pawn, Local = local };
                ByPawn[pawn.Pointer] = r;
                for (var c = 0; c < Row.ColCount; c++) r.V[c] = Row.Unknown;
            }
            r.Present = true;
            r.Local = local;
            if (r.Name.Length == 0)
            {
                try { r.Name = Clean(pawn.SnowbreedIdentityModule?.PawnName?.Text); } catch { }
                if (r.Name.Length > 0) Log.Line($"player: `{r.Name}`{(local ? " (you)" : "")}");
            }
            if (!r.IdKnown && Game.Entities != null)
            {
                try { if (Game.Entities.TryGetIdForPlayer(pawn, out var id)) { r.Id = id; r.IdKnown = true; Log.Line($"player `{Shown(r)}`: entity id {id}"); } } catch { }
            }
            try
            {
                var downed = pawn.ClientSnowbreedPlayerHealthModule?.IsDowned ?? false;
                if (downed && !r.WasDowned) { r.Downs++; Log.Line($"player `{Shown(r)}` went down (downs {r.Downs})"); }
                r.WasDowned = downed;
            }
            catch { }
        }

        private static void ReadLocal()
        {
            Row me = null;
            foreach (var r in Rows) if (r.Local) me = r;
            _local = me;
            _localExact = false;
            LocalId = me != null && me.IdKnown ? me.Id : 0;
            if (me == null) return;
            me.HookKills = me.IdKnown && KillsById.TryGetValue(me.Id, out var hk) ? hk : 0;
            me.V[(int)Col.Downs] = me.Downs;
            me.S[(int)Col.Downs] = Src.Counted;
            ReadScore(me);
            if (!Tracker.Read(Game.Tracking))
            {
                // No tracking module: fall back to what is known for everyone.
                me.V[(int)Col.Kills] = KillHook.Installed ? me.HookKills : Row.Unknown;
                me.S[(int)Col.Kills] = KillHook.Installed ? Src.Counted : Src.None;
                return;
            }
            me.TrackingKills = Tracker.Kills;
            me.V[(int)Col.Kills] = Tracker.Kills;
            me.V[(int)Col.Damage] = Tracker.Damage;
            me.V[(int)Col.Headshots] = Tracker.Headshots;
            me.V[(int)Col.Accuracy] = Tracker.Accuracy;
            me.V[(int)Col.Revives] = Tracker.Revives;
            me.V[(int)Col.Harvest] = Tracker.Harvest;
            me.V[(int)Col.Frozen] = Tracker.Frozen;
            for (var c = 0; c < Row.ColCount; c++) if (c != (int)Col.Downs) me.S[c] = me.V[c] == Row.Unknown ? Src.None : Src.Own;
            me.Final = Final;
            _localExact = true;
        }

        /// <summary>
        /// Your own numbers for <see cref="Share"/>: only when they are the exact ones (your tracking
        /// module was read at the last refresh) and your entity id is known.
        /// </summary>
        public static bool TryLocalPayload(bool ended, out ShareWire.Payload p)
        {
            p = default;
            var me = _local;
            if (me == null || !_localExact || !me.IdKnown || me.Id == 0) return false;
            p.Ended = ended;
            p.EntityId = me.Id;
            p.Kills = Math.Max(0, me.V[(int)Col.Kills]);
            p.Damage = Math.Max(0, me.V[(int)Col.Damage]);
            p.Headshots = Math.Max(0, me.V[(int)Col.Headshots]);
            p.Revives = Math.Max(0, me.V[(int)Col.Revives]);
            p.Harvest = Math.Max(0, me.V[(int)Col.Harvest]);
            p.Frozen = Math.Max(0, me.V[(int)Col.Frozen]);
            p.Downs = Math.Max(0, me.Downs);
            p.Accuracy = me.V[(int)Col.Accuracy];
            return true;
        }

        private static void ReadOthers()
        {
            Il2CppSystem.Collections.Generic.Dictionary<Entity, EndScreenSessionResults> results = null;
            try { results = Game.Session?.playerSessionDataByPawn; } catch { }
            foreach (var r in Rows)
            {
                if (r.Local) continue;
                r.HookKills = r.IdKnown && KillsById.TryGetValue(r.Id, out var hk) ? hk : 0;
                ReadScore(r);
                r.V[(int)Col.Downs] = r.Downs;
                r.S[(int)Col.Downs] = Src.Counted;
                if (results != null && results.Count > 0 && TryFinal(results, r)) { SetShared(r, false, "the end-screen results replace them"); continue; }
                r.Final = false;
                // The end screen is not in: what that player's own Stats shares, while it is fresh.
                if (Settings.Current.Share && r.IdKnown && Share.Book.TryGet(r.Id, Clock.Now, out var shared))
                {
                    ShareBook.Merge(shared, r.V, r.S);
                    SetShared(r, true, "");
                    continue;
                }
                SetShared(r, false, Settings.Current.Share ? "nothing fresh from their Stats" : "share = off");
                r.V[(int)Col.Kills] = KillHook.Installed ? r.HookKills : Row.Unknown;
                r.S[(int)Col.Kills] = KillHook.Installed ? Src.Counted : Src.None;
                foreach (var c in Pending) { r.V[(int)c] = Row.Unknown; r.S[(int)c] = Src.None; }
            }
        }

        private static readonly Col[] Pending = { Col.Damage, Col.Headshots, Col.Accuracy, Col.Revives, Col.Harvest, Col.Frozen };

        private static void SetShared(Row r, bool on, string why)
        {
            if (r.Shared == on) return;
            r.Shared = on;
            Log.Line(on
                ? $"player `{Shown(r)}`: their Stats shares their own numbers; the row shows them live"
                : $"player `{Shown(r)}`: shared numbers no longer used ({why})");
        }

        private static bool TryFinal(Il2CppSystem.Collections.Generic.Dictionary<Entity, EndScreenSessionResults> results, Row r)
        {
            try
            {
                if (!results.ContainsKey(r.Entity)) return false;
                var e = results[r.Entity];
                if (e == null) return false;
                var wasFinal = r.Final;
                r.Final = true;
                for (var c = 0; c < Row.ColCount; c++) if (c != (int)Col.Downs) r.S[c] = Src.EndScreen;
                r.V[(int)Col.Kills] = e.TotalKills;
                r.V[(int)Col.Damage] = e.DamageDealt;
                r.V[(int)Col.Headshots] = e.Headshots;
                r.V[(int)Col.Accuracy] = e.Accuracy > 0 ? e.Accuracy : e.ShotsFired > 0 ? (int)Math.Round(100.0 * e.TotalGunHits / e.ShotsFired) : Row.Unknown;
                r.V[(int)Col.Revives] = e.NumberOfPlayerRevives;
                r.V[(int)Col.Harvest] = e.HarvestCollected;
                r.V[(int)Col.Frozen] = e.TimesFrozenCount;
                if (!wasFinal)
                    Log.Headline($"end-screen results arrived for `{Shown(r)}`: kills {e.TotalKills} (counted live: {r.HookKills} from death events, server score {Num(r.ScoreKills)}), damage {e.DamageDealt}, headshots {e.Headshots}, accuracy {e.Accuracy} (hits {e.TotalGunHits} of {e.ShotsFired} shots), revives {e.NumberOfPlayerRevives}, harvest {e.HarvestCollected}, frozen {e.TimesFrozenCount}");
                return true;
            }
            catch (Exception ex) { Log.Fail("reading another player's end-screen results", ex); return false; }
        }

        private static void ReadScore(Row r)
        {
            try
            {
                var s = Game.Players.PlayerScoreSystem;
                if (s != null && s.TryGetPlayerScoreForPawn(r.Entity, out PlayerScore score)) { r.ScoreKills = (int)score.Kills; r.ScoreDeaths = (int)score.Deaths; }
            }
            catch { }
        }

        private static readonly Comparison<Row> ByRank = (a, b) =>
        {
            var c = b.V[(int)Col.Kills].CompareTo(a.V[(int)Col.Kills]);
            if (c != 0) return c;
            c = b.V[(int)Col.Damage].CompareTo(a.V[(int)Col.Damage]);
            if (c != 0) return c;
            c = a.V[(int)Col.Downs].CompareTo(b.V[(int)Col.Downs]);
            if (c != 0) return c;
            return a.Local == b.Local ? string.CompareOrdinal(a.Name, b.Name) : a.Local ? -1 : 1;
        };

        private static void Rank()
        {
            Rows.Sort(ByRank);
            for (var i = 0; i < Rows.Count; i++) Rows[i].Rank = i + 1;
            for (var c = 0; c < Row.ColCount; c++)
            {
                var col = (Col)c;
                var lowerIsBetter = col == Col.Downs || col == Col.Frozen;
                var best = int.MinValue;
                foreach (var r in Rows) { r.Lead[c] = false; if (!lowerIsBetter && r.V[c] > best) best = r.V[c]; }
                if (lowerIsBetter || best <= 0) continue;
                foreach (var r in Rows) r.Lead[c] = r.V[c] == best;
            }
        }

        private static void CheckSessionEnd(double now)
        {
            var ended = Game.SessionKnown && Game.SessionState == ESessionState.Ended;
            if (ended && !_wasEnded) { _wasEnded = true; Final = true; _endedAt = now; _endLogs = 0; Log.Headline("session ended: the end screen should now show the same numbers for you as the table below"); Dump("at the session end", false); }
            if (!ended) { if (_wasEnded && Game.SessionKnown && Game.SessionState == ESessionState.Active) _wasEnded = false; Final = false; return; }
            // Other players' results arrive a moment after the end: log the table again then.
            if (_endLogs == 0 && now - _endedAt > 8) { _endLogs = 1; Dump("8 s after the session end (other players' results should be in)", false); }
        }

        // ------------------------------------------------------------------ text

        private const string Yellow = "#FFD21F", Grey = "#9AA4B0", Dim = "#6B7480", Me = "#7FD8FF", White = "#FFFFFF";

        /// <summary>Builds the panel's text into <paramref name="sb"/>. TextMeshPro gets monospace and a backing; TextMesh plain colours.</summary>
        public static void Build(StringBuilder sb, bool tmp, bool background)
        {
            sb.Clear();
            var cols = Settings.Current.Columns;
            if (tmp)
            {
                if (background) sb.Append("<mark=#000000B8>");
                sb.Append("<mspace=0.58em>");
            }
            // Header.
            sb.Append("<color=").Append(Grey).Append('>');
            var title = Final ? "STATS final" : "STATS live";
            Pad(sb, title, NameWidth + 2, false);
            foreach (var c in cols) Pad(sb, Header(c), Width(c), true);
            sb.Append("</color>");
            if (Rows.Count == 0) { sb.Append('\n'); sb.Append("<color=").Append(Dim).Append(">waiting for players</color>"); }
            var anyPending = false;
            foreach (var r in Rows)
            {
                sb.Append('\n');
                sb.Append("<color=").Append(r.Local ? Me : White).Append('>');
                sb.Append((char)('0' + Math.Min(r.Rank, 9)));
                sb.Append(r.Local ? '>' : ' ');
                Pad(sb, Shown(r), NameWidth, false);
                sb.Append("</color>");
                foreach (var c in cols)
                {
                    var v = r.V[(int)c];
                    if (v == Row.Unknown) { anyPending |= !r.Local; sb.Append("<color=").Append(Dim).Append('>'); Pad(sb, "-", Width(c), true); sb.Append("</color>"); continue; }
                    sb.Append("<color=").Append(r.Lead[(int)c] ? Yellow : White).Append('>');
                    Pad(sb, Format(c, v), Width(c), true);
                    sb.Append("</color>");
                }
            }
            if (anyPending && !Final) { sb.Append('\n'); sb.Append("<color=").Append(Dim).Append(">- : sent at the end (no Stats share)</color>"); }
            if (tmp) { sb.Append("</mspace>"); if (background) sb.Append("</mark>"); }
        }

        private const int NameWidth = 7;

        private static int Width(Col c) => c == Col.Damage || c == Col.Harvest ? 6 : c == Col.Accuracy ? 5 : 4;

        private static string Header(Col c) => c switch
        {
            Col.Kills => "KIL",
            Col.Damage => "DMG",
            Col.Headshots => "HS",
            Col.Accuracy => "ACC",
            Col.Revives => "REV",
            Col.Harvest => "HRV",
            Col.Downs => "DWN",
            Col.Frozen => "FRZ",
            _ => "?",
        };

        private static string Format(Col c, int v)
        {
            if (c == Col.Accuracy) return v.ToString(CultureInfo.InvariantCulture) + "%";
            if (v >= 1000000) return (v / 1000).ToString(CultureInfo.InvariantCulture) + "k";
            return v.ToString(CultureInfo.InvariantCulture);
        }

        private static void Pad(StringBuilder sb, string s, int width, bool right)
        {
            if (s.Length > width) s = s.Substring(0, width);
            if (right) sb.Append(' ', width - s.Length).Append(s);
            else sb.Append(s).Append(' ', width - s.Length);
        }

        public static string Shown(Row r) => r.Name.Length > 0 ? r.Name : r.Local ? "You" : "Player";

        /// <summary>Names without rich-text tags (a name is the player's own text).</summary>
        private static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            foreach (var ch in s) if (ch != '<' && ch != '>' && !char.IsControl(ch)) sb.Append(ch);
            return sb.ToString().Trim();
        }

        private static string Sources(Row r)
        {
            var sb = new StringBuilder(Row.ColCount);
            for (var c = 0; c < Row.ColCount; c++)
                sb.Append(r.S[c] switch { Src.Own => 'o', Src.Counted => 'c', Src.Shared => 's', Src.EndScreen => 'e', _ => '-' });
            return sb.ToString();
        }

        private static string Num(int v) => v == Row.Unknown ? "-" : v.ToString(CultureInfo.InvariantCulture);

        // ------------------------------------------------------------------ the dump

        /// <summary>The whole table, every source and every raw counter, to the log (and the console when asked).</summary>
        public static void Dump(string why, bool console)
        {
            try
            {
                Log.Raw("", console);
                Log.Raw($"## Stats table, {why} ({Log.Stamp})", console);
                Log.Raw($"- place: {(Game.InHub ? "hub" : Game.SessionKnown ? $"session {Game.SessionState}" : "no session system")}; game: {Game.State}; mission: {Game.InMission}; final: {Final}", console);
                Log.Raw($"- kill hook: {KillHook.State}; deaths heard {KillHook.Heard}, counted {_deaths}, repeats ignored {_duplicates}, other callers {KillHook.Foreign}, dropped {KillHook.Dropped}, errors {KillHook.Errors}", console);
                Log.Raw($"- panel: {Panel.State}; anchor: {Anchor.State}", console);
                Log.Raw($"- share: {Share.Describe()}", console);
                Log.Raw("", console);
                Log.Raw("| rank | player | kills | damage | headshots | accuracy | revives | harvest | downs | frozen | id | kills from events | server kills/deaths | tracking kills | final | sources |", console);
                Log.Raw("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|", console);
                foreach (var r in Rows)
                {
                    var sb = new StringBuilder();
                    sb.Append($"| {r.Rank} | {Shown(r)}{(r.Local ? " (you)" : "")} |");
                    for (var c = 0; c < Row.ColCount; c++) sb.Append($" {Num(r.V[c])}{(r.Lead[c] ? " *" : "")} |");
                    sb.Append($" {(r.IdKnown ? r.Id.ToString(CultureInfo.InvariantCulture) : "?")} | {r.HookKills} | {Num(r.ScoreKills)}/{Num(r.ScoreDeaths)} | {Num(r.TrackingKills)} | {(r.Final ? "yes" : "no")} | {Sources(r)} |");
                    Log.Raw(sb.ToString(), console);
                }
                Log.Raw("(* = the leader for that stat, yellow on the panel. Sources, per column from kills to frozen: o your own counters, c counted on this PC, s shared by that player's Stats, e the end screen, - nothing)", console);
                foreach (var kv in Share.Book.Entries)
                {
                    var p = kv.Value.P;
                    string who = "no table row";
                    foreach (var r in Rows) if (r.IdKnown && r.Id == kv.Key) who = Shown(r);
                    Log.Raw($"- shared by {Share.Tag(kv.Value.Host)} for entity id {kv.Key} ({who}): {Clock.Now - kv.Value.At:0.0} s ago, packet {p.Seq}{(p.Ended ? " (final)" : "")}, {kv.Value.Packets} kept: kills {p.Kills}, damage {p.Damage}, headshots {p.Headshots}, accuracy {(p.Accuracy < 0 ? "-" : p.Accuracy + "%")}, revives {p.Revives}, harvest {p.Harvest}, frozen {p.Frozen}, downs {p.Downs}", console);
                }
                if (KillsById.Count > 0)
                {
                    var sb = new StringBuilder("- kills by killer entity id: ");
                    foreach (var kv in KillsById)
                    {
                        string who = "not a player";
                        foreach (var r in Rows) if (r.IdKnown && r.Id == kv.Key) who = Shown(r);
                        sb.Append($"{kv.Key} ({who}) {kv.Value}; ");
                    }
                    Log.Raw(sb.ToString(), console);
                    sb.Clear().Append("- kills by hit bone id (to find the head bone): ");
                    foreach (var kv in KillBones) sb.Append($"{kv.Key}: {kv.Value}; ");
                    Log.Raw(sb.ToString(), console);
                }
                Tracker.DumpAll(Game.Tracking, console);
                Anchor.DumpCalibration(console);
                Log.Raw("", console);
            }
            catch (Exception e) { Log.Fail("writing the table to the log", e); }
        }
    }
}
