using System;
using System.Collections.Generic;

namespace OpenFifa.Core
{
    /// <summary>Highlight categories auto-bookmarked by <see cref="MatchReplayBuffer"/>.</summary>
    public enum ReplayHighlightKind
    {
        Goal = 0,
        PostHit = 1,
        CrossbarHit = 2,
        Save = 3,
        SkillMove = 4,
    }

    /// <summary>Lightweight per-player snapshot inside a <see cref="ReplayTickFrame"/>.</summary>
    public struct ReplayPlayerFrame
    {
        public SimVec3 Position;
        public float Yaw;
        public float Speed;
        public AnimActionKind ActionKind;
        public float AnimNormalized;
    }

    /// <summary>One tick of ball + 22 player animation state stored in <see cref="MatchReplayBuffer"/>.</summary>
    public struct ReplayTickFrame
    {
        public int Tick;
        public float SimTime;
        public float Clock;
        public int Half;
        public SimMatchPhase Phase;
        public SimVec3 BallPosition;
        public SimVec3 BallVelocity;
        public SimVec3 BallSpin;
        public int OwnerId;
        public SimTeam PossessionTeam;
        public ReplayPlayerFrame[] Players;

        public static ReplayTickFrame Create() => new ReplayTickFrame
        {
            OwnerId = -1,
            PossessionTeam = SimTeam.None,
            Players = new ReplayPlayerFrame[MatchSimState.PlayerCount],
        };
    }

    /// <summary>Auto-bookmarked replay highlight clip window.</summary>
    public struct ReplayHighlightClip
    {
        public int Id;
        public ReplayHighlightKind Kind;
        public int EventTick;
        public float EventTime;
        public float StartTime;
        public float EndTime;
        public int PrimaryPlayerId;
        public int SecondaryPlayerId;
        public SimTeam Team;
        public SimVec3 FocalPoint;
        public float Importance;
    }

    /// <summary>
    /// Pre-allocated fixed-capacity ring buffer (default 360 ticks = 6.0 s @ 60 Hz) recording ball and 22-player
    /// transforms/actions with zero GC allocation per tick in <see cref="Record"/>, plus highlight bookmarks and
    /// interpolated playback queries.
    /// </summary>
    public sealed class MatchReplayBuffer
    {
        public const int DefaultCapacity = 360;
        public const int MaxBookmarks = 32;
        public const float DefaultPreEventSeconds = 3.5f;
        public const float DefaultPostEventSeconds = 1.5f;

        private readonly ReplayTickFrame[] _frames;
        private readonly List<ReplayHighlightClip> _bookmarks = new List<ReplayHighlightClip>(MaxBookmarks);
        private int _writeIndex;
        private int _count;
        private int _nextBookmarkId = 1;

        public MatchReplayBuffer(int capacity = DefaultCapacity)
        {
            if (capacity < 2) throw new ArgumentOutOfRangeException(nameof(capacity), "Replay capacity must be at least 2 frames.");
            Capacity = capacity;
            _frames = new ReplayTickFrame[capacity];
            for (int i = 0; i < capacity; i++)
                _frames[i] = ReplayTickFrame.Create();
        }

        public int Capacity { get; }
        public int Count => _count;
        public IReadOnlyList<ReplayHighlightClip> Bookmarks => _bookmarks;

        public float EarliestTime => _count > 0 ? _frames[OldestSlotIndex()].SimTime : 0f;
        public float LatestTime => _count > 0 ? _frames[NewestSlotIndex()].SimTime : 0f;

        public void Clear()
        {
            _writeIndex = 0;
            _count = 0;
            _bookmarks.Clear();
        }

