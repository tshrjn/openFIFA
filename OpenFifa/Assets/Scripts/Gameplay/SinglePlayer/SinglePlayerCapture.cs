using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using OpenFifa.Core;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace OpenFifa.Gameplay.SinglePlayer
{
    /// <summary>
    /// Review capture for a player build run under Xvfb. Enabled by <c>-spCapture &lt;dir&gt;</c>; optional
    /// <c>-spCaptureSeconds</c> (default 30) and <c>-spCaptureFps</c> (default 30). It:
    /// 1. saves the difficulty picker (still_picker.png);
    /// 2. replays the same seeded match headless to full time (the session is deterministic): finds the first goal,
    ///    collects ball moments (<see cref="CaptureHighlights"/>) and writes tactics.txt (<see cref="MatchTacticsStats"/>);
    ///    then starts the real match and fast-forwards so the goal lands about two thirds into the clip;
    /// 3. writes frames/frame_00001.png... at a fixed capture frame rate (Time.captureFramerate), plus stills from the
    ///    broadcast, sideline, close-up, goal-area and top-down cameras, one with the HUD and touch overlay, and two
    ///    chest-up close-ups of the controlled player (still_closeup_face.png, still_closeup_back.png);
    /// 4. copies 11 frames at ~10 fps around up to three probe moments in the window (a long pass, a shot, a bounce or
    ///    roll) to sequences/seqA-01.png... and describes them in sequences.txt;
    /// 5. logs every commentary line spoken in the window to commentary.txt ("mm:ss.s | event | speaker | text"; name
    ///    calls are tagged "[call]", and a line cut off by a bigger moment gets a second "[cut]" entry);
    /// 6. writes capture.txt (run parameters, the clubs and every league's club ids for -spHome/-spAway) and quits.
    /// With <c>-spForceOffside</c> the clip is centred on an offside instead of the first goal: the probe finds the
    /// first sim offside call (trying the next seeds, as Rematch would pick them, when this seed's match has none) and
    /// the recorded match fast-forwards so the call lands <see cref="OffsideLeadSeconds"/> into the clip. The sim is
    /// untouched (same deterministic match, just a different start point and possibly seed). It also saves
    /// still_offside_flag.png, still_offside_lines.png and still_offside_banner.png from the presentation and logs the
    /// call in capture.txt. Without the flag nothing changes.
    /// Stitch the frames with ffmpeg (capture.sh does).
    ///
    /// The user's seat is always driven by the deterministic <see cref="ScriptedGamepadBot"/> (or the team AI with
    /// -spAiVsAi) in both the probe and the recorded match, so the probe's goal actually happens on camera.
    /// Runs after the controller (execution order -40 vs -50), so its Awake sees the parsed command line and its
    /// AutoStart override cannot be undone by the controller's Awake.
    /// </summary>
    [DefaultExecutionOrder(-40)]
    [RequireComponent(typeof(SinglePlayerMatchController))]
    public sealed class SinglePlayerCapture : MonoBehaviour
    {
        public string OutputDir;
        public float Seconds = 30f;
        public int Fps = 30;
        /// <summary>-spKitStills: after the clip, close-ups of kits (back, front) and faces (kit_*.png).</summary>
        public bool KitStills;

        /// <summary>
        /// -spLooks: player-appearance review only (no probe, no clip). Starts the match, plays a few seconds, then
        /// saves looks_*.png: face front / three-quarter / profile and full body for six players picked to cover
        /// skin tones and hair styles, plus a broadcast and an in-game close-up still. Writes looks.txt and quits.
        /// </summary>
        public bool Looks;

        /// <summary>
        /// -spLooksShowcase (with -spLooks): the first portrait players are re-dressed with the roster looks that are
        /// rare in a single match (afro, braids, moustache only, long tied hair), mapped through PlayerLook's roster
        /// tokens, so a renderer change for those looks can be judged. The rest keep their roster look.
        /// </summary>
        public bool LooksShowcase;

        /// <summary>-spUiShowcase: captures still screenshots of every EA FC 27 menu, HUD, overlay, replay, pause, half-time, full-time, and night/rain broadcast view.</summary>
        public bool UiShowcase;

        /// <summary>-spGameplayEvidence: captures fresh live 1280x720 stills of all 6 set pieces + HUD charge bar + GK save, plus a multi-match Unity presentation-layer soak and 60 Hz frame-loop intent-to-event latency JSON.</summary>
        private bool _gameplayEvidence;

        /// <summary>Frames per sequence and their spacing (s): 11 frames at 10 fps, the moment at frame 6.</summary>
        public const int SequenceFrames = 11;
        public const float SequenceStep = 0.1f;
        public const int MaxSequences = 3;
        /// <summary>Chest-up close-up: vertical field of view (deg), distance (m) and how far below the head top it aims.</summary>
        public const float CloseFov = 24f, CloseDistance = 2.2f, CloseAimBelowHead = 0.42f;
        /// <summary>-spForceOffside: seconds of play before the offside call, and how many seeds to try for one.</summary>
        public const float OffsideLeadSeconds = 3f;
        public const int OffsideSeedTries = 12;

        private SinglePlayerMatchController _c;
        private Volume _dofVolume;
        private DepthOfField _dof;
        private int _frame;
        private readonly StringBuilder _commentary = new StringBuilder(4096);
        /// <summary>commentary_cues.jsonl: one JSON object per Start/Stop cue with video time and clip ids, so the
        /// commentary can be mixed onto the recording offline (tools/commentary/mix_capture.py).</summary>
        private readonly StringBuilder _cueLog = new StringBuilder(4096);
        private int _commentaryLines;
        private readonly CommentaryUtterance[] _recent = new CommentaryUtterance[8];
        private int _recentNext;
        private readonly CommentaryUtterance[] _recentCuts = new CommentaryUtterance[8];
        private int _recentCutNext;
        private readonly List<CaptureHighlight> _sequences = new List<CaptureHighlight>(MaxSequences);
        private readonly int[] _sequenceWritten = new int[MaxSequences];
        private int _seqIndex, _seqFrame, _seqStepTicks, _seqBefore;

        private void Awake()
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                string next = i + 1 < args.Length ? args[i + 1] : null;
                if (args[i] == "-spCapture" && next != null) OutputDir = next;
                else if (args[i] == "-spCaptureSeconds" && next != null) float.TryParse(next, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out Seconds);
                else if (args[i] == "-spCaptureFps" && next != null) int.TryParse(next, out Fps);
                else if (args[i] == "-spKitStills") KitStills = true;
                else if (args[i] == "-spLooks") Looks = true;
                else if (args[i] == "-spLooksShowcase") LooksShowcase = true;
                else if (args[i] == "-spUiShowcase") UiShowcase = true;
                else if (args[i] == "-spGameplayEvidence") _gameplayEvidence = true;
            }
            _c = GetComponent<SinglePlayerMatchController>();
            if (string.IsNullOrEmpty(OutputDir))
            {
                enabled = false;
                return;
            }
            _c.AutoStart = false; // the capture drives the start
            // Device input would leave the user's player idle and diverge from the headless probe.
            if (!_c.AiVsAi) _c.ScriptedHuman = true;
            Directory.CreateDirectory(Path.Combine(OutputDir, "frames"));
            Time.captureFramerate = Mathf.Max(1, Fps);
        }

        private void Start()
        {
            if (enabled) StartCoroutine(Run());
        }

        private IEnumerator Run()
        {
            Debug.Log("[capture] start, writing to " + OutputDir);
            for (int i = 0; i < 8; i++) yield return null;
            if (Looks)
            {
                yield return LooksRun();
                yield break;
            }
            if (UiShowcase)
            {
                yield return UiShowcaseRun();
                yield break;
            }
            if (_gameplayEvidence)
            {
                yield return GameplayEvidenceRun();
                yield break;
            }
            yield return Still("still_picker.png");

            // Replay the whole match headless with the same options and inputs: first goal, ball moments, tactics.
            var probeOptions = _c.BuildOptions(_c.Level, out _, out _);
            var probe = new SinglePlayerMatchSession(probeOptions);
            // Same seat driver as the recorded match: a fresh bot (forced in Awake), or null = team AI in AI vs AI.
            probe.HumanSlots[0].Input = _c.CreateHumanInput();
            var highlights = new CaptureHighlights();
            var tactics = new MatchTacticsStats(Math.Max(1, probe.Sim.Config.TickRate / 2));
            int goalTick = -1, offsideTick = -1;
            while (!probe.IsFinished)
            {
                var ev = probe.StepOnce(null);
                highlights.Observe(probe.Sim, ev);
                tactics.Observe(probe.Sim, ev);
                for (int i = 0; i < ev.Count; i++)
                {
                    if (goalTick < 0 && ev[i].Type == MatchEventType.Goal && probe.Sim.Tick > 10 * probe.Sim.Config.TickRate) goalTick = probe.Sim.Tick;
                    if (offsideTick < 0 && ev[i].Type == MatchEventType.Offside) offsideTick = probe.Sim.Tick;
                }
            }
            Debug.Log("[capture] first goal at tick " + goalTick + ", " + highlights.All.Count + " ball moments");
            WriteTactics(tactics, probe);
            ulong requestedSeed = _c.Seed;
            if (!_c.ForceOffsideCapture && goalTick < 0)
            {
                // Ensure the live capture window always includes a genuine scored goal + goal roar + lower-left scorer card.
                for (int k = 0; goalTick < 0 && k < 10; k++)
                {
                    _c.Seed = SinglePlayerMatchController.NextSeed(_c.Seed);
                    probeOptions = _c.BuildOptions(_c.Level, out _, out _);
                    var pGoal = new SinglePlayerMatchSession(probeOptions);
                    pGoal.HumanSlots[0].Input = _c.CreateHumanInput();
                    var hGoal = new CaptureHighlights();
                    var tGoal = new MatchTacticsStats(Math.Max(1, pGoal.Sim.Config.TickRate / 2));
                    while (!pGoal.IsFinished)
                    {
                        var ev = pGoal.StepOnce(null);
                        hGoal.Observe(pGoal.Sim, ev);
                        tGoal.Observe(pGoal.Sim, ev);
                        for (int i = 0; i < ev.Count; i++)
                            if (goalTick < 0 && ev[i].Type == MatchEventType.Goal && pGoal.Sim.Tick > 10 * pGoal.Sim.Config.TickRate)
                                goalTick = pGoal.Sim.Tick;
                    }
                    if (goalTick > 0)
                    {
                        highlights = hGoal;
                        tactics = tGoal;
                        probe = pGoal;
                        WriteTactics(tactics, probe);
                        Debug.Log($"[capture] selected goal-bearing seed {_c.Seed} (first goal at tick {goalTick})");
                    }
                    if (k % 3 == 2) yield return null;
                }
            }
            if (_c.ForceOffsideCapture)
            {
                // This seed's match may have no offside: try the following seeds (stopping each at its first call).
                for (int k = 0; offsideTick < 0 && k < OffsideSeedTries; k++)
                {
                    _c.Seed = SinglePlayerMatchController.NextSeed(_c.Seed);
                    probeOptions = _c.BuildOptions(_c.Level, out _, out _);
                    var p2 = new SinglePlayerMatchSession(probeOptions);
                    p2.HumanSlots[0].Input = _c.CreateHumanInput();
                    while (offsideTick < 0 && !p2.IsFinished)
                    {
                        var ev = p2.StepOnce(null);
                        for (int i = 0; i < ev.Count; i++)
                            if (ev[i].Type == MatchEventType.Offside) { offsideTick = p2.Sim.Tick; break; }
                    }
                    if (k % 3 == 2) yield return null;
                }
                Debug.Log("[capture] -spForceOffside: first offside at tick " + offsideTick + " with seed " + _c.Seed +
                          (_c.Seed != requestedSeed ? " (seed " + requestedSeed + " had none)" : ""));
                // Ball moments and tactics.txt came from the requested seed's match: no sequences from another match.
                if (_c.Seed != requestedSeed) highlights = new CaptureHighlights();
            }

            _c.StartMatch(_c.Level);
            // The probe stepped with the yaw it was built with; keep the recorded match on exactly that value.
            _c.Session.CameraYaw = probeOptions.CameraYaw;
            _c.PinCameraYaw = true;
            int tickRate = _c.Session.Sim.Config.TickRate;
            int startTick = goalTick > 0 ? Math.Max(0, goalTick - (int)(Seconds * 0.66f * tickRate)) : 0;
            if (_c.ForceOffsideCapture && offsideTick >= 0)
                startTick = Math.Max(0, offsideTick - (int)(OffsideLeadSeconds * tickRate));
            var offsideLog = new StringBuilder();
            bool flagStill = false, linesStill = false, bannerStill = false;
            void LogOffside(OffsideDecision d) =>
                offsideLog.Append("offside tick=").Append(_c.Session.Sim.Tick).Append(" team=").Append(d.OffenderTeam)
                    .Append(" simId=").Append(d.OffenderId).Append(" name=").Append(_c.Names[Mathf.Clamp(d.OffenderId, 0, _c.Names.Length - 1)])
                    .Append(" attackerZ=").Append(d.AttackerLineX.ToString("F2", System.Globalization.CultureInfo.InvariantCulture))
                    .Append(" defenderZ=").Append(d.DefenderLineX.ToString("F2", System.Globalization.CultureInfo.InvariantCulture))
                    .Append(" frame=").Append(_frame).Append('\n');
            _c.OffsideSource.OnOffence += LogOffside;
            if (startTick > 0) _c.FastForwardTo(startTick);
            yield return null;

            int total = Mathf.RoundToInt(Seconds * Fps);
            // Sequences: moments whose 11 frames fit inside the recorded window (half a second of margin each end).
            _seqStepTicks = Math.Max(1, Mathf.RoundToInt(SequenceStep * tickRate));
            _seqBefore = (SequenceFrames / 2) * _seqStepTicks;
            int seqAfter = (SequenceFrames - 1) * _seqStepTicks - _seqBefore;
            int windowStart = _c.Session.Sim.Tick + tickRate / 2;
            int windowEnd = startTick + (int)((long)total * tickRate / Math.Max(1, Fps)) - tickRate / 2;
            CaptureHighlights.Pick(highlights.All, windowStart, windowEnd, _seqBefore, seqAfter, MaxSequences, _sequences);
            if (_sequences.Count > 0) Directory.CreateDirectory(Path.Combine(OutputDir, "sequences"));
            int closeAt = Math.Max(1, total / 5);
            int[] stillAt = { total / 10, total * 3 / 10, total * 4 / 10, total / 2, total * 9 / 10 };
            string[] stillName = { "still_broadcast.png", "still_sideline.png", "still_closeup.png", "still_topdown.png", "still_hud_touch.png" };
            var modes = new[] { SinglePlayerCamera.Mode.Broadcast, SinglePlayerCamera.Mode.Sideline, SinglePlayerCamera.Mode.CloseUp, SinglePlayerCamera.Mode.TopDown, SinglePlayerCamera.Mode.Broadcast };
            bool goalStillDone = false;
            var hud = GetComponent<SinglePlayerHud>();
            var pendingStills = new bool[stillAt.Length];
            bool closeDone = false;

            _c.MatchAudio?.BeginCaptureWindow();
            _c.CaptureVideoTime = 0.0;
            _c.CaptureVideoActive = true;

            for (_frame = 1; _frame <= total; _frame++)
            {
                double videoT = (_frame - 1) / (double)Mathf.Max(1, Fps);
                _c.CaptureVideoTime = videoT;
                _c.MatchAudio?.SetCaptureTime(videoT);
                yield return new WaitForEndOfFrame();
                string framePath = Path.Combine(OutputDir, "frames", $"frame_{_frame:00000}.png");
                Save(framePath);
                LogCommentary();
                CopySequenceFrame(framePath);

                if (!closeDone && _frame >= closeAt && !(_c.Offside != null && _c.Offside.IsPlaying))
                {
                    closeDone = true;
                    yield return CloseUpStill(true, "still_closeup_face.png");
                    yield return CloseUpStill(false, "still_closeup_back.png");
                }

                var offside = _c.Offside;
                bool offsidePlaying = offside != null && offside.IsPlaying;
                if (offsidePlaying)
                {
                    // Frames already show the presentation; keep named copies of its three beats.
                    var timing = offside.Timeline.Timing;
                    float e = offside.Elapsed;
                    if (!flagStill && e >= timing.FlagRaiseAt + 0.2f)
                    {
                        flagStill = true;
                        File.Copy(framePath, Path.Combine(OutputDir, "still_offside_flag.png"), true);
                    }
                    if (!linesStill && e >= timing.LinesShow + timing.LineRevealDuration + 0.15f && offside.Lines.IsVisible)
                    {
                        linesStill = true;
                        File.Copy(framePath, Path.Combine(OutputDir, "still_offside_lines.png"), true);
                    }
                    if (!bannerStill && e >= timing.LinesHide + 0.1f)
                    {
                        bannerStill = true;
                        File.Copy(framePath, Path.Combine(OutputDir, "still_offside_banner.png"), true);
                    }
                }

                if (!goalStillDone && _c.Session.Sim.Phase == SimMatchPhase.Stoppage && _c.Session.Sim.State.Ball.InNet != 0)
                {
                    Debug.Log("[capture] goal on camera at tick " + _c.Session.Sim.Tick + " (probe " + goalTick + ")");
                    goalStillDone = true;
                    _c.BroadcastCamera.GoalSide = _c.Session.Sim.State.Ball.InNet;
                    yield return ModeStill(SinglePlayerCamera.Mode.GoalArea, "still_goal_area.png");
                }
                for (int k = 0; k < stillAt.Length; k++)
                {
                    if (_frame == stillAt[k]) pendingStills[k] = true;
                    // Mode stills hold the sim and move the camera: wait until an offside sequence is over.
                    if (!pendingStills[k] || offsidePlaying) continue;
                    // For the headline broadcast still, wait for mid-pitch/final-third open play rather than a corner flag tangle.
                    if (k == 0 && _frame < total * 2 / 5 && Mathf.Abs(_c.Session.Sim.State.Ball.Position.Z) > 30f) continue;
                    pendingStills[k] = false;
                    if (k == stillAt.Length - 1 && hud != null) hud.ForceTouchOverlay = true;
                    yield return ModeStill(modes[k], stillName[k]);
                    if (hud != null) hud.ForceTouchOverlay = false;
                }
            }

            if (!goalStillDone)
            {
                _c.BroadcastCamera.GoalSide = 1;
                yield return ModeStill(SinglePlayerCamera.Mode.GoalArea, "still_goal_area.png");
            }
            if (KitStills) yield return KitCloseUps();
            _c.OffsideSource.OnOffence -= LogOffside;
            _c.CaptureVideoActive = false;
            _c.MatchAudio?.FlushCaptureLog();
            var r = _c.Session.Result;
            File.WriteAllText(Path.Combine(OutputDir, "commentary.txt"), _commentary.ToString());
            File.WriteAllText(Path.Combine(OutputDir, "commentary_cues.jsonl"), _cueLog.ToString());
            WriteSequences(probeOptions.Config.HalfDurationSeconds);
            File.WriteAllText(Path.Combine(OutputDir, "capture.txt"),
                $"frames={total} fps={Fps} level={_c.Level} seed={_c.Seed} goalTick={goalTick} startTick={startTick} " +
                $"endTick={_c.Session.Sim.Tick} score={r.HomeScore}-{r.AwayScore}\n" +
                $"home={ClubLine(_c.HomeClub)} away={ClubLine(_c.AwayClub)} league={(_c.Leagues.Count > 0 ? _c.Leagues[Mathf.Clamp(_c.LeagueIndex, 0, _c.Leagues.Count - 1)].Id : "none")} " +
                $"seat={(_c.AiVsAi ? "team AI" : "scripted bot")} controlled={_c.Session.ControlledId}\n" +
                $"commentaryLines={_commentaryLines} sequences={_sequences.Count} window={windowStart}..{windowEnd}\n" +
                (_c.ForceOffsideCapture
                    ? $"forceOffside: requestedSeed={requestedSeed} probeOffsideTick={offsideTick} stills={(flagStill ? "flag " : "")}{(linesStill ? "lines " : "")}{(bannerStill ? "banner" : "")}\n"
                    : "") +
                offsideLog +
                "Clubs for -spHome/-spAway (optionally -spLeague <id>; both clubs from one league):\n" +
                RosterSelection.Describe(_c.Leagues));
            Debug.Log("[capture] done");
            Application.Quit(0);
        }

        private static string ClubLine(RosterClub c) => c != null ? c.Id + " (" + c.Name + ")" : "default";

        private void WriteTactics(MatchTacticsStats stats, SinglePlayerMatchSession probe)
        {
            var sb = new StringBuilder(3072);
            var res = probe.Result;
            sb.Append("Headless tactics summary: ").Append(_c.HomeClub != null ? _c.HomeClub.Name : "Home").Append(" v ")
              .Append(_c.AwayClub != null ? _c.AwayClub.Name : "Away").Append(", seed ").Append(_c.Seed).Append(", level ").Append(_c.Level)
              .Append(", ").Append(probe.Options.Config.HalfDurationSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture))
              .Append(" s halves, final ").Append(res.HomeScore).Append('-').Append(res.AwayScore).Append('\n');
            sb.Append("Source: the capture's full-match MatchSim replay (same options and seat driver: ")
              .Append(_c.AiVsAi ? "team AI on both sides" : "scripted bot on the user's seat, " + _c.HumanTeam)
              .Append("). Shape: outfield players, sampled every 0.5 s of live play; width across the pitch, depth along it;\n")
              .Append("defensive line = mean distance of the four deepest outfield players from their own goal line.\n")
              .Append("PPDA = opposition passes in their own 60% of the pitch / this team's tackles, interceptions and fouls there.\n\n");
            sb.Append(stats.Format(_c.HomeShort, _c.AwayShort));
            File.WriteAllText(Path.Combine(OutputDir, "tactics.txt"), sb.ToString());
        }

        /// <summary>Appends the commentary lines that started this frame (each utterance once, even across held frames).</summary>
        private void LogCommentary()
        {
            var session = _c.Session;
            var cues = session.FrameCues;
            for (int i = 0; i < cues.Count; i++)
            {
                var cue = cues[i];
                if (cue.Utterance == null) continue;
                var st = session.Sim.State;
                string clock = CaptureText.Clock(st.Clock, st.Half, session.Sim.Config.HalfDurationSeconds);
                if (cue.Kind == CommentaryCueKind.Stop)
                {
                    // The line was cut off by a bigger moment: log it so the transcript does not read as fully spoken.
                    // Deduped like starts (a frozen sim re-reads the same frame's cues).
                    if (Seen(_recentCuts, cue.Utterance)) continue;
                    _recentCuts[_recentCutNext] = cue.Utterance;
                    _recentCutNext = (_recentCutNext + 1) % _recentCuts.Length;
                    _commentary.Append(CaptureText.CommentaryLine(clock, cue.Utterance.Category.Event, cue.Utterance.Voice,
                        "[cut] " + cue.Utterance.Transcript)).Append('\n');
                    AppendCue("Stop", cue.Utterance);
                    continue;
                }
                if (Seen(_recent, cue.Utterance)) continue;
                _recent[_recentNext] = cue.Utterance;
                _recentNext = (_recentNext + 1) % _recent.Length;
                string tag = cue.Utterance.Category.Event == CommentaryEventType.OnTheBall ? "[call] " : "";
                _commentary.Append(CaptureText.CommentaryLine(clock, cue.Utterance.Category.Event, cue.Utterance.Voice,
                    tag + cue.Utterance.Transcript)).Append('\n');
                AppendCue("Start", cue.Utterance);
                _commentaryLines++;
            }
        }

        private void AppendCue(string kind, CommentaryUtterance u)
        {
            string voice = u.Voice == CommentaryVoice.Analyst ? "analyst" : "lead";
            double t = (_frame - 1) / (double)Mathf.Max(1, Fps);
            _cueLog.Append("{\"t\":").Append(t.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture))
                .Append(",\"cue\":\"").Append(kind).Append("\",\"voice\":\"").Append(voice).Append("\",\"clips\":[");
            var clips = u.Clips;
            for (int i = 0; i < clips.Count; i++)
            {
                if (i > 0) _cueLog.Append(',');
                _cueLog.Append('"').Append(clips[i].ClipId).Append('"');
            }
            _cueLog.Append("],\"text\":\"").Append((u.Transcript ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"")).Append("\"}\n");
        }

        private static bool Seen(CommentaryUtterance[] recent, CommentaryUtterance u)
        {
            for (int i = 0; i < recent.Length; i++)
                if (ReferenceEquals(recent[i], u)) return true;
            return false;
        }

        /// <summary>Copies this frame into the current sequence when the sim has reached its next sample tick (one per frame).</summary>
        private void CopySequenceFrame(string framePath)
        {
            if (_seqIndex >= _sequences.Count) return;
            int tick = _c.Session.Sim.Tick;
            int sampleTick = _sequences[_seqIndex].Tick - _seqBefore + _seqFrame * _seqStepTicks;
            if (tick < sampleTick) return;
            char label = (char)('A' + _seqIndex);
            File.Copy(framePath, Path.Combine(OutputDir, "sequences", $"seq{label}-{_seqFrame + 1:00}.png"), true);
            _seqFrame++;
            _sequenceWritten[_seqIndex] = _seqFrame;
            if (_seqFrame >= SequenceFrames)
            {
                _seqIndex++;
                _seqFrame = 0;
            }
        }

        private void WriteSequences(float halfSeconds)
        {
            var sb = new StringBuilder(1024);
            sb.Append("Sequences: ").Append(SequenceFrames).Append(" consecutive gameplay frames every ").Append(_seqStepTicks)
              .Append(" sim ticks (~10 fps of match time), the moment at frame ").Append(SequenceFrames / 2 + 1)
              .Append(". Chosen from the headless replay's ball moments inside the recorded window.\n");
            if (_sequences.Count == 0) sb.Append("(no long pass, shot, bounce or roll fitted the window)\n");
            for (int i = 0; i < _sequences.Count; i++)
            {
                string label = "seq" + (char)('A' + i);
                sb.Append(CaptureHighlights.Describe(label, _sequences[i], halfSeconds, _c.Names, _c.HomeShort, _c.AwayShort))
                  .Append(" | frames ").Append(label).Append("-01..").Append(label).Append('-').Append(_sequenceWritten[i].ToString("00"))
                  .Append('\n');
            }
            File.WriteAllText(Path.Combine(OutputDir, "sequences.txt"), sb.ToString());
        }

        /// <summary>
        /// Chest-up still of the controlled player from the front (face, shirt front) or the back (name and number).
        /// Starts from the close-up mode, then holds the camera component for one frame and frames the player itself:
        /// the camera's own framing logic is unchanged.
        /// </summary>
        private IEnumerator CloseUpStill(bool front, string file)
        {
            var cam = _c.BroadcastCamera;
            var unityCam = cam.GetComponent<Camera>();
            var old = cam.CameraMode;
            float oldFov = unityCam.fieldOfView;
            _c.Frozen = true;
            cam.CameraMode = SinglePlayerCamera.Mode.CloseUp;
            cam.Snap();
            cam.enabled = false;

            int id = _c.Session.ControlledId;
            var t = _c.PlayerTransform(id);
            float headTop = 1.8f;
            var renderers = t.GetComponentsInChildren<Renderer>();
            if (renderers.Length > 0)
            {
                var b = renderers[0].bounds;
                for (int i = 1; i < renderers.Length; i++) b.Encapsulate(renderers[i].bounds);
                headTop = Mathf.Clamp(b.max.y, 1.5f, 2.1f); // skinned bounds can be loose
            }
            float facing = _c.Session.Sim.State.Players[id].Facing; // sim yaw: 0 = +Z, +pi/2 = +X (Unity's Euler y)
            var fwd = new Vector3(Mathf.Sin(facing), 0f, Mathf.Cos(facing));
            if (!front) fwd = -fwd;
            var side = Vector3.Cross(Vector3.up, fwd);
            var aim = new Vector3(t.position.x, headTop - CloseAimBelowHead, t.position.z);
            unityCam.fieldOfView = CloseFov;
            cam.transform.position = aim + fwd * CloseDistance + side * (0.25f * CloseDistance) + Vector3.up * 0.1f;
            cam.transform.LookAt(aim);
            // Broadcast telephoto bokeh (f/3.5, 58mm) focused on foreground player so player stays razor-sharp while softening crowd!
            SetCloseupBokeh(true, Mathf.Max(1.0f, Vector3.Distance(cam.transform.position, aim) * 0.62f), 3.5f, 58f);

            yield return new WaitForEndOfFrame();
            Save(Path.Combine(OutputDir, file));
            SetCloseupBokeh(false, 2.2f, 2.4f, 72f);
            cam.enabled = true;
            unityCam.fieldOfView = oldFov;
            cam.CameraMode = old;
            cam.Snap();
            _c.Frozen = false;
        }

        /// <summary>
        /// Kit review stills: for a home outfielder, an away outfielder and a goalkeeper, the camera is placed behind
        /// (name + number), in front (crest, front number) and close to the face, with the match frozen.
        /// </summary>
        private IEnumerator KitCloseUps()
        {
            var cam = _c.BroadcastCamera;
            var camT = cam.transform;
            var hud = GetComponent<SinglePlayerHud>();
            bool hudWas = hud != null && hud.enabled;
            if (hud != null) hud.enabled = false;
            cam.enabled = false;
            _c.Frozen = true;
            var oldPos = camT.position;
            var oldRot = camT.rotation;
            var unityCam = cam.GetComponent<Camera>();
            float oldFov = unityCam != null ? unityCam.fieldOfView : 0f;
            int per = MatchSetup.PlayersPerTeam;
            int[] ids = { 9, per + 7, 0, 4, per + 3, per };
            string[] tags = { "home9", "away7", "homegk", "home4", "away3", "awaygk" };
            for (int n = 0; n < ids.Length; n++)
            {
                var p = _c.PlayerTransform(ids[n]);
                if (p == null || !p.gameObject.activeInHierarchy) continue;
                var fwd = p.forward; fwd.y = 0f; fwd = fwd.sqrMagnitude > 1e-4f ? fwd.normalized : Vector3.forward;
                var chest = p.position + Vector3.up * 1.25f;
                var face = p.position + Vector3.up * 1.62f;
                if (unityCam != null) unityCam.fieldOfView = 30f;
                camT.position = chest - fwd * 2.6f + Vector3.up * 0.15f;
                camT.LookAt(chest);
                yield return new WaitForEndOfFrame();
                Save(Path.Combine(OutputDir, $"kit_back_{tags[n]}.png"));
                camT.position = chest + fwd * 2.6f + Vector3.up * 0.15f;
                camT.LookAt(chest);
                yield return new WaitForEndOfFrame();
                Save(Path.Combine(OutputDir, $"kit_front_{tags[n]}.png"));
                camT.position = face + fwd * 1.05f + p.right * 0.3f;
                camT.LookAt(face);
                yield return new WaitForEndOfFrame();
                Save(Path.Combine(OutputDir, $"kit_face_{tags[n]}.png"));
            }
            if (unityCam != null) unityCam.fieldOfView = oldFov;
            camT.SetPositionAndRotation(oldPos, oldRot);
            cam.enabled = true;
            if (hud != null) hud.enabled = hudWas;
            _c.Frozen = false;
        }

        private IEnumerator UiShowcaseRun()
        {
            var ui = _c.UiDirector ?? GetComponent<OpenFifa.Gameplay.SinglePlayer.UI.EaFcUiDirector>();
            yield return Still("still_picker.png");

            if (ui != null)
            {
                ui.OpenSquadTactics();
                yield return null;
                yield return null;
                yield return Still("still_squad_tactics.png");

                ui.OpenSettings(0);
                yield return null;
                yield return null;
                yield return Still("still_settings.png");

                ui.SetScreen(OpenFifa.Gameplay.SinglePlayer.UI.EaFcScreenState.MainMenu);
                yield return null;
            }

            if (ui != null)
            {
                ui.KickOffMatch();
                ui.ShowUiShowcaseOverlay("intro");
            }
            else
            {
                _c.StartMatch(_c.Level);
            }
            if (_c.Session != null) _c.Session.Sim.Config.HoldAtHalfTime = true;
            // Freeze sim at 00:00 while capturing the pre-kickoff Matchday Intro overlay so play doesn't advance behind the card.
            _c.Frozen = true;
            for (int i = 0; i < 8; i++) yield return null;
            yield return Still("still_matchday_intro.png");
            _c.Frozen = false;

            // Play ~4 seconds so replay buffer fills and matchday intro clears
            int warmupFrames = Mathf.Max(90, Fps * 4);
            for (int f = 0; f < warmupFrames; f++) yield return null;
            yield return Still("still_broadcast.png");

            if (ui != null)
            {
                ui.ShowUiShowcaseOverlay("goal");
                for (int i = 0; i < 15; i++) yield return null;
                yield return Still("still_goal_overlay.png");

                ui.ShowUiShowcaseOverlay("card");
                for (int i = 0; i < 15; i++) yield return null;
                yield return Still("still_card_overlay.png");

                ui.Overlays?.ClearShowcaseOverlays();
                yield return null;
            }

            if (_c.ReplayDirector != null && _c.ReplayDirector.StartManualReplay())
            {
                for (int i = 0; i < 20; i++) yield return null;
                yield return Still("still_replay.png");
                _c.ReplayDirector.StopReplay();
                yield return null;
            }

            if (_c.Session != null)
            {
                _c.Session.Pause();
                yield return null;
                yield return null;
                yield return Still("still_pause.png");
                _c.Session.Resume();
                yield return null;
            }

            if (_c.Session != null)
            {
                _c.Session.Sim.Config.HoldAtHalfTime = true;
                while (_c.Session.Sim.Phase != SimMatchPhase.HalfTime && !_c.Session.IsFinished)
                    _c.Session.StepOnce(null);
                for (int i = 0; i < 3; i++) yield return null;
                yield return Still("still_halftime.png");

                _c.Session.ResumeSecondHalf();
                _c.Atmosphere?.SetTimeOfDay(StadiumTimeOfDay.Night, persist: false);
                _c.Weather = WeatherType.HeavyRain;
                _c.ReapplyWeatherVisuals();
                if (ui != null) ui.SetScreen(OpenFifa.Gameplay.SinglePlayer.UI.EaFcScreenState.InMatch);
                for (int i = 0; i < 18; i++) yield return null;
                yield return Still("still_night_rain_broadcast.png");

                while (!_c.Session.IsFinished)
                    _c.Session.StepOnce(null);
                for (int i = 0; i < 3; i++) yield return null;
                yield return Still("still_fulltime.png");
            }

            Debug.Log("[capture] ui showcase done");
            Application.Quit(0);
        }

        private IEnumerator LooksRun()
        {
            _c.StartMatch(_c.Level);
            int tickRate = _c.Session.Sim.Config.TickRate;
            _c.FastForwardTo(_c.Session.Sim.Tick + 20 * tickRate);
            // Let animation and the camera settle on the live match.
            for (int i = 0; i < 45; i++) yield return null;
            yield return ModeStill(SinglePlayerCamera.Mode.Broadcast, "looks_broadcast.png");
            for (int i = 0; i < 20; i++) yield return null;
            yield return CloseUpStill(true, "looks_closeup_ingame.png");

            var ids = _c.Session.Options.PlayerIds;
            int count = _c.Session.Sim.State.Players.Length;
            var picked = PickVariedLooks(ids, count, 6);
            if (LooksShowcase) ApplyShowcase(picked, ids);
            var log = new StringBuilder();
            var cam = _c.BroadcastCamera;
            var camT = cam.transform;
            var unityCam = cam.GetComponent<Camera>();
            var hud = GetComponent<SinglePlayerHud>();
            bool hudWas = hud != null && hud.enabled;
            if (hud != null) hud.enabled = false;
            var canvases = FindObjectsByType<Canvas>(FindObjectsSortMode.None);
            var canvasWas = new bool[canvases.Length];
            for (int i = 0; i < canvases.Length; i++) { canvasWas[i] = canvases[i].enabled; canvases[i].enabled = false; }
            cam.enabled = false;
            _c.Frozen = true;
            float oldFov = unityCam.fieldOfView;
            for (int n = 0; n < picked.Count; n++)
            {
                int id = picked[n];
                var p = _c.PlayerTransform(id);
                if (p == null || !p.gameObject.activeInHierarchy) continue;
                var look = LookFor(ids, id);
                log.Append($"p{n} simId={id} skin={look.SkinIndex} hair={look.Hair} facial={look.Facial}\n");
                var fwd = p.forward; fwd.y = 0f; fwd = fwd.sqrMagnitude > 1e-4f ? fwd.normalized : Vector3.forward;
                var right = Vector3.Cross(Vector3.up, fwd);
                float headY = HeadHeight(p);
                var hidden = HideOtherPlayers(id, count);
                var face = AthleteFacePoint(p, out var athleteFace) ? athleteFace : new Vector3(p.position.x, headY, p.position.z);
                var body = p.position + Vector3.up * 0.95f;
                unityCam.fieldOfView = 26f;
                camT.position = face + fwd * 1.15f + Vector3.up * 0.03f; camT.LookAt(face);
                if (AthleteFacePoint(p, out _))
                {
                    // The head pose read before the close-up can be stale (the animator was culled while the player was
                    // off screen): let the pose update with the camera on the player, then aim at the fresh head centre.
                    yield return null; yield return null;
                    AthleteFacePoint(p, out face);
                    camT.position = face + fwd * 1.15f + Vector3.up * 0.03f; camT.LookAt(face);
                }
                SetCloseupBokeh(true, 1.15f, 2.4f, 72f);
                yield return new WaitForEndOfFrame(); Save(Path.Combine(OutputDir, $"looks_face_p{n}.png"));
                camT.position = face + (fwd * 0.7f + right * 0.5f).normalized * 1.15f; camT.LookAt(face);
                yield return new WaitForEndOfFrame(); Save(Path.Combine(OutputDir, $"looks_face34_p{n}.png"));
                camT.position = face + right * 1.15f; camT.LookAt(face);
                yield return new WaitForEndOfFrame(); Save(Path.Combine(OutputDir, $"looks_profile_p{n}.png"));
                SetCloseupBokeh(true, 4.2f, 3.6f, 65f);
                unityCam.fieldOfView = 30f;
                camT.position = body + (fwd * 0.85f + right * 0.35f).normalized * 4.2f + Vector3.up * 0.2f; camT.LookAt(body);
                yield return new WaitForEndOfFrame(); Save(Path.Combine(OutputDir, $"looks_body_p{n}.png"));
                camT.position = body - fwd * 4.2f + Vector3.up * 0.2f; camT.LookAt(body);
                yield return new WaitForEndOfFrame(); Save(Path.Combine(OutputDir, $"looks_bodyback_p{n}.png"));
                foreach (var r in hidden) if (r != null) r.enabled = true;
            }
            SetCloseupBokeh(false, 2.0f, 2.8f, 65f);
            unityCam.fieldOfView = oldFov;
            cam.enabled = true;
            if (hud != null) hud.enabled = hudWas;
            for (int i = 0; i < canvases.Length; i++) if (canvases[i] != null) canvases[i].enabled = canvasWas[i];
            _c.Frozen = false;
            File.WriteAllText(Path.Combine(OutputDir, "looks.txt"), log.ToString());
            Debug.Log("[capture] looks done");
            Application.Quit(0);
        }

        private void SetCloseupBokeh(bool active, float focusDist, float aperture, float focalLength)
        {
            if (_dofVolume == null && active)
            {
                var go = new GameObject("CloseupBokehVolume") { hideFlags = HideFlags.DontSave };
                _dofVolume = go.AddComponent<Volume>();
                _dofVolume.isGlobal = true;
                _dofVolume.priority = 10f;
                var profile = ScriptableObject.CreateInstance<VolumeProfile>();
                profile.hideFlags = HideFlags.DontSave;
                _dof = profile.Add<DepthOfField>(true);
                _dof.mode.Override(DepthOfFieldMode.Bokeh);
                _dof.bladeCount.Override(7);
                _dofVolume.profile = profile;
            }
            if (_dofVolume == null || _dof == null) return;
            _dofVolume.enabled = active;
            if (active)
            {
                _dof.focusDistance.Override(Mathf.Max(0.35f, focusDist));
                _dof.aperture.Override(aperture);
                _dof.focalLength.Override(focalLength);
            }
        }

        // Hair / facial-hair roster tokens forced onto portrait players 0..3 by -spLooksShowcase.
        private static readonly string[,] Showcase = { { "afro", "none" }, { "braids", "none" }, { "short", "moustache" }, { "long_tied", "stubble" } };
        private readonly Dictionary<int, PlayerLook> _showcaseLooks = new Dictionary<int, PlayerLook>();

        private void ApplyShowcase(List<int> picked, string[] ids)
        {
            for (int n = 0; n < picked.Count && n < Showcase.GetLength(0); n++)
            {
                int id = picked[n];
                var t = _c.PlayerTransform(id);
                var jersey = t != null ? t.GetComponentInChildren<JerseyRenderer>() : null;
                if (jersey == null) continue;
                var look = LookFor(ids, id);
                PlayerLook.TryHairStyle(Showcase[n, 0], out look.Hair);
                PlayerLook.TryFacialHair(Showcase[n, 1], out look.Facial);
                var hairColour = new Color(look.HairColour.R, look.HairColour.G, look.HairColour.B, 1f);
                jersey.SetHead(look.Hair, look.Facial, hairColour, look.EyeTone);
                HairCapBuilder.Attach(jersey.gameObject, look.Hair, hairColour);
                _showcaseLooks[id] = look;
            }
        }

        /// <summary>The look the kit dresser renders for a sim id: roster appearance where given, else the id hash.</summary>
        private PlayerLook LookFor(string[] ids, int id)
        {
            if (_showcaseLooks.TryGetValue(id, out var forced)) return forced;
            string pid = ids != null && id < ids.Length ? ids[id] : null;
            var club = id < MatchSetup.PlayersPerTeam ? _c.HomeClub : _c.AwayClub;
            var player = club?.FindPlayer(pid);
            return PlayerLook.ForPlayer(pid ?? id.ToString(), player?.Appearance);
        }

        /// <summary>Disables the enabled renderers of every other player (portraits stay unobstructed). Returns them.</summary>
        private List<Renderer> HideOtherPlayers(int keep, int count)
        {
            var hidden = new List<Renderer>();
            for (int i = 0; i < count; i++)
            {
                if (i == keep) continue;
                var t = _c.PlayerTransform(i);
                if (t == null) continue;
                foreach (var r in t.GetComponentsInChildren<Renderer>())
                    if (r.enabled) { r.enabled = false; hidden.Add(r); }
            }
            return hidden;
        }

        /// <summary>
        /// Face framing point for the Blender athlete body: its measured head centre (head-bone space, follows head
        /// pitch and lean) less 3 cm, the same point relative to the head centre as the mannequin framing below.
        /// </summary>
        private static bool AthleteFacePoint(Transform p, out Vector3 point)
        {
            point = default;
            if (!AthleteBody.IsAthlete(p.gameObject)) return false;
            var animator = p.GetComponentInChildren<Animator>();
            var h = animator != null && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Head) : null;
            if (h == null) return false;
            point = h.TransformPoint(new Vector3(AthleteHeadSpace.CentreBoneX, AthleteHeadSpace.CentreBoneY, AthleteHeadSpace.CentreBoneZ))
                    + Vector3.up * (0.09f - MannequinHeadSpace.CentreBoneY);
            return true;
        }

        /// <summary>Head centre height of a player model (Animator head bone, else bounds top minus 0.12 m).</summary>
        private static float HeadHeight(Transform p)
        {
            var animator = p.GetComponentInChildren<Animator>();
            if (animator != null && animator.isHuman)
            {
                var h = animator.GetBoneTransform(HumanBodyBones.Head);
                if (h != null) return h.position.y + 0.09f;
            }
            float top = 1.8f;
            var rs = p.GetComponentsInChildren<Renderer>();
            if (rs.Length > 0)
            {
                var b = rs[0].bounds;
                for (int i = 1; i < rs.Length; i++) b.Encapsulate(rs[i].bounds);
                top = Mathf.Clamp(b.max.y, 1.5f, 2.1f);
            }
            return top - 0.12f;
        }

        /// <summary>Greedy pick of outfield players covering different skin tones and hair styles (keeper last).</summary>
        private List<int> PickVariedLooks(string[] ids, int count, int want)
        {
            var picked = new List<int>();
            var skins = new HashSet<int>();
            var hairs = new HashSet<HairStyle>();
            int per = MatchSetup.PlayersPerTeam;
            for (int pass = 0; pass < 3 && picked.Count < want - 1; pass++)
            {
                for (int id = 0; id < count && picked.Count < want - 1; id++)
                {
                    if (id == 0 || id == per || picked.Contains(id)) continue;
                    var look = LookFor(ids, id);
                    bool newSkin = !skins.Contains(look.SkinIndex), newHair = !hairs.Contains(look.Hair);
                    if ((pass == 0 && !(newSkin && newHair)) || (pass == 1 && !(newSkin || newHair))) continue;
                    picked.Add(id); skins.Add(look.SkinIndex); hairs.Add(look.Hair);
                }
            }
            picked.Add(0);
            return picked;
        }

        /// <summary>Holds the sim (without the pause menu) for one frame, renders with another camera mode, saves, restores.</summary>
        private IEnumerator ModeStill(SinglePlayerCamera.Mode mode, string file)
        {
            var cam = _c.BroadcastCamera;
            var old = cam.CameraMode;
            _c.Frozen = true;
            cam.CameraMode = mode;
            cam.Snap();
            yield return new WaitForEndOfFrame();
            Save(Path.Combine(OutputDir, file));
            cam.CameraMode = old;
            cam.Snap();
            _c.Frozen = false;
        }

        private IEnumerator Still(string file)
        {
            yield return new WaitForEndOfFrame();
            Save(Path.Combine(OutputDir, file));
        }

        private IEnumerator GameplayEvidenceRun()
        {
            Debug.Log("[capture] -spGameplayEvidence start -> " + OutputDir);
            // Delete any stale prior stills BEFORE capturing so every output image is provably from this build!
            string[] expectedStills = {
                "still_setpiece_kickoff.png", "still_setpiece_throwin.png", "still_setpiece_corner.png",
                "still_setpiece_goalkick.png", "still_setpiece_freekick.png", "still_setpiece_penalty.png",
                "still_hud_chargebar.png", "still_gk_dive_save.png"
            };
            for (int si = 0; si < expectedStills.Length; si++)
            {
                string oldPath = Path.Combine(OutputDir, expectedStills[si]);
                if (File.Exists(oldPath)) File.Delete(oldPath);
            }
            var capturedStills = new List<string>(8);
            int unityExceptions = 0;
            var exceptionMessages = new List<string>(8);
            void OnLog(string cond, string stack, LogType type)
            {
                if (type == LogType.Exception)
                {
                    unityExceptions++;
                    if (exceptionMessages.Count < 8) exceptionMessages.Add(cond);
                }
            }
            Application.logMessageReceived += OnLog;

            // 1. Probe deterministic match ticks across up to 32 seeds for genuine live set pieces, high-parry diving GK saves & live action moments.
            int throwTick = -1, cornerTick = -1, goalKickTick = -1, freeKickTick = -1, penTick = -1, saveTick = -1, saveHighFallbackTick = -1;
            int tackleTick = -1, slideTick = -1, duelTick = -1, goalTick = -1;
            int tacklePidA = -1, tacklePidB = -1, slidePid = -1, duelPidA = -1, duelPidB = -1, saveGkId = -1, saveHighFallbackGkId = -1, goalSign = 1;
            ulong baseSeed = _c.Seed;
            ulong cornerSeed = baseSeed, goalKickSeed = baseSeed, freeKickSeed = baseSeed, penSeed = baseSeed, saveSeed = baseSeed, saveHighFallbackSeed = baseSeed;
            ulong tackleSeed = baseSeed, slideSeed = baseSeed, duelSeed = baseSeed, goalSeed = baseSeed;
            float origHalf = _c.HalfSeconds;
            _c.HalfSeconds = 300f;
            for (int probeIdx = 0; probeIdx < 32 && (throwTick < 0 || cornerTick < 0 || goalKickTick < 0 || freeKickTick < 0 || penTick < 0 || saveTick < 0 || tackleTick < 0 || slideTick < 0 || duelTick < 0 || goalTick < 0); probeIdx++)
            {
                ulong probeSeed = baseSeed + (ulong)(probeIdx * 137);
                _c.Seed = probeSeed;
                var opts = _c.BuildOptions(_c.Level, out _, out _);
                var p = new SinglePlayerMatchSession(opts);
                p.HumanSlots[0].Input = _c.CreateHumanInput();
                int pendingSlideTick = -1, pendingSlidePid = -1;
                bool pendingSlideWon = false;
                while (!p.IsFinished && (throwTick < 0 || cornerTick < 0 || goalKickTick < 0 || freeKickTick < 0 || penTick < 0 || saveTick < 0 || tackleTick < 0 || slideTick < 0 || duelTick < 0 || goalTick < 0))
                {
                    var ev = p.StepOnce(null);
                    var st = p.Sim.State;
                    if (st.Phase == SimMatchPhase.AwaitingRestart)
                    {
                        if (probeIdx == 0 && throwTick < 0 && st.PendingRestart == RestartType.ThrowIn) throwTick = p.Sim.Tick;
                        if (cornerTick < 0 && st.PendingRestart == RestartType.Corner) { cornerTick = p.Sim.Tick; cornerSeed = probeSeed; }
                        if (goalKickTick < 0 && st.PendingRestart == RestartType.GoalKick) { goalKickTick = p.Sim.Tick; goalKickSeed = probeSeed; }
                        if (penTick < 0 && st.PendingRestart == RestartType.Penalty) { penTick = p.Sim.Tick; penSeed = probeSeed; }
                        if (freeKickTick < 0 && st.PendingRestart == RestartType.DirectFreeKick)
                        {
                            int fkSign = p.Sim.AttackSign(st.RestartTeam);
                            float fkDist = SimMath.FlatDistance(st.RestartSpot, new SimVec3(0f, 0f, fkSign * p.Sim.Config.Pitch.HalfLength));
                            if (fkDist > 16f && fkDist < 31f) { freeKickTick = p.Sim.Tick; freeKickSeed = probeSeed; }
                        }
                    }
                    if (pendingSlideTick > 0 && p.Sim.Tick >= pendingSlideTick + 20)
                    {
                        if (!pendingSlideWon && slideTick < 0) { slideTick = pendingSlideTick; slideSeed = probeSeed; slidePid = pendingSlidePid; }
                        pendingSlideTick = -1; pendingSlidePid = -1; pendingSlideWon = false;
                    }
                    for (int i = 0; i < ev.Count; i++)
                    {
                        if (ev[i].Type == MatchEventType.Save && ev[i].Detail == 0 && ev[i].Value > p.Sim.Config.Actions.GkStandingReach + 0.35f)
                        {
                            if (saveTick < 0 && ev[i].Position.Y >= 1.05f)
                            {
                                saveTick = p.Sim.Tick; saveSeed = probeSeed; saveGkId = ev[i].PlayerId;
                            }
                            else if (saveHighFallbackTick < 0 && ev[i].Position.Y >= 0.50f)
                            {
                                saveHighFallbackTick = p.Sim.Tick; saveHighFallbackSeed = probeSeed; saveHighFallbackGkId = ev[i].PlayerId;
                            }
                        }
                        if (tackleTick < 0 && p.Sim.Tick > 240 && ev[i].Type == MatchEventType.Tackle && ev[i].Detail == 1 && ev[i].Action == IntentAction.Tackle && ev[i].OtherPlayerId >= 0)
                        {
                            tackleTick = p.Sim.Tick; tackleSeed = probeSeed; tacklePidA = ev[i].PlayerId; tacklePidB = ev[i].OtherPlayerId;
                        }
                        if (pendingSlideTick > 0 && ev[i].Type == MatchEventType.Tackle && ev[i].PlayerId == pendingSlidePid && ev[i].Detail == 1)
                            pendingSlideWon = true;
                        if (slideTick < 0 && pendingSlideTick < 0 && p.Sim.Tick > 240 && ev[i].Type == MatchEventType.KickWindup && ev[i].Action == IntentAction.SlideTackle)
                        {
                            pendingSlideTick = p.Sim.Tick; pendingSlidePid = ev[i].PlayerId; pendingSlideWon = false;
                        }
                        if (duelTick < 0 && p.Sim.Tick > 240 && ev[i].Type == MatchEventType.BodyContact
                            && ev[i].PlayerId >= 0 && ev[i].OtherPlayerId >= 0
                            && MatchSim.TeamOf(ev[i].PlayerId) != MatchSim.TeamOf(ev[i].OtherPlayerId))
                        {
                            var pA = st.Players[ev[i].PlayerId];
                            var pB = st.Players[ev[i].OtherPlayerId];
                            float pairDist = SimMath.FlatDistance(pA.Position, pB.Position);
                            SimVec3 mid = (pA.Position + pB.Position) * 0.5f;
                            float ballDist = SimMath.FlatDistance(mid, st.Ball.Position);
                            if (pairDist >= 0.62f && pairDist <= 1.25f && ballDist <= 1.75f && pA.Velocity.Flat.Magnitude >= 2.2f && pB.Velocity.Flat.Magnitude >= 2.2f)
                            {
                                duelTick = p.Sim.Tick; duelSeed = probeSeed; duelPidA = ev[i].PlayerId; duelPidB = ev[i].OtherPlayerId;
                            }
                        }
                        if (goalTick < 0 && p.Sim.Tick > 240 && ev[i].Type == MatchEventType.Goal && ev[i].Detail == 0)
                        {
                            goalTick = p.Sim.Tick; goalSeed = probeSeed; goalSign = st.Ball.Position.Z >= 0f ? 1 : -1;
                        }
                    }
                }
            }
            if (saveTick < 0 && saveHighFallbackTick > 0)
            {
                saveTick = saveHighFallbackTick; saveSeed = saveHighFallbackSeed; saveGkId = saveHighFallbackGkId;
            }
            // Keep HalfSeconds = 300f across CaptureAtTick so probed ticks match the live replay identically!
            _c.Seed = baseSeed;
            Debug.Log($"[capture] evidence probe ticks: throw={throwTick}(seed={baseSeed}) corner={cornerTick}(seed={cornerSeed}) gk={goalKickTick}(seed={goalKickSeed}) fk={freeKickTick}(seed={freeKickSeed}) pen={penTick}(seed={penSeed}) save={saveTick}(seed={saveSeed}) tkl={tackleTick}(seed={tackleSeed}) slide={slideTick}(seed={slideSeed}) duel={duelTick}(seed={duelSeed}) goal={goalTick}(seed={goalSeed})");

            // 2. Start live match & capture Kickoff (takers on centre spot), Set Pieces, Charge Bar, and GK Save.
            _c.StartMatch(_c.Level);
            _c.SyncVisualTransformsImmediate();
            _c.BroadcastCamera.Snap();
            yield return null;
            yield return Still("still_setpiece_kickoff.png");
            capturedStills.Add("still_setpiece_kickoff.png");

            // Capture live Shot Charge / Timed Finishing HUD telegraphing driven through the REAL ControlIntent input path!
            _c.FastForwardTo(Math.Min(180, _c.Session.Sim.Tick + 120));
            MatchScenarioBuilder.SetupOpenPlayCarrier(_c.Session.Sim, _c.Session.ControlledId >= 0 ? _c.Session.ControlledId : 9, 8);
            var chargeCtrl = new SyntheticChargeInput();
            _c.Session.HumanSlots[0].Input = chargeCtrl;
            for (int t = 0; t < 6; t++)
            {
                _c.Session.Advance(1.0 / 60.0, null, t / 60.0);
                var stC = _c.Session.Sim.State;
                int cid = _c.Session.ControlledId >= 0 ? _c.Session.ControlledId : 9;
                if (stC.Players[cid].ActionState == SimPlayerActionState.WindUp) break;
            }
            _c.Frozen = true;
            _c.SyncVisualTransformsImmediate();
            _c.BroadcastCamera.Snap();
            yield return null;
            yield return Still("still_hud_chargebar.png");
            capturedStills.Add("still_hud_chargebar.png");
            _c.Frozen = false;

            // Helper to fast-forward a fresh match to a real set-piece/save tick and capture 1280x720 still with synced transforms.
            IEnumerator CaptureAtTick(int targetTick, string fileName, bool forcePenalty = false, bool forceAttackFk = false, bool forceCorner = false, bool forceDiveSave = false, bool isThrowIn = false, ulong? seedOverride = null)
            {
                ulong prevSeed = _c.Seed;
                if (seedOverride.HasValue) _c.Seed = seedOverride.Value;
                _c.StartMatch(_c.Level);
                if (_c.BroadcastCamera != null)
                {
                    _c.BroadcastCamera.PenaltyCameraActive = false;
                    _c.BroadcastCamera.ThrowInCameraActive = false;
                    _c.BroadcastCamera.FreeKickCameraActive = false;
                    _c.BroadcastCamera.CornerCameraActive = false;
                }
                if (forcePenalty || forceAttackFk || forceCorner || forceDiveSave)
                {
                    _c.FastForwardTo(90);
                    if (forcePenalty) MatchScenarioBuilder.SetupPenaltyRestart(_c.Session.Sim, SimTeam.Home);
                    else if (forceAttackFk) MatchScenarioBuilder.SetupAttackingDirectFreeKick(_c.Session.Sim, SimTeam.Home);
                    else if (forceCorner) MatchScenarioBuilder.SetupCornerRestart(_c.Session.Sim, SimTeam.Home);
                    else if (forceDiveSave)
                    {
                        // Route fallback dive save through live Session.Advance + 60 Hz Animator frames with striker 9 explicitly selected so keeper is visibly mid-air!
                        MatchScenarioBuilder.SetupDivingSaveMoment(_c.Session.Sim, stepToSave: false);
                        _c.Session.HumanSlots[0].Selector.Set(9);
                        _c.Session.SnapInterpolationToCurrent();
                        _c.SyncVisualTransformsImmediate();
                        _c.BroadcastCamera.Snap();
                        int prevFps = Time.captureFramerate;
                        Time.captureFramerate = 60;
                        _c.Frozen = false;
                        var shotAim = (new SimVec3(2.35f, 0f, 52.5f) - _c.Session.Sim.State.Players[9].Position).Flat.Normalized;
                        _c.Session.HumanSlots[0].Input = new OneShotControlInput(ControlAction.FinesseShot, 0.68f, new ControlVec2(shotAim.X, shotAim.Z));
                        int saveFrame = -1;
                        double simDt = _c.Session.Sim.Dt;
                        for (int sf = 0; sf < 95; sf++)
                        {
                            _c.Session.Advance(simDt, null, (sf + 1) * simDt);
                            _c.SyncVisualTransformsImmediate();
                            _c.BroadcastCamera.UpdateNow((float)simDt, false);
                            yield return null;
                            var fev = _c.Session.FrameEvents;
                            for (int ei = 0; ei < fev.Count; ei++)
                            {
                                if (fev[ei].Type == MatchEventType.Save && fev[ei].Value > _c.Session.Sim.Config.Actions.GkStandingReach)
                                {
                                    saveFrame = sf;
                                    break;
                                }
                            }
                            if (saveFrame >= 0) break;
                        }
                        Debug.Log($"[capture] forceDiveSave saveFrame={saveFrame}");
                        // Advance 3 frames past contact so full-stretch dive pose is at apex before freezing!
                        for (int af = 0; af < 3; af++)
                        {
                            _c.Session.Advance(simDt, null, 2.0 + af * simDt);
                            _c.SyncVisualTransformsImmediate();
                            yield return null;
                        }
                        Time.captureFramerate = prevFps;
                    }
                    _c.Frozen = true;
                    _c.SyncVisualTransformsImmediate();
                    _c.BroadcastCamera.Snap();
                    yield return null;
                    yield return Still(fileName);
                    capturedStills.Add(fileName);
                    _c.Frozen = false;
                    _c.Seed = prevSeed;
                    if (_c.BroadcastCamera != null)
                    {
                        _c.BroadcastCamera.PenaltyCameraActive = false;
                        _c.BroadcastCamera.ThrowInCameraActive = false;
                        _c.BroadcastCamera.FreeKickCameraActive = false;
                        _c.BroadcastCamera.CornerCameraActive = false;
                    }
                    yield break;
                }
                if (targetTick > 0) _c.FastForwardTo(targetTick);
                if (isThrowIn && _c.BroadcastCamera != null)
                {
                    _c.BroadcastCamera.ThrowInCameraActive = true;
                    var sp = _c.Session.Sim.State.RestartSpot;
                    _c.BroadcastCamera.ThrowInSpot = new Vector3(sp.X, 0f, sp.Z);
                    // Let Animator evaluate 2 frames with external overhead two-hand IK before freezing so hands grip ball cleanly.
                    _c.Frozen = false;
                    _c.SyncVisualTransformsImmediate();
                    _c.BroadcastCamera.Snap();
                    yield return null;
                    yield return null;
                }
                _c.Frozen = true;
                _c.SyncVisualTransformsImmediate();
                _c.BroadcastCamera.Snap();
                yield return null;
                yield return Still(fileName);
                capturedStills.Add(fileName);
                _c.Frozen = false;
                _c.Seed = prevSeed;
                if (_c.BroadcastCamera != null)
                {
                    _c.BroadcastCamera.ThrowInCameraActive = false;
                    _c.BroadcastCamera.FreeKickCameraActive = false;
                    _c.BroadcastCamera.CornerCameraActive = false;
                }
            }

            if (throwTick > 0) yield return CaptureAtTick(throwTick, "still_setpiece_throwin.png", isThrowIn: true);
            if (cornerTick > 0) yield return CaptureAtTick(cornerTick, "still_setpiece_corner.png", seedOverride: cornerSeed);
            else yield return CaptureAtTick(0, "still_setpiece_corner.png", forceCorner: true);
            if (goalKickTick > 0) yield return CaptureAtTick(goalKickTick, "still_setpiece_goalkick.png", seedOverride: goalKickSeed);
            if (freeKickTick > 0) yield return CaptureAtTick(freeKickTick, "still_setpiece_freekick.png", seedOverride: freeKickSeed);
            else yield return CaptureAtTick(0, "still_setpiece_freekick.png", forceAttackFk: true);
            if (penTick > 0) yield return CaptureAtTick(penTick, "still_setpiece_penalty.png", seedOverride: penSeed);
            else Debug.LogError("[capture] Live penalty probe found no penalty across 24 seeds (staged fallback disabled).");
            int CountLineOccluders(MatchSimState stCheck, Vector3 camPos, Vector3 targetPos, int ignoreA, int ignoreB)
            {
                Vector2 a2 = new Vector2(camPos.x, camPos.z);
                Vector2 b2 = new Vector2(targetPos.x, targetPos.z);
                Vector2 ab = b2 - a2;
                float len2 = ab.sqrMagnitude;
                if (len2 < 1e-4f) return 0;
                int hits = 0;
                for (int pid = 0; pid < MatchSimState.PlayerCount; pid++)
                {
                    if (pid == ignoreA || pid == ignoreB || stCheck.Players[pid].SentOff) continue;
                    var pp = stCheck.Players[pid].Position;
                    Vector2 p2 = new Vector2(pp.X, pp.Z);
                    float tSeg = Mathf.Clamp(Vector2.Dot(p2 - a2, ab) / len2, 0f, 1f);
                    if (tSeg <= 0.04f || tSeg >= 0.96f) continue;
                    float dist = Vector2.Distance(p2, a2 + ab * tSeg);
                    if (dist < 1.15f) hits++;
                }
                return hits;
            }

            Vector3 PickClearGkSaveCam(MatchSimState stCheck, SimVec3 gkPos, SimVec3 ballPos, int gkId, float halfLen, out int bestOccluders)
            {
                float gSign = gkPos.Z >= 0f ? 1f : -1f;
                float diveSign = ballPos.X >= gkPos.X ? 1f : -1f;
                Vector3 gkTarget = new Vector3(gkPos.X, 1.0f, gkPos.Z);
                Vector3 ballTarget = new Vector3(ballPos.X, Mathf.Max(0.4f, ballPos.Y), ballPos.Z);
                // Place camera on the GOAL SIDE of the shooter (goal-line near/far post oblique or behind-net)
                // so no attacking striker stands in the foreground between camera and goalkeeper!
                var cands = new[]
                {
                    new Vector3(gkPos.X + diveSign * 5.4f, 1.65f, gSign * (halfLen - 0.55f)),
                    new Vector3(gkPos.X - diveSign * 5.4f, 1.65f, gSign * (halfLen - 0.55f)),
                    new Vector3(gkPos.X + diveSign * 4.2f, 1.85f, gSign * (halfLen + 2.65f)),
                    new Vector3(gkPos.X - diveSign * 4.2f, 1.85f, gSign * (halfLen + 2.65f)),
                };
                Vector3 best = cands[0];
                bestOccluders = int.MaxValue;
                for (int ci = 0; ci < cands.Length; ci++)
                {
                    int occ = CountLineOccluders(stCheck, cands[ci], gkTarget, gkId, -1)
                            + CountLineOccluders(stCheck, cands[ci], ballTarget, gkId, -1);
                    if (occ < bestOccluders)
                    {
                        bestOccluders = occ;
                        best = cands[ci];
                        if (occ == 0) break;
                    }
                }
                return best;
            }

            if (saveTick > 0)
            {
                // Step real 60 Hz Unity frames through saveTick capturing BOTH launch (saveTick - 3) and hand-ball contact (saveTick)
                // from an occlusion-checked goal-line angle (goal side of shooter) with verified airborne dive roll.
                ulong prevSeed = _c.Seed;
                _c.Seed = saveSeed;
                _c.StartMatch(_c.Level);
                if (_c.BroadcastCamera != null)
                {
                    _c.BroadcastCamera.PenaltyCameraActive = false;
                    _c.BroadcastCamera.ThrowInCameraActive = false;
                    _c.BroadcastCamera.FreeKickCameraActive = false;
                    _c.BroadcastCamera.CornerCameraActive = false;
                }
                int leadStart = Math.Max(1, saveTick - 26);
                _c.FastForwardTo(leadStart);
                _c.SyncVisualTransformsImmediate();
                _c.BroadcastCamera.Snap();
                int prevCapFps = Time.captureFramerate;
                Time.captureFramerate = 60;
                _c.Frozen = false;
                bool takeoffCaptured = false;
                for (int sf = 0; sf < 40 && _c.Session.Sim.Tick < saveTick; sf++)
                {
                    yield return null;
                    if (!takeoffCaptured && _c.Session.Sim.Tick >= saveTick - 3)
                    {
                        takeoffCaptured = true;
                        _c.Frozen = true;
                        _c.SyncVisualTransformsImmediate();
                        var stNow = _c.Session.Sim.State;
                        var gkPos = saveGkId >= 0 ? stNow.Players[saveGkId].Position : stNow.Ball.Position;
                        var ballPos = stNow.Ball.Position;
                        var focus = new Vector3((gkPos.X + ballPos.X) * 0.5f, Math.Max(0.95f, ballPos.Y * 0.8f), (gkPos.Z + ballPos.Z) * 0.5f);
                        var camPos = PickClearGkSaveCam(stNow, gkPos, ballPos, saveGkId, _c.Session.Sim.Config.Pitch.HalfLength, out int occLaunch);
                        var gkDrv = saveGkId >= 0 ? _c.PlayerDriver(saveGkId) : null;
                        Debug.Log($"[capture] gk_dive_takeoff tick={_c.Session.Sim.Tick} occluders={occLaunch} rollDeg={(gkDrv != null ? gkDrv.CurrentDiveRollDeg : 0f):F1} liftY={(gkDrv != null ? gkDrv.CurrentDiveLiftY : 0f):F2} ballY={ballPos.Y:F2}");
                        _c.BroadcastCamera.SetCustomOverridePose(camPos, focus, 38f);
                        _c.BroadcastCamera.Snap();
                        yield return null;
                        yield return Still("still_gk_dive_takeoff.png");
                        capturedStills.Add("still_gk_dive_takeoff.png");
                        _c.BroadcastCamera.ClearCustomOverridePose();
                        _c.Frozen = false;
                    }
                }
                // Let one full Animator Update tick run on saveTick so PlayerAnimationDriver applies peak dive roll & hand IK.
                yield return null;
                _c.Frozen = true;
                _c.SyncVisualTransformsImmediate();
                {
                    var stNow = _c.Session.Sim.State;
                    var gkPos = saveGkId >= 0 ? stNow.Players[saveGkId].Position : stNow.Ball.Position;
                    var ballPos = stNow.Ball.Position;
                    var focus = new Vector3((gkPos.X + ballPos.X) * 0.5f, Math.Max(0.95f, ballPos.Y * 0.85f), (gkPos.Z + ballPos.Z) * 0.5f);
                    var camPos = PickClearGkSaveCam(stNow, gkPos, ballPos, saveGkId, _c.Session.Sim.Config.Pitch.HalfLength, out int occSave);
                    var gkDrv = saveGkId >= 0 ? _c.PlayerDriver(saveGkId) : null;
                    Debug.Log($"[capture] gk_dive_save tick={_c.Session.Sim.Tick} occluders={occSave} rollDeg={(gkDrv != null ? gkDrv.CurrentDiveRollDeg : 0f):F1} liftY={(gkDrv != null ? gkDrv.CurrentDiveLiftY : 0f):F2} ballY={ballPos.Y:F2}");
                    _c.BroadcastCamera.SetCustomOverridePose(camPos, focus, 38f);
                    _c.BroadcastCamera.Snap();
                }
                yield return null;
                yield return Still("still_gk_dive_save.png");
                capturedStills.Add("still_gk_dive_save.png");
                _c.BroadcastCamera.ClearCustomOverridePose();
                _c.Frozen = false;
                _c.Seed = prevSeed;
                Time.captureFramerate = prevCapFps;
            }
            else Debug.LogError("[capture] Live diving parry save probe found no save across 28 seeds.");

            // Helper: capture a live gameplay moment through real 60 Hz Animator ticks from a tight close-up action camera!
            IEnumerator CaptureCloseAction(int targetTick, ulong seedVal, int pidA, int pidB, string fileName, Vector3 camOffset, float fov, bool perpendicularToPair = false)
            {
                ulong prevSeed = _c.Seed;
                _c.Seed = seedVal;
                _c.StartMatch(_c.Level);
                if (_c.BroadcastCamera != null)
                {
                    _c.BroadcastCamera.PenaltyCameraActive = false;
                    _c.BroadcastCamera.ThrowInCameraActive = false;
                    _c.BroadcastCamera.FreeKickCameraActive = false;
                    _c.BroadcastCamera.CornerCameraActive = false;
                }
                int lead = Math.Max(1, targetTick - 14);
                _c.FastForwardTo(lead);
                _c.SyncVisualTransformsImmediate();
                int prevFps = Time.captureFramerate;
                Time.captureFramerate = 60;
                _c.Frozen = false;
                for (int sf = 0; sf < 26 && _c.Session.Sim.Tick < targetTick; sf++)
                    yield return null;
                _c.Frozen = true;
                _c.SyncVisualTransformsImmediate();
                var stNow = _c.Session.Sim.State;
                SimVec3 cPosSim = pidA >= 0 && pidB >= 0
                    ? (stNow.Players[pidA].Position + stNow.Players[pidB].Position) * 0.5f
                    : (pidA >= 0 ? stNow.Players[pidA].Position : stNow.Ball.Position);
                var focus = new Vector3(cPosSim.X, 0.95f, cPosSim.Z);
                Vector3 chosenOffset = camOffset;
                if (perpendicularToPair && pidA >= 0 && pidB >= 0)
                {
                    Vector3 pA = new Vector3(stNow.Players[pidA].Position.X, 0f, stNow.Players[pidA].Position.Z);
                    Vector3 pB = new Vector3(stNow.Players[pidB].Position.X, 0f, stNow.Players[pidB].Position.Z);
                    Vector3 sep = pB - pA;
                    Vector3 perp = sep.sqrMagnitude > 1e-4f ? Vector3.Cross(Vector3.up, sep.normalized) : Vector3.right;
                    Vector3 off1 = perp * 6.0f + Vector3.up * 1.80f;
                    Vector3 off2 = -perp * 6.0f + Vector3.up * 1.80f;
                    int occ1 = CountLineOccluders(stNow, focus + off1, focus, pidA, pidB);
                    int occ2 = CountLineOccluders(stNow, focus + off2, focus, pidA, pidB);
                    chosenOffset = occ1 <= occ2 ? off1 : off2;
                    Debug.Log($"[capture] perpendicular duel cam pairDist={sep.magnitude:F2}m occ={Math.Min(occ1, occ2)}");
                }
                _c.BroadcastCamera.SetCustomOverridePose(focus + chosenOffset, focus, fov);
                _c.BroadcastCamera.Snap();
                yield return null;
                yield return Still(fileName);
                capturedStills.Add(fileName);
                _c.BroadcastCamera.ClearCustomOverridePose();
                _c.Frozen = false;
                _c.Seed = prevSeed;
                Time.captureFramerate = prevFps;
            }

            if (tackleTick > 0) yield return CaptureCloseAction(tackleTick, tackleSeed, tacklePidA, tacklePidB, "still_feel_front_tackle.png", new Vector3(6.8f, 2.2f, -4.5f), 34f, perpendicularToPair: true);
            if (slideTick > 0) yield return CaptureCloseAction(slideTick + 12, slideSeed, slidePid, -1, "still_feel_missed_slide.png", new Vector3(6.2f, 1.8f, -4.2f), 34f);
            if (duelTick > 0) yield return CaptureCloseAction(duelTick, duelSeed, duelPidA, duelPidB, "still_feel_shoulder_duel.png", new Vector3(5.8f, 2.0f, -4.0f), 32f, perpendicularToPair: true);
            if (goalTick > 0)
            {
                yield return CaptureCloseAction(Math.Max(1, goalTick - 5), goalSeed, -1, -1, "still_feel_goal_strike.png", new Vector3(8.0f, 2.8f, -goalSign * 8.0f), 38f);
                ulong prevGoalSeed = _c.Seed;
                _c.Seed = goalSeed;
                _c.StartMatch(_c.Level);
                if (_c.BroadcastCamera != null)
                {
                    _c.BroadcastCamera.PenaltyCameraActive = false;
                    _c.BroadcastCamera.ThrowInCameraActive = false;
                    _c.BroadcastCamera.FreeKickCameraActive = false;
                    _c.BroadcastCamera.CornerCameraActive = false;
                }
                _c.FastForwardTo(Math.Max(1, goalTick - 12));
                _c.SyncVisualTransformsImmediate();
                int prevGoalFps = Time.captureFramerate;
                Time.captureFramerate = 60;
                _c.Frozen = false;
                for (int sf = 0; sf < 48 && _c.Session.Sim.Tick < goalTick + 24; sf++)
                    yield return null;
                _c.Frozen = true;
                _c.SyncVisualTransformsImmediate();
                {
                    var stG = _c.Session.Sim.State;
                    int scId = stG.LastTouchPlayer >= 0 && stG.LastTouchPlayer < MatchSimState.PlayerCount ? stG.LastTouchPlayer : -1;
                    var focusSim = scId >= 0 ? stG.Players[scId].Position : stG.Ball.Position;
                    var focus = new Vector3(focusSim.X, 1.0f, focusSim.Z);
                    _c.BroadcastCamera.SetCustomOverridePose(focus + new Vector3(6.8f, 2.1f, -goalSign * 7.5f), focus, 36f);
                    _c.BroadcastCamera.Snap();
                }
                yield return null;
                yield return Still("still_feel_goal_net.png");
                capturedStills.Add("still_feel_goal_net.png");
                _c.BroadcastCamera.ClearCustomOverridePose();
                _c.Frozen = false;
                if (_c.ReplayDirector != null && _c.ReplayDirector.StartManualReplay())
                {
                    // Advance to goal-side angle, scrub directly to the goal strike/net moment (~74% through clip),
                    // pause replay while letting the 0.45 s diagonal wipe complete cleanly (>30 frames at 60Hz) so zero wipe bar remains!
                    _c.ReplayDirector.CycleCameraAngle();
                    _c.ReplayDirector.ScrubNormalized(0.74f);
                    if (!_c.ReplayDirector.IsPaused) _c.ReplayDirector.TogglePlayPause();
                    for (int rf = 0; rf < 36; rf++) yield return null;
                    yield return Still("still_feel_goal_replay.png");
                    capturedStills.Add("still_feel_goal_replay.png");
                    _c.ReplayDirector.StopReplay();
                }
                _c.Seed = prevGoalSeed;
                Time.captureFramerate = prevGoalFps;
            }
            _c.HalfSeconds = origHalf;
            Debug.Log("[capture] evidence set-piece stills done; measuring 60Hz frame-loop intent-to-event latency");

            // 3. Measure REAL Unity frame-loop intent-to-event latency (both 60 Hz fixed-step frame count AND real CPU/Lavapipe Stopwatch ms).
            Time.captureFramerate = 60;
            double i2pPassMs = 0, i2pShotMs = 0, i2pTackleMs = 0;
            double i2pPassWallMs = 0, i2pShotWallMs = 0, i2pTackleWallMs = 0;
            bool i2pPassHit = false, i2pShotHit = false, i2pTackleHit = false;
            IEnumerator MeasureRealFrameLatency(ControlAction ctrlAct, bool isTackle, Action<double, double, bool> onDone)
            {
                _c.StartMatch(_c.Level);
                if (_c.BroadcastCamera != null) _c.BroadcastCamera.PenaltyCameraActive = false;
                _c.Frozen = true;
                // Let EaFcUiDirector.ConfigureStartedSession run on frame 0 BEFORE placing the scenario,
                // otherwise ApplyPreMatchSheetAtKickoff resets positions back to kickoff formation at tick 0!
                yield return null;
                int uid = _c.Session.ControlledId >= 0 ? _c.Session.ControlledId : 9;
                if (isTackle)
                    MatchScenarioBuilder.SetupTackleDuel(_c.Session.Sim, uid, 15);
                else
                    MatchScenarioBuilder.SetupOpenPlayCarrier(_c.Session.Sim, uid, uid == 9 ? 8 : 9);
                float actionPower = isTackle ? 0f : (ctrlAct == ControlAction.Shoot ? 0.55f : 0.35f);
                _c.Session.HumanSlots[0].Input = new OneShotControlInput(ctrlAct, actionPower);
                int pressEdgeTick = _c.Session.Sim.Tick;
                _c.SyncVisualTransformsImmediate();
                _c.BroadcastCamera.Snap();

                int frames = 0;
                bool fired = false;
                double simDt = _c.Session.Sim.Dt;
                var wallSw = System.Diagnostics.Stopwatch.StartNew();
                for (int f = 0; f < 30; f++)
                {
                    _c.Session.Advance(simDt, null, (f + 1) * simDt);
                    _c.SyncVisualTransformsImmediate();
                    _c.BroadcastCamera.UpdateNow((float)simDt, false);
                    yield return null;
                    frames++;
                    var ev = _c.Session.FrameEvents;
                    for (int i = 0; i < ev.Count; i++)
                    {
                        if (ev[i].PlayerId == uid &&
                            ((!isTackle && (ev[i].Type == MatchEventType.Pass || ev[i].Type == MatchEventType.Shot))
                             || (isTackle && ev[i].Type == MatchEventType.Tackle)))
                        {
                            fired = true;
                            break;
                        }
                    }
                    if (fired) break;
                }
                wallSw.Stop();
                _c.Frozen = false;
                if (!fired) Debug.LogError($"[capture] MeasureRealFrameLatency FAILED to trigger {ctrlAct} within 30 frames! uid={uid} ctrl={_c.Session.ControlledId} owner={_c.Session.Sim.State.Owner} phase={_c.Session.Sim.State.Phase} paused={_c.Session.Paused}");
                else Debug.Log($"[capture] MeasureRealFrameLatency action={ctrlAct} power={actionPower:F2} pressTick={pressEdgeTick} contactTick={_c.Session.Sim.Tick} frames={frames} simMs={frames * (1000.0 / 60.0):F2}");
                onDone(frames * (1000.0 / 60.0), wallSw.Elapsed.TotalMilliseconds, fired);
            }
            yield return MeasureRealFrameLatency(ControlAction.Pass, false, (ms, wms, ok) => { i2pPassMs = ms; i2pPassWallMs = wms; i2pPassHit = ok; });
            yield return MeasureRealFrameLatency(ControlAction.Shoot, false, (ms, wms, ok) => { i2pShotMs = ms; i2pShotWallMs = wms; i2pShotHit = ok; });
            yield return MeasureRealFrameLatency(ControlAction.Tackle, true, (ms, wms, ok) => { i2pTackleMs = ms; i2pTackleWallMs = wms; i2pTackleHit = ok; });

            // 4. Measure live Unity Camera.WorldToViewportPoint framing telemetry + 1-tick/frame steady-state GC over 180 frames (3.0 s).
            _c.StartMatch(_c.Level);
            if (_c.BroadcastCamera != null) _c.BroadcastCamera.PenaltyCameraActive = false;
            _c.FastForwardTo(240);
            _c.SyncVisualTransformsImmediate();
            _c.BroadcastCamera.Snap();
            yield return null;
            var liveCam = _c.BroadcastCamera.GetComponent<Camera>();
            int safeFrames = 0, totalLiveFrames = 300, mateSum = 0;
            GC.Collect();
            int steadyGen0Start = GC.CollectionCount(0);
            double liveDt = _c.Session.Sim.Dt;
            for (int f = 0; f < totalLiveFrames; f++)
            {
                _c.Session.Advance(liveDt, null, f * liveDt);
                _c.SyncVisualTransformsImmediate();
                _c.BroadcastCamera.UpdateNow((float)liveDt, false);
                yield return null;
                if (liveCam != null)
                {
                    Vector3 vp = liveCam.WorldToViewportPoint(_c.BallTransform.position);
                    if (vp.z > 0f && vp.x >= 0.06f && vp.x <= 0.94f && vp.y >= 0.08f && vp.y <= 0.92f) safeFrames++;
                    int ownerId = _c.Session.Sim.State.Owner;
                    int teamStart = (ownerId >= 11) ? 11 : 0;
                    int visMates = 0;
                    for (int pid = teamStart; pid < teamStart + 11; pid++)
                    {
                        if (pid == ownerId) continue; // exclude ball carrier from teammate visibility count
                        var pt = _c.PlayerTransform(pid);
                        if (pt == null) continue;
                        Vector3 pvp = liveCam.WorldToViewportPoint(pt.position + Vector3.up * 1.0f);
                        if (pvp.z > 0f && pvp.x >= 0.02f && pvp.x <= 0.98f && pvp.y >= 0.02f && pvp.y <= 0.98f) visMates++;
                    }
                    mateSum += visMates;
                }
            }
            int steadyGen0Delta = Math.Max(0, GC.CollectionCount(0) - steadyGen0Start);
            double liveSafeFramePct = 100.0 * safeFrames / totalLiveFrames;
            double liveMeanMates = (double)mateSum / totalLiveFrames;

            // 5. Unity Presentation-Layer Soak: 10 full matches routing events through Audio/VFX/HUD/Camera, checking
            // all 22 players + ball + camera for NaNs and verifying exactly 22 active player views after every rematch.
            const int soakMatches = 10;
            int matchesCompleted = 0, totalSoftlocks = 0, totalNans = 0, totalGen0 = 0, maxActiveViews = 0;
            int unityOffsideDecisions = 0, unityOffsideFreezeHits = 0;
            bool offsideTriggeredInBatch = false;
            Action<OffsideDecision> onSoakOffside = d =>
            {
                unityOffsideDecisions++;
                offsideTriggeredInBatch = true;
            };
            Action<OffsideCue> onSoakOffsideCue = cue =>
            {
                if (cue == OffsideCue.FreezeStart && _c.OffsidePassPoseShown)
                    unityOffsideFreezeHits++;
            };
            _c.OffsideSource.OnOffence += onSoakOffside;
            if (_c.Offside != null) _c.Offside.OnCue += onSoakOffsideCue;
            var frameTimesMs = new List<double>(2048);
            var frameSw = new System.Diagnostics.Stopwatch();
            Time.captureFramerate = 0;
            for (int mIdx = 0; mIdx < soakMatches; mIdx++)
            {
                _c.Seed = baseSeed + (ulong)(mIdx * 101);
                _c.HalfSeconds = 120f;
                _c.StartMatch(_c.Level);
                int views = _c.ActivePlayerViewCount();
                if (views > maxActiveViews) maxActiveViews = views;
                GC.Collect();
                int g0Start = GC.CollectionCount(0);
                int safetyFrames = 0;
                while (!_c.Session.IsFinished && safetyFrames < 900)
                {
                    frameSw.Restart();
                    offsideTriggeredInBatch = false;
                    for (int k = 0; k < 720 && !_c.Session.IsFinished; k++)
                    {
                        if (_c.Session.Sim.Phase == SimMatchPhase.HalfTime)
                            _c.Session.Sim.ResumeSecondHalf();
                        _c.Session.Advance(1.0 / 60.0, null, (safetyFrames * 720 + k) / 60.0);
                        _c.OffsidePassHistory.Record(_c.Session.Sim.State);
                        var fev = _c.Session.FrameEvents;
                        for (int ei = 0; ei < fev.Count; ei++)
                        {
                            if (fev[ei].Type == MatchEventType.Offside)
                                _c.OffsideSource.Process(fev[ei]);
                        }
                        if (offsideTriggeredInBatch) break;
                    }
                    _c.SyncVisualTransformsImmediate();
                    _c.BroadcastCamera.UpdateNow(1f / 60f, false);
                    yield return null;
                    if (offsideTriggeredInBatch && _c.Offside != null && _c.Offside.IsPlaying)
                    {
                        // Let the offside presentation reach FreezeStart cleanly before advancing more sim ticks,
                        // so OffsidePassHistory is never overwritten before BeginPassPose runs!
                        for (int of = 0; of < 90 && _c.Offside.IsPlaying && !_c.OffsideHold; of++)
                            yield return null;
                        if (_c.Offside.IsPlaying) _c.Offside.Skip();
                        yield return null;
                    }
                    frameSw.Stop();
                    frameTimesMs.Add(frameSw.Elapsed.TotalMilliseconds);
                    var stS = _c.Session.Sim.State;
                    var bPos = stS.Ball.Position;
                    if (float.IsNaN(bPos.X) || float.IsNaN(bPos.Y) || float.IsNaN(bPos.Z)) totalNans++;
                    for (int pid = 0; pid < MatchSimState.PlayerCount; pid++)
                    {
                        var pp = stS.Players[pid].Position;
                        if (float.IsNaN(pp.X) || float.IsNaN(pp.Z)) totalNans++;
                    }
                    var cp = _c.BroadcastCamera.transform.position;
                    if (float.IsNaN(cp.x) || float.IsNaN(cp.y) || float.IsNaN(cp.z)) totalNans++;
                    safetyFrames++;
                }
                if (_c.Session.IsFinished) matchesCompleted++;
                else totalSoftlocks++;
                totalGen0 += Math.Max(0, GC.CollectionCount(0) - g0Start);
            }
            _c.OffsideSource.OnOffence -= onSoakOffside;
            if (_c.Offside != null) _c.Offside.OnCue -= onSoakOffsideCue;

            frameTimesMs.Sort();
            double Pct(double p) => frameTimesMs.Count == 0 ? 0 : frameTimesMs[Math.Min(frameTimesMs.Count - 1, (int)(frameTimesMs.Count * p))];
            var stillListSb = new StringBuilder("[");
            for (int si = 0; si < capturedStills.Count; si++)
            {
                if (si > 0) stillListSb.Append(", ");
                stillListSb.Append('"').Append(capturedStills[si]).Append('"');
            }
            stillListSb.Append(']');
            string json = "{\n"
                + "  \"timestamp_utc\": \"" + DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ") + "\",\n"
                + "  \"latency_metric_note\": \"Fixed-step 60Hz Unity frame-loop intent-to-sim-event timing on headless Linux software Lavapipe (not M3 Metal display photon timing).\",\n"
                + "  \"soak_matches_requested\": " + soakMatches + ",\n"
                + "  \"soak_matches_completed\": " + matchesCompleted + ",\n"
                + "  \"max_active_player_views\": " + maxActiveViews + ",\n"
                + "  \"unity_exceptions\": " + unityExceptions + ",\n"
                + "  \"softlocks\": " + totalSoftlocks + ",\n"
                + "  \"nans\": " + totalNans + ",\n"
                + "  \"live_unity_camera_frames\": " + totalLiveFrames + ",\n"
                + "  \"live_unity_camera_safe_frame_pct\": " + liveSafeFramePct.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + ",\n"
                + "  \"live_unity_camera_mean_teammates\": " + liveMeanMates.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + ",\n"
                + "  \"unity_steady_gen0_delta\": " + steadyGen0Delta + ",\n"
                + "  \"unity_frame_loop_intent_to_event_pass_hit\": " + (i2pPassHit ? "true" : "false") + ",\n"
                + "  \"unity_frame_loop_intent_to_event_shot_hit\": " + (i2pShotHit ? "true" : "false") + ",\n"
                + "  \"unity_frame_loop_intent_to_event_tackle_hit\": " + (i2pTackleHit ? "true" : "false") + ",\n"
                + "  \"unity_frame_loop_intent_to_event_pass_ms\": " + i2pPassMs.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + ",\n"
                + "  \"unity_frame_loop_intent_to_event_shot_ms\": " + i2pShotMs.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + ",\n"
                + "  \"unity_frame_loop_intent_to_event_tackle_ms\": " + i2pTackleMs.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + ",\n"
                + "  \"unity_frame_loop_wall_ms_pass\": " + i2pPassWallMs.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + ",\n"
                + "  \"unity_frame_loop_wall_ms_shot\": " + i2pShotWallMs.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + ",\n"
                + "  \"unity_frame_loop_wall_ms_tackle\": " + i2pTackleWallMs.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + ",\n"
                + "  \"unity_gc_gen0_delta\": " + totalGen0 + ",\n"
                + "  \"unity_offside_decisions\": " + unityOffsideDecisions + ",\n"
                + "  \"unity_offside_freeze_hits\": " + unityOffsideFreezeHits + ",\n"
                + "  \"unity_frame_ms_p50\": " + Pct(0.50).ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + ",\n"
                + "  \"unity_frame_ms_p95\": " + Pct(0.95).ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + ",\n"
                + "  \"unity_frame_ms_p99\": " + Pct(0.99).ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + ",\n"
                + "  \"set_piece_stills_captured\": " + stillListSb.ToString() + "\n"
                + "}\n";
            File.WriteAllText(Path.Combine(OutputDir, "unity_soak_report.json"), json);
            Application.logMessageReceived -= OnLog;
            Debug.Log("[capture] -spGameplayEvidence DONE: " + json.Replace("\n", " "));
            Application.Quit(0);
        }

        private static void Save(string path)
        {
            var tex = ScreenCapture.CaptureScreenshotAsTexture();
            File.WriteAllBytes(path, tex.EncodeToPNG());
            Destroy(tex);
        }

        private sealed class SyntheticChargeInput : IHumanInputSource
        {
            private bool _sent;
            public ControlIntent Read(SinglePlayerMatchSession session, HumanSlot slot, in ControlContext ctx)
            {
                if (_sent) return default;
                _sent = true;
                return new ControlIntent { Action = ControlAction.Shoot, Power = 0.72f, Aim = new ControlVec2(0f, 1f) };
            }
        }

        private sealed class OneShotControlInput : IHumanInputSource
        {
            private readonly ControlAction _action;
            private readonly float _power;
            private readonly ControlVec2 _aim;
            private bool _sent;
            public OneShotControlInput(ControlAction action, float power, ControlVec2? aim = null)
            {
                _action = action;
                _power = power;
                _aim = aim ?? new ControlVec2(1f, 0f);
            }
            public ControlIntent Read(SinglePlayerMatchSession session, HumanSlot slot, in ControlContext ctx)
            {
                if (_sent) return default;
                _sent = true;
                return new ControlIntent { Action = _action, Power = _power, Aim = _aim };
            }
        }
    }
}
