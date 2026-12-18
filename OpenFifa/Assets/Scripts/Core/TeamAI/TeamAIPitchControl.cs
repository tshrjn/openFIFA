using System;

namespace OpenFifa.Core
{
    /// <summary>
    /// Spearman-style pitch control on a coarse grid (default 32 x 21 cells).
    /// Each cell stores the probability that team 0 controls it, from the difference between the two teams'
    /// fastest times to intercept (reaction time, then a straight run at top speed), passed through a logistic.
    /// The grid is time-sliced: UpdateSlice refreshes a few rows per call so a full refresh spreads over
    /// several 10 Hz decision ticks. No allocations after construction.
    /// </summary>
    public sealed class TeamAIPitchControl
    {
        public const float DefaultReaction = 0.7f;
        /// <summary>Spearman's sigma for time-to-intercept uncertainty (s).</summary>
        public const float Sigma = 0.45f;
        private static readonly float LogisticK = (float)(Math.PI / (Math.Sqrt(3.0) * Sigma));

        public readonly int Cols;
        public readonly int Rows;
        private readonly float[] _control;
        private readonly float _cellW;
        private readonly float _cellL;
        private readonly PitchSpec _pitch;
        private int _nextRow;
        // Precomputed per-slice player kinematics for zero-alloc, struct-copy-free grid evaluation.
        private readonly float[] _px = new float[TeamAIWorld.MaxPlayers];
        private readonly float[] _pz = new float[TeamAIWorld.MaxPlayers];
        private readonly float[] _invSpeedSq = new float[TeamAIWorld.MaxPlayers];
        private readonly int[] _team = new int[TeamAIWorld.MaxPlayers];
        private int _activeCount;

        /// <summary>Number of completed full-grid sweeps.</summary>
        public int Sweeps { get; private set; }

        public TeamAIPitchControl(PitchSpec pitch, int cols = 32, int rows = 21)
        {
            _pitch = pitch;
            Cols = cols;
            Rows = rows;
            _control = new float[cols * rows];
            for (int i = 0; i < _control.Length; i++) _control[i] = 0.5f;
            _cellL = pitch.Length / cols;
            _cellW = pitch.Width / rows;
        }

        /// <summary>World centre of a cell. Columns run along Z, rows across X.</summary>
        public SimVec3 CellCentre(int col, int row) => new SimVec3(
            -_pitch.HalfWidth + (row + 0.5f) * _cellW, 0f, -_pitch.HalfLength + (col + 0.5f) * _cellL);

        /// <summary>Refresh `rowCount` rows (wrapping). Returns true when a full sweep completed.</summary>
        public bool UpdateSlice(TeamAIWorld world, int rowCount)
        {
            PrepareSlice(world);
            bool completed = false;
            for (int r = 0; r < rowCount; r++)
            {
                UpdateRow(_nextRow);
                _nextRow++;
                if (_nextRow >= Rows)
                {
                    _nextRow = 0;
                    Sweeps++;
                    completed = true;
                }
            }
            return completed;
        }

        public void RebuildAll(TeamAIWorld world)
        {
            PrepareSlice(world);
            for (int r = 0; r < Rows; r++) UpdateRow(r);
            _nextRow = 0;
            Sweeps++;
        }

        private void PrepareSlice(TeamAIWorld world)
        {
            var players = world.Players;
            int n = world.PlayerCount;
            int count = 0;
            for (int i = 0; i < n; i++)
            {
                ref readonly var p = ref players[i];
                if (!p.Active) continue;
                _px[count] = p.Position.X + p.Velocity.X * DefaultReaction;
                _pz[count] = p.Position.Z + p.Velocity.Z * DefaultReaction;
                float sp = p.MaxSpeed > 0.5f ? p.MaxSpeed : 0.5f;
                float inv = 1f / sp;
                _invSpeedSq[count] = inv * inv;
                _team[count] = p.Team;
                count++;
            }
            _activeCount = count;
        }