        /// <summary>
        /// Records the current sim state and animation actions into the next ring slot. Zero heap allocation.
        /// </summary>
        public void Record(MatchSim sim, SimAnimActionTracker anim = null, IReadOnlyList<MatchEvent> events = null)
        {
            if (sim == null) return;
            var s = sim.State;
            float simTime = s.Tick * sim.Dt;

            ref ReplayTickFrame dst = ref _frames[_writeIndex];
            dst.Tick = s.Tick;
            dst.SimTime = simTime;
            dst.Clock = s.Clock;
            dst.Half = s.Half;
            dst.Phase = s.Phase;
            dst.BallPosition = s.Ball.Position;
            dst.BallVelocity = s.Ball.Velocity;
            dst.BallSpin = s.Ball.Spin;
            dst.OwnerId = s.Owner;
            dst.PossessionTeam = s.PossessionTeam;

            var players = dst.Players;
            for (int i = 0; i < MatchSimState.PlayerCount; i++)
            {
                ref readonly var sp = ref s.Players[i];
                AnimActionKind kind = AnimActionKind.None;
                float norm;
                if (anim != null)
                {
                    var act = anim.Get(i);
                    if (!act.IsNone)
                    {
                        kind = act.Kind;
                        norm = SimMath.Clamp01((simTime - (act.ContactTime - 0.30f)) / 0.80f);
                    }
                    else
                    {
                        float rate = sp.Speed > 0.25f ? 1.5f : 0.4f;
                        norm = (simTime * rate) % 1f;
                        if (norm < 0f) norm += 1f;
                    }
                }
                else
                {
                    kind = InferActionKind(in sp);
                    float rate = sp.Speed > 0.25f ? 1.5f : 0.4f;
                    norm = (simTime * rate) % 1f;
                    if (norm < 0f) norm += 1f;
                }

                players[i].Position = sp.Position;
                players[i].Yaw = sp.Facing;
                players[i].Speed = sp.Speed;
                players[i].ActionKind = kind;
                players[i].AnimNormalized = norm;
            }

            _writeIndex = (_writeIndex + 1) % Capacity;
            if (_count < Capacity) _count++;

            if (events != null)
            {
                for (int i = 0; i < events.Count; i++)
                    TryBookmark(events[i], sim.Dt);
            }
        }

        private static AnimActionKind InferActionKind(in SimPlayer p)
        {
            if (p.ActionState == SimPlayerActionState.Sliding) return AnimActionKind.SlideTackle;
            if (p.ActionState == SimPlayerActionState.Grounded) return AnimActionKind.Fall;
            if (p.ActionState == SimPlayerActionState.WindUp)
                return SimAnimActionTracker.KindOf(p.PendingAction, 0.2f);
            return AnimActionKind.None;
        }

        private void TryBookmark(in MatchEvent e, float dt)
        {
            ReplayHighlightKind kind;
            float importance;
            switch (e.Type)
            {
                case MatchEventType.Goal:
                    kind = ReplayHighlightKind.Goal;
                    importance = 1.0f;
                    break;
                case MatchEventType.PostHit:
                    kind = ReplayHighlightKind.PostHit;
                    importance = 0.85f;
                    break;
                case MatchEventType.CrossbarHit:
                    kind = ReplayHighlightKind.CrossbarHit;
                    importance = 0.85f;
                    break;
                case MatchEventType.Save:
                    kind = ReplayHighlightKind.Save;
                    importance = 0.75f;
                    break;
                case MatchEventType.SkillMove:
                    kind = ReplayHighlightKind.SkillMove;
                    importance = 0.55f;
                    break;
                default:
                    return;
            }

            if (_bookmarks.Count >= MaxBookmarks) _bookmarks.RemoveAt(0);
            float eventTime = e.Tick * dt;
            float earliest = EarliestTime;
            float start = eventTime - DefaultPreEventSeconds;
            if (start < earliest) start = earliest;
            _bookmarks.Add(new ReplayHighlightClip
            {
                Id = _nextBookmarkId++,
                Kind = kind,
                EventTick = e.Tick,
                EventTime = eventTime,
                StartTime = start,
                EndTime = eventTime + DefaultPostEventSeconds,
                PrimaryPlayerId = e.PlayerId,
                SecondaryPlayerId = e.OtherPlayerId,
                Team = e.Team,
                FocalPoint = e.Position,
                Importance = importance,
            });
        }

        public bool TryGetLatestBookmark(out ReplayHighlightClip clip)
        {
            if (_bookmarks.Count == 0)
            {
                clip = default;
                return false;
            }
            clip = _bookmarks[_bookmarks.Count - 1];
            return true;
        }

        /// <summary>Fills <paramref name="destination"/> with bookmarks whose event time lies inside the currently buffered window.</summary>
        public int GetPlayableBookmarks(List<ReplayHighlightClip> destination)
        {
            if (destination == null) throw new ArgumentNullException(nameof(destination));
            destination.Clear();
            if (_count == 0) return 0;
            float minT = EarliestTime;
            float maxT = LatestTime;
            for (int i = 0; i < _bookmarks.Count; i++)
            {
                var c = _bookmarks[i];
                if (c.EventTime >= minT - 1e-4f && c.EventTime <= maxT + 1e-4f)
                    destination.Add(c);
            }
            return destination.Count;
        }

