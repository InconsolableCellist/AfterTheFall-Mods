using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace CustomAvatars.Face
{
    /// <summary>
    /// Local face tracking: the VRCFaceTracking socket and the face of your own avatar, on this
    /// machine only. Nothing here sends anything to other players, to Photon, to Steam or to the
    /// internet. The only socket is <see cref="VrcftBridge"/>'s, bound to 127.0.0.1.
    ///
    /// Core calls <see cref="Tick"/> from OnUpdate, <see cref="Drive"/> from OnLateUpdate after
    /// the avatars are posed, and <see cref="Shutdown"/> on quit. Every entry point catches its
    /// own exceptions.
    ///
    /// Which copies get a face:
    ///   - the mirror instance of your own body (<c>Bodies.Local.Avatar</c>), while it is shown;
    ///   - the first-person instance (<c>FirstPerson.Model</c>) only while its head is not
    ///     shrunk away (<c>hide_head = off</c> and a body mode that keeps the head). With the
    ///     head hidden no blend shape weight and no eye bone of that copy is written.
    /// Avatars on other bodies (<c>targets = all</c>) never get your face.
    /// </summary>
    public static class FaceTracking
    {
        private const float RetrySeconds = 30f;
        private const int MaxNameLines = 200;

        private static VrcftBridge _bridge;
        private static FaceSettings _applied;
        private static ModSettings _seen;
        private static float _nextRetry, _nextSecond, _nextNudge, _nextSummary;
        private static bool _portTaken, _receiving, _everReceived, _quitting;
        private static int _nudges;
        private static int _sampleLines;
        private static string _socketLine = "not started";
        private static string _nudgeLine = "not sent";
        private static long _lastDatagrams, _lastErrors;
        private static float _packetsPerSecond;
        private static DateTime _lastDataAt = DateTime.MinValue;

        private static FaceDriver _mirror, _firstPerson;
        private static readonly List<AvatarModel> Failed = new List<AvatarModel>();
        private static bool _fpHeadHidden;
        private static int _fpHiddenLines;

        // Incoming names, once each, per avatar file.
        private static AvatarAssets _namesFor;
        private static int _namesSeen;
        private static readonly HashSet<string> Reported = new HashSet<string>(StringComparer.Ordinal);
        private static readonly List<string> Lacking = new List<string>();
        private static readonly List<string> Others = new List<string>();
        private static int _binary, _used, _nameLines;
        private static int _withData;

        /// <summary>For Net/NetSync: the local face values (null while the socket is closed).</summary>
        public static FaceState LocalState => _bridge?.State;

        /// <summary>For Net/NetSync: datagrams the socket has received (0 while closed).</summary>
        public static long LocalDatagrams => _bridge?.Datagrams ?? 0;

        /// <summary>For Net/NetSync: the parameter names the worn avatar's face reads (mirror copy, else first person), or null.</summary>
        public static HashSet<string> LocalRead => (_mirror ?? _firstPerson)?.Read;

        public static string OverlayLine
        {
            get
            {
                var f = Settings.Current.Face;
                if (!f.On) return "Face: off (face = off in settings.txt)";
                if (_bridge == null) return _portTaken ? $"Face: port {f.Port} is taken by another program; retrying every {RetrySeconds:0} s" : $"Face: {_socketLine}";
                var d = _mirror ?? _firstPerson;
                var shapes = d != null ? $", {d.MappedShapes} of {d.ManifestShapes} shapes mapped" : "";
                if (_receiving) return $"Face: data arriving, {_packetsPerSecond:0} packets/s{shapes}";
                if (_everReceived) return $"Face: no data for {Ago()}{shapes}";
                return $"Face: listening on 127.0.0.1:{f.Port}, no data yet{shapes}";
            }
        }

        private static string Ago()
        {
            var s = _bridge?.State.SecondsSinceLastMessage ?? -1;
            return s < 0 ? "ever" : s < 120 ? $"{s:0} s" : $"{s / 60:0} min";
        }

        /// <summary>From OnUpdate: settings, the socket, and the once-a-second numbers.</summary>
        public static void Tick(float now)
        {
            if (_quitting) return;
            var settings = Settings.Current;
            if (!ReferenceEquals(settings, _seen))
            {
                _seen = settings;
                ApplySettings(settings.Face, now);
            }
            var f = settings.Face;
            if (f.On && _bridge == null && now >= _nextRetry) Open(f, now, quiet: _portTaken);
            if (now < _nextSecond) return;
            _nextSecond = now + 1f;
            OncePerSecond(f, now);
        }

        private static void ApplySettings(FaceSettings f, float now)
        {
            var before = _applied;
            _applied = f;
            if (!f.On) { Close("face = off"); return; }
            if (_bridge != null && before != null && (before.Port != f.Port || before.VrcftPort != f.VrcftPort))
            {
                Close($"the ports changed (face_port {before.Port} to {f.Port}, face_vrcft_port {before.VrcftPort} to {f.VrcftPort})");
                _nextRetry = 0f;
            }
            if (_bridge == null) { _portTaken = false; _nextRetry = 0f; }
            if (before != null && before.ForceRelevant != f.ForceRelevant) { _nudges = 0; _nextNudge = 0f; }
        }

        private static void Open(FaceSettings f, float now, bool quiet)
        {
            var bridge = new VrcftBridge(f.Port, f.VrcftPort);
            if (!bridge.Start(out var error, out var taken))
            {
                bridge.Dispose();
                _nextRetry = now + RetrySeconds;
                if (taken)
                {
                    _socketLine = $"127.0.0.1:{f.Port} is taken by another program (VRChat or the other game's mod?); face tracking is off until it is free, tried again every {RetrySeconds:0} s";
                    if (!quiet || !_portTaken) ModLog.Headline($"{ModLog.Stamp} face: {_socketLine} ({error}). Close the other program or set face_port and VRCFaceTracking's OSCOutPort to a free port.");
                    _portTaken = true;
                }
                else
                {
                    _socketLine = $"could not listen on 127.0.0.1:{f.Port}: {error}; tried again every {RetrySeconds:0} s";
                    if (!quiet) ModLog.Headline($"{ModLog.Stamp} face: {_socketLine}");
                    _portTaken = false;
                }
                return;
            }
            _bridge = bridge;
            if (_portTaken) ModLog.Headline($"{ModLog.Stamp} face: 127.0.0.1:{f.Port} is free now");
            _portTaken = false;
            _receiving = _everReceived = false;
            _lastDatagrams = _lastErrors = 0;
            _nudges = 0;
            _nextNudge = 0f;
            _socketLine = $"listening on 127.0.0.1:{f.Port} (loopback only, UDP)";
            ModLog.Headline($"{ModLog.Stamp} face: {_socketLine}. Point VRCFaceTracking at it: OSCAddress 127.0.0.1, OSCOutPort {f.Port}, " +
                            "in %AppData%\\VRCFaceTracking\\VRCFaceTracking\\ApplicationData\\LocalSettings.json. Nothing is sent to other players.");
        }

        private static void Close(string why)
        {
            if (_bridge == null) return;
            var b = _bridge;
            _bridge = null;
            try { b.Dispose(); } catch { }
            _receiving = false;
            _packetsPerSecond = 0f;
            _socketLine = $"closed: {why}";
            ModLog.Headline($"{ModLog.Stamp} face: socket on 127.0.0.1:{b.ListenPort} closed ({why}); {b.Datagrams} datagrams received while it was open");
        }

        private static void OncePerSecond(FaceSettings f, float now)
        {
            var b = _bridge;
            if (b == null) { _packetsPerSecond = 0f; return; }

            var datagrams = b.Datagrams;
            _packetsPerSecond = datagrams - _lastDatagrams;
            _lastDatagrams = datagrams;

            var age = b.State.SecondsSinceLastMessage;
            if (age >= 0) _lastDataAt = DateTime.Now.AddSeconds(-age);
            var receiving = age >= 0 && age < f.StaleSeconds;
            if (receiving != _receiving)
            {
                _receiving = receiving;
                if (receiving)
                    ModLog.Headline($"{ModLog.Stamp} face: data {(_everReceived ? "arriving again" : "arriving")}, {_packetsPerSecond:0} packets/s, {b.State.Count} parameters seen so far");
                else
                    ModLog.Headline($"{ModLog.Stamp} face: no data for {f.StaleSeconds:0.#} s; the face eases back to rest");
                _everReceived |= receiving;
                _nextSummary = now + 30f;
            }
            if (_receiving && now >= _nextSummary)
            {
                _nextSummary = now + 30f;
                ModLog.Line($"- {ModLog.Stamp} face: {_packetsPerSecond:0} packets/s, {b.State.Count} parameters, {_withData} of {(_mirror ?? _firstPerson)?.MappedShapes ?? 0} mapped shapes have data, " +
                            $"{b.EmptyDatagrams} datagrams without a readable message, mirror {(_mirror != null ? "driven" : "none")}, first person {(_firstPerson == null ? "none" : _fpHeadHidden ? "head hidden, not driven" : "driven")}");
            }

            while (_sampleLines < 5 && b.Samples.TryDequeue(out var sample))
            {
                _sampleLines++;
                ModLog.Line($"- {ModLog.Stamp} face: a datagram that set no value ({_sampleLines} of at most 5 shown): {sample}");
            }

            var errors = b.Errors;
            if (errors != _lastErrors)
            {
                ModLog.Line($"- {ModLog.Stamp} face: {errors - _lastErrors} receive errors in the last second ({errors} in all), last: {b.LastError}");
                _lastErrors = errors;
            }

            // forceRelevant: every 5 s until data arrives, then every 30 s in case VRCFaceTracking
            // restarts and forgets. One datagram to 127.0.0.1:face_vrcft_port each time.
            if (f.ForceRelevant && now >= _nextNudge)
            {
                _nextNudge = now + (_everReceived ? 30f : 5f);
                var error = b.SendForceRelevant();
                _nudgeLine = error == null ? $"forceRelevant sent to 127.0.0.1:{b.VrcftPort} at {DateTime.Now:HH:mm:ss}" : $"forceRelevant to 127.0.0.1:{b.VrcftPort} failed: {error}";
                // VRCFaceTracking's own settings file names the port it listens on. When that is
                // not face_vrcft_port, the message goes there too, or it would never arrive.
                var own = VrcftOwnInPort();
                if (own > 0 && own != b.VrcftPort)
                {
                    var ownError = b.SendForceRelevant(own);
                    _nudgeLine += ownError == null
                        ? $"; also to 127.0.0.1:{own}, the OSCInPort in VRCFaceTracking's LocalSettings.json"
                        : $"; to 127.0.0.1:{own} (the OSCInPort in VRCFaceTracking's LocalSettings.json) failed: {ownError}";
                    error ??= ownError;
                }
                if (_nudges++ == 0 || error != null && _nudges < 4) ModLog.Line($"- {ModLog.Stamp} face: {_nudgeLine} (repeated every 5 s until data arrives, then every 30 s; not logged again)");
            }

            ScanNames(b.State);
        }

        /// <summary>
        /// The OSCInPort in %AppData%\VRCFaceTracking\VRCFaceTracking\ApplicationData\LocalSettings.json,
        /// or 0 when the file or the key cannot be read. Read again on every call (every 5 to
        /// 30 s), so a port changed in VRCFaceTracking is followed.
        /// </summary>
        private static int VrcftOwnInPort()
        {
            try
            {
                var path = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "VRCFaceTracking", "VRCFaceTracking", "ApplicationData", "LocalSettings.json");
                if (!System.IO.File.Exists(path)) return 0;
                var m = System.Text.RegularExpressions.Regex.Match(System.IO.File.ReadAllText(path), "\"OSCInPort\"\\s*:\\s*\"?(\\d{1,5})");
                return m.Success && int.TryParse(m.Groups[1].Value, out var port) && port >= 1 && port <= 65535 ? port : 0;
            }
            catch { return 0; }
        }

        /// <summary>Logs, once each, every incoming face parameter no shape or eye bone of the avatar reads.</summary>
        private static void ScanNames(FaceState state)
        {
            var d = _mirror ?? _firstPerson;
            if (d == null) return;
            if (!ReferenceEquals(_namesFor, d.Model.Assets))
            {
                _namesFor = d.Model.Assets;
                Reported.Clear(); Lacking.Clear(); Others.Clear();
                _binary = _used = _namesSeen = 0;
            }
            _withData = 0;
            foreach (var ue in d.MappedNames) if (FaceParams.TryRead(state, ue, Settings.Current.Face.EyelidOpen, out _)) _withData++;
            if (state.Count == _namesSeen) return;
            _namesSeen = state.Count;
            foreach (var address in state.Names())
            {
                if (!Reported.Add(address)) continue;
                var kind = FaceParams.Classify(address, d.Read, out var name);
                switch (kind)
                {
                    case FaceParams.Kind.Used: _used++; break;
                    case FaceParams.Kind.Binary: _binary++; break;
                    case FaceParams.Kind.Lacking:
                        if (Lacking.Contains(name)) break;
                        Lacking.Add(name);
                        if (_nameLines++ < MaxNameLines)
                            ModLog.Line($"- {ModLog.Stamp} face: `{name}` arrives (`{address}`), and the avatar `{d.Model.Assets.Name}` has no shape or eye bone that reads it");
                        break;
                    default:
                        Others.Add(address);
                        if (_nameLines++ < MaxNameLines)
                            ModLog.Line($"- {ModLog.Stamp} face: `{address}` arrives and is not a face shape; ignored");
                        break;
                }
            }
        }

        /// <summary>From OnLateUpdate, after the mirror and first-person avatars are posed.</summary>
        public static void Drive()
        {
            if (_quitting) return;
            var f = Settings.Current.Face;
            var state = _bridge?.State;
            var age = state?.SecondsSinceLastMessage ?? -1;
            var tracking = f.On && state != null && age >= 0 && age < f.StaleSeconds;
            var dt = Time.deltaTime;

            try
            {
                var inst = Bodies.Local?.Avatar;
                var model = inst?.Model;
                _mirror = Keep(_mirror, model, "mirror", f.On);
                if (_mirror != null && inst.Shown) _mirror.Apply(state, f, dt, tracking);
            }
            catch (Exception e) { ModLog.Fail("face: the mirror avatar", e); if (_mirror != null) Failed.Add(_mirror.Model); _mirror = null; }

            try
            {
                var model = FirstPerson.Model;
                _firstPerson = Keep(_firstPerson, model, "first person", f.On);
                if (_firstPerson != null && FirstPerson.Shown)
                {
                    var hidden = _firstPerson.HeadHidden();
                    if (hidden != _fpHeadHidden && _fpHiddenLines++ < 20)
                        ModLog.Line($"- {ModLog.Stamp} face: first-person head {(hidden ? "hidden; its face is not written" : "shown; its face is driven")}");
                    _fpHeadHidden = hidden;
                    if (!hidden) _firstPerson.Apply(state, f, dt, tracking);
                }
            }
            catch (Exception e) { ModLog.Fail("face: the first-person avatar", e); if (_firstPerson != null) Failed.Add(_firstPerson.Model); _firstPerson = null; }
        }

        private static FaceDriver Keep(FaceDriver current, AvatarModel model, string label, bool on)
        {
            if (model == null || !model.Alive) return null;
            if (current != null && ReferenceEquals(current.Model, model)) return current;
            if (!on || Failed.Contains(model)) return null;
            Failed.RemoveAll(m => m == null || !m.Alive);
            FaceDriver d;
            try { d = FaceDriver.Build(model, label); }
            catch { Failed.Add(model); throw; }
            ModLog.Headline($"{ModLog.Stamp} face ({label}) for `{model.Assets.Name}`: {d.Summary}; {d.EyeLine}");
            foreach (var l in d.Lines) ModLog.Line(l.StartsWith("  ") ? l : "- " + l);
            return d;
        }

        public static void Shutdown(string why)
        {
            _quitting = true;
            Close(why);
        }

        public static string Describe()
        {
            var f = Settings.Current.Face;
            var sb = new StringBuilder();
            sb.AppendLine($"- setting: face = {(f.On ? "on" : "off")}; socket: {(_bridge != null ? $"listening on 127.0.0.1:{_bridge.ListenPort}" : _socketLine)}");
            if (_bridge != null)
            {
                var b = _bridge;
                sb.AppendLine($"- data: {(_receiving ? "arriving" : _everReceived ? $"stopped ({Ago()} ago)" : "none yet")}, {_packetsPerSecond:0} packets/s, {b.Datagrams} datagrams in all " +
                              $"({b.EmptyDatagrams} without a readable message, {b.Errors} receive errors), {b.State.Count} parameters seen");
                sb.AppendLine($"- last data at: {(_lastDataAt == DateTime.MinValue ? "never" : _lastDataAt.ToString("HH:mm:ss"))}");
                sb.AppendLine($"- {_nudgeLine}");
            }
            var d = _mirror ?? _firstPerson;
            if (d == null) sb.AppendLine("- avatar: no face driver yet (no avatar shown, or face = off)");
            else
            {
                sb.AppendLine($"- shapes: {d.Summary}; {_withData} of {d.MappedShapes} have data now");
                sb.AppendLine($"- eyes: {d.EyeLine}");
            }
            sb.AppendLine($"- mirror instance: {(_mirror != null ? "driven while shown" : "none")}; first-person instance: {(_firstPerson == null ? "none" : _fpHeadHidden ? "head hidden, its face is not written" : "driven")}");
            if (_namesFor != null)
            {
                sb.AppendLine($"- incoming parameters: {_used} read by the avatar, {Lacking.Count} face parameters the avatar does not read, {_binary} binary bits (never read), {Others.Count} others");
                if (Lacking.Count > 0) sb.AppendLine($"  - not read: {string.Join(", ", Lacking)}");
            }
            return sb.ToString();
        }
    }
}