        private void UpdateRow(int row)
        {
            float cellX = -_pitch.HalfWidth + (row + 0.5f) * _cellW;
            float baseZ = -_pitch.HalfLength + 0.5f * _cellL;
            int rowOff = row * Cols;
            int count = _activeCount;
            for (int c = 0; c < Cols; c++)
            {
                float cellZ = baseZ + c * _cellL;
                float run0Sq = 998001f, run1Sq = 998001f;
                for (int k = 0; k < count; k++)
                {
                    float dx = cellX - _px[k];
                    float dz = cellZ - _pz[k];
                    float rSq = (dx * dx + dz * dz) * _invSpeedSq[k];
                    if (_team[k] == 0) { if (rSq < run0Sq) run0Sq = rSq; }
                    else if (rSq < run1Sq) run1Sq = rSq;
                }
                float t0 = DefaultReaction + (float)Math.Sqrt(run0Sq);
                float t1 = DefaultReaction + (float)Math.Sqrt(run1Sq);
                _control[rowOff + c] = TeamAIMath.Sigmoid(LogisticK * (t1 - t0));
            }
        }

        /// <summary>Probability that `team` controls the grid cell containing the point (nearest cell).</summary>
        public float ControlAt(int team, SimVec3 p)
        {
            int c = (int)((p.Z + _pitch.HalfLength) / _cellL);
            int r = (int)((p.X + _pitch.HalfWidth) / _cellW);
            if (c < 0) c = 0; else if (c >= Cols) c = Cols - 1;
            if (r < 0) r = 0; else if (r >= Rows) r = Rows - 1;
            float v = _control[r * Cols + c];
            return team == 0 ? v : 1f - v;
        }

        /// <summary>Raw team-0 value for a cell (tests, debug views).</summary>
        public float CellValue(int col, int row) => _control[row * Cols + col];

        /// <summary>
        /// Exact pitch control for `team` at a point, with an optional ball arrival time (players who would
        /// arrive before the ball wait for it) and an optional player excluded (e.g. the passer).
        /// </summary>
        public static float Evaluate(TeamAIWorld world, int team, SimVec3 point, float ballArrival, int excludeIndex)
        {
            float v = EvaluateTeam0(world, point, ballArrival, excludeIndex);
            return team == 0 ? v : 1f - v;
        }

        private static float EvaluateTeam0(TeamAIWorld world, SimVec3 point, float ballArrival, int excludeIndex)
        {
            float run0Sq = 998001f, run1Sq = 998001f;
            var players = world.Players;
            int n = world.PlayerCount;
            for (int i = 0; i < n; i++)
            {
                if (i == excludeIndex) continue;
                ref readonly var p = ref players[i];
                if (!p.Active) continue;
                float dx = point.X - (p.Position.X + p.Velocity.X * DefaultReaction);
                float dz = point.Z - (p.Position.Z + p.Velocity.Z * DefaultReaction);
                float sp = p.MaxSpeed > 0.5f ? p.MaxSpeed : 0.5f;
                float rSq = (dx * dx + dz * dz) / (sp * sp);
                if (p.Team == 0) { if (rSq < run0Sq) run0Sq = rSq; }
                else if (rSq < run1Sq) run1Sq = rSq;
            }
            float t0 = DefaultReaction + (float)Math.Sqrt(run0Sq);
            float t1 = DefaultReaction + (float)Math.Sqrt(run1Sq);
            // Both sides there before the ball: whoever is closer still gets first contact (a receiver with his
            // marker 1.5 m away is not a coin flip), at half strength since both can contest it.
            if (t0 < ballArrival && t1 < ballArrival) return 0.5f + 0.5f * (TeamAIMath.Sigmoid(LogisticK * (t1 - t0)) - 0.5f);
            if (t0 < ballArrival) t0 = ballArrival;
            if (t1 < ballArrival) t1 = ballArrival;
            return TeamAIMath.Sigmoid(LogisticK * (t1 - t0));
        }
    }
}