        /// <summary>Interpolated query at <paramref name="replayTime"/> (sim seconds) into caller-provided frame (zero allocation).</summary>
        public bool SampleFrame(float replayTime, ref ReplayTickFrame destination)
        {
            if (_count == 0) return false;
            if (destination.Players == null || destination.Players.Length < MatchSimState.PlayerCount)
                destination.Players = new ReplayPlayerFrame[MatchSimState.PlayerCount];

            if (_count == 1)
            {
                CopyFrame(in _frames[OldestSlotIndex()], ref destination);
                return true;
            }

            int oldest = OldestSlotIndex();
            int newest = NewestSlotIndex();
            float tMin = _frames[oldest].SimTime;
            float tMax = _frames[newest].SimTime;
            if (replayTime <= tMin)
            {
                CopyFrame(in _frames[oldest], ref destination);
                return true;
            }
            if (replayTime >= tMax)
            {
                CopyFrame(in _frames[newest], ref destination);
                return true;
            }

            // Binary search over chronological age indices [0 .. _count - 1].
            int lo = 0, hi = _count - 1;
            while (lo + 1 < hi)
            {
                int mid = (lo + hi) >> 1;
                float tm = _frames[AgeToSlot(mid)].SimTime;
                if (tm <= replayTime) lo = mid;
                else hi = mid;
            }

            ref readonly var a = ref _frames[AgeToSlot(lo)];
            ref readonly var b = ref _frames[AgeToSlot(hi)];
            float span = b.SimTime - a.SimTime;
            float alpha = span > 1e-6f ? SimMath.Clamp01((replayTime - a.SimTime) / span) : 0f;

            destination.Tick = alpha < 0.5f ? a.Tick : b.Tick;
            destination.SimTime = SimMath.Lerp(a.SimTime, b.SimTime, alpha);
            destination.Clock = SimMath.Lerp(a.Clock, b.Clock, alpha);
            destination.Half = alpha < 0.5f ? a.Half : b.Half;
            destination.Phase = alpha < 0.5f ? a.Phase : b.Phase;
            destination.BallPosition = SimVec3.Lerp(a.BallPosition, b.BallPosition, alpha);
            destination.BallVelocity = SimVec3.Lerp(a.BallVelocity, b.BallVelocity, alpha);
            destination.BallSpin = SimVec3.Lerp(a.BallSpin, b.BallSpin, alpha);
            destination.OwnerId = alpha < 0.5f ? a.OwnerId : b.OwnerId;
            destination.PossessionTeam = alpha < 0.5f ? a.PossessionTeam : b.PossessionTeam;

            var dstPlayers = destination.Players;
            var pa = a.Players;
            var pb = b.Players;
            for (int i = 0; i < MatchSimState.PlayerCount; i++)
            {
                dstPlayers[i].Position = SimVec3.Lerp(pa[i].Position, pb[i].Position, alpha);
                dstPlayers[i].Yaw = SimMath.WrapAngle(pa[i].Yaw + SimMath.DeltaAngle(pa[i].Yaw, pb[i].Yaw) * alpha);
                dstPlayers[i].Speed = SimMath.Lerp(pa[i].Speed, pb[i].Speed, alpha);
                dstPlayers[i].ActionKind = alpha < 0.5f ? pa[i].ActionKind : pb[i].ActionKind;

                float na = pa[i].AnimNormalized;
                float nb = pb[i].AnimNormalized;
                if (pa[i].ActionKind == AnimActionKind.None && pb[i].ActionKind == AnimActionKind.None && nb < na)
                {
                    float wrapped = na + (nb + 1f - na) * alpha;
                    dstPlayers[i].AnimNormalized = wrapped >= 1f ? wrapped - 1f : wrapped;
                }
                else
                {
                    dstPlayers[i].AnimNormalized = SimMath.Lerp(na, nb, alpha);
                }
            }
            return true;
        }

        /// <summary>Convenience interpolated query returning a newly allocated <see cref="ReplayTickFrame"/> copy.</summary>
        public ReplayTickFrame SampleFrame(float replayTime)
        {
            var frame = ReplayTickFrame.Create();
            if (!SampleFrame(replayTime, ref frame)) return default;
            return frame;
        }

        private int OldestSlotIndex() => _count < Capacity ? 0 : _writeIndex;
        private int NewestSlotIndex() => (_writeIndex - 1 + Capacity) % Capacity;
        private int AgeToSlot(int ageIndex) => (OldestSlotIndex() + ageIndex) % Capacity;

        private static void CopyFrame(in ReplayTickFrame src, ref ReplayTickFrame dst)
        {
            dst.Tick = src.Tick;
            dst.SimTime = src.SimTime;
            dst.Clock = src.Clock;
            dst.Half = src.Half;
            dst.Phase = src.Phase;
            dst.BallPosition = src.BallPosition;
            dst.BallVelocity = src.BallVelocity;
            dst.BallSpin = src.BallSpin;
            dst.OwnerId = src.OwnerId;
            dst.PossessionTeam = src.PossessionTeam;
            Array.Copy(src.Players, 0, dst.Players, 0, MatchSimState.PlayerCount);
        }
    }
}
