using System;

namespace OpenFifa.Core
{
    /// <summary>Camera angle presets for instant replays.</summary>
    public enum ReplayCameraMode
    {
        BroadcastSlowMo = 0,
        BehindGoalLow = 1,
        ReverseGoalLine = 2,
        HeroOrbit = 3,
    }

    /// <summary>Camera position, look-at target, FOV and orientation in world coordinates.</summary>
    public struct ReplayCameraPose
    {
        public SimVec3 Position;
        public SimVec3 LookAt;
        public float FieldOfView;
        public float YawDegrees;
        public float PitchDegrees;
    }

    /// <summary>
    /// Pure-C# multi-angle camera solver for instant replays. Computes smooth positions and look-at targets for
    /// <see cref="ReplayCameraMode.BroadcastSlowMo"/>, <see cref="ReplayCameraMode.BehindGoalLow"/>,
    /// <see cref="ReplayCameraMode.ReverseGoalLine"/>, and <see cref="ReplayCameraMode.HeroOrbit"/>, clamped inside
    /// pitch and stadium stand bounds.
    /// </summary>
    public static class ReplayCameraAngles
    {
        public const float MinHeight = 0.35f;
        public const float MaxLowCameraHeight = 16.0f;
        public const float MaxBroadcastCameraHeight = 25.5f;

        public static ReplayCameraPose ComputePose(ReplayCameraMode mode, in ReplayTickFrame frame,
            int focusPlayerId = -1, float normalizedProgress = 0.5f, PitchSpec pitch = null, StadiumLayout layout = null)
        {
            pitch = pitch ?? PitchSpec.Standard;
            float u = SimMath.Clamp01(normalizedProgress);
            float smooth = u * u * (3f - 2f * u);

            SimVec3 ball = frame.BallPosition;
            SimVec3 hero = ball;
            float heroFacing = 0f;
            bool hasFocus = focusPlayerId >= 0 && focusPlayerId < MatchSimState.PlayerCount
                            && frame.Players != null && frame.Players.Length > focusPlayerId;
            if (hasFocus)
            {
                hero = frame.Players[focusPlayerId].Position;
                heroFacing = frame.Players[focusPlayerId].Yaw;
            }

            SimVec3 pos;
            SimVec3 lookAt;
            float fov;
            bool allowGantry = false;

            switch (mode)
            {
                case ReplayCameraMode.BroadcastSlowMo:
                {
                    allowGantry = true;
                    SimVec3 focus = hasFocus ? SimVec3.Lerp(ball, hero, 0.25f) : ball;
                    float fx = SimMath.Clamp(focus.X, -pitch.HalfWidth, pitch.HalfWidth);
                    float fz = SimMath.Clamp(focus.Z, -pitch.HalfLength, pitch.HalfLength);
                    float height = 22f - 3f * smooth;
                    BroadcastRig.Pose(fx, fz, pitch.HalfWidth, pitch.HalfLength, height,
                        28f, 14f, 24f, BroadcastFraming.BallScreenFromTop, 28f,
                        out float camX, out float camY, out float camZ, out _, out _);
                    pos = new SimVec3(camX, camY, camZ);
                    lookAt = new SimVec3(fx, SimMath.Clamp(ball.Y * 0.5f, 0.2f, 2.5f), fz);
                    fov = 24f - 2f * smooth;
                    break;
                }

                case ReplayCameraMode.BehindGoalLow:
                {
                    int goalSign = ball.Z >= 0f ? 1 : -1;
                    float panX = SimMath.Clamp(-ball.X * 0.25f, -5.5f, 5.5f) + SimMath.Lerp(-1.2f, 1.2f, smooth);
                    float camZ = goalSign * (pitch.HalfLength + 4.2f);
                    float camY = 1.55f + 0.35f * smooth;
                    pos = new SimVec3(panX, camY, camZ);
                    SimVec3 target = hasFocus ? SimVec3.Lerp(ball, hero, 0.2f) : ball;
                    lookAt = new SimVec3(
                        SimMath.Clamp(target.X, -pitch.HalfWidth * 0.8f, pitch.HalfWidth * 0.8f),
                        SimMath.Clamp(target.Y + 0.35f, 0.5f, 4.0f),
                        SimMath.Clamp(target.Z, -pitch.HalfLength, pitch.HalfLength));
                    fov = 40f;
                    break;
                }

                case ReplayCameraMode.ReverseGoalLine:
                {
                    int goalSign = ball.Z >= 0f ? 1 : -1;
                    float sideSign = ball.X >= 0f ? -1f : 1f;
                    float camX = sideSign * SimMath.Min(13.5f, pitch.HalfWidth * 0.42f);
                    float camZ = goalSign * (pitch.HalfLength + 2.0f) - goalSign * (0.8f * smooth);
                    float camY = 3.0f + 0.9f * smooth;
                    pos = new SimVec3(camX, camY, camZ);
                    SimVec3 target = hasFocus ? SimVec3.Lerp(ball, hero, 0.35f) : ball;
                    lookAt = new SimVec3(
                        SimMath.Clamp(target.X, -pitch.HalfWidth * 0.85f, pitch.HalfWidth * 0.85f),
                        SimMath.Clamp(target.Y + 0.6f, 0.6f, 4.0f),
                        SimMath.Clamp(target.Z, -pitch.HalfLength + 1f, pitch.HalfLength - 1f));
                    fov = 36f;
                    break;
                }

                case ReplayCameraMode.HeroOrbit:
                default:
                {
                    SimVec3 center = hasFocus ? hero : ball;
                    float radius = SimMath.Lerp(6.2f, 4.6f, smooth);
                    float startAngle = heroFacing + SimMath.Pi * 0.35f;
                    float angle = startAngle + 1.55f * smooth;
                    float height = 2.0f + 0.65f * (float)Math.Sin(Math.PI * smooth);
                    pos = new SimVec3(
                        center.X + (float)Math.Sin(angle) * radius,
                        height,
                        center.Z + (float)Math.Cos(angle) * radius);
                    SimVec3 eyeTarget = new SimVec3(center.X, 1.15f, center.Z);
                    lookAt = SimVec3.Lerp(eyeTarget, new SimVec3(ball.X, SimMath.Clamp(ball.Y + 0.25f, 0.25f, 3.0f), ball.Z), 0.25f);
                    fov = 44f;
                    break;
                }
            }

            pos = ClampToStadiumBounds(pos, pitch, layout, allowGantry);
            return BuildPose(pos, lookAt, fov);
        }

        /// <summary>
        /// Clamps <paramref name="pos"/> strictly inside the stadium perimeter (between stands and below roof),
        /// pulling radially inward if the point would enter stand or ad-board geometry.
        /// </summary>
        public static SimVec3 ClampToStadiumBounds(SimVec3 pos, PitchSpec pitch, StadiumLayout layout = null,
            bool allowBroadcastGantry = false)
        {
            pitch = pitch ?? PitchSpec.Standard;
            float sidePad = layout != null ? Math.Max(1f, layout.Spec.SideSetback - 0.6f) : 7.2f;
            float endPad = layout != null ? Math.Max(1f, layout.Spec.EndSetback - 0.6f) : 7.2f;

            float minX = -(pitch.HalfWidth + sidePad);
            float maxX = allowBroadcastGantry && layout != null
                ? pitch.HalfWidth + layout.Spec.BroadcastCameraMaxDepth - 0.5f
                : (allowBroadcastGantry ? pitch.HalfWidth + 32.0f : pitch.HalfWidth + sidePad);
            float minZ = -(pitch.HalfLength + endPad);
            float maxZ = pitch.HalfLength + endPad;
            float maxY = allowBroadcastGantry ? MaxBroadcastCameraHeight : MaxLowCameraHeight;

            float x = SimMath.Clamp(pos.X, minX, maxX);
            float y = SimMath.Clamp(pos.Y, MinHeight, maxY);
            float z = SimMath.Clamp(pos.Z, minZ, maxZ);

            // Keep pitch-side low cameras clear of ad boards (BoardSetback = 4.5m, BoardHeight = 0.9m).
            if (!allowBroadcastGantry)
            {
                float boardSetback = layout != null ? layout.Spec.BoardSetback : 4.5f;
                float boardHeight = layout != null ? layout.Spec.BoardHeight : 0.9f;
                float boardThickness = layout != null ? layout.Spec.BoardThickness : 0.25f;
                bool inSideBoard = Math.Abs(x) >= pitch.HalfWidth + boardSetback - 0.35f
                                   && Math.Abs(x) <= pitch.HalfWidth + boardSetback + boardThickness + 0.35f;
                bool inEndBoard = Math.Abs(z) >= pitch.HalfLength + boardSetback - 0.35f
                                  && Math.Abs(z) <= pitch.HalfLength + boardSetback + boardThickness + 0.35f;
                if ((inSideBoard || inEndBoard) && y < boardHeight + 0.45f)
                    y = boardHeight + 0.45f;
            }

            if (layout != null && StadiumSkyline.InsideSolid(layout, x, y, z))
            {
                for (int step = 1; step <= 16; step++)
                {
                    float s = 1f - step / 16f;
                    float cx = x * s;
                    float cz = z * s;
                    if (!StadiumSkyline.InsideSolid(layout, cx, y, cz))
                    {
                        x = cx;
                        z = cz;
                        break;
                    }
                }
            }

            return new SimVec3(x, y, z);
        }

        /// <summary>Exponentially smooths from <paramref name="current"/> toward <paramref name="target"/> over <paramref name="dt"/>.</summary>
        public static ReplayCameraPose SmoothPose(in ReplayCameraPose current, in ReplayCameraPose target, float smoothTime, float dt)
        {
            if (dt <= 0f || smoothTime <= 1e-4f) return target;
            float alpha = 1f - (float)Math.Exp(-dt / smoothTime);
            SimVec3 pos = SimVec3.Lerp(current.Position, target.Position, alpha);
            SimVec3 look = SimVec3.Lerp(current.LookAt, target.LookAt, alpha);
            float fov = SimMath.Lerp(current.FieldOfView, target.FieldOfView, alpha);
            return BuildPose(pos, look, fov);
        }

        private static ReplayCameraPose BuildPose(SimVec3 pos, SimVec3 lookAt, float fov)
        {
            SimVec3 delta = lookAt - pos;
            float horiz = SimMath.Sqrt(delta.X * delta.X + delta.Z * delta.Z);
            float yawDeg = horiz > 1e-4f ? (float)(Math.Atan2(delta.X, delta.Z) * 180.0 / Math.PI) : 0f;
            float pitchDeg = horiz > 1e-4f ? (float)(Math.Atan2(-delta.Y, horiz) * 180.0 / Math.PI) : 0f;
            return new ReplayCameraPose
            {
                Position = pos,
                LookAt = lookAt,
                FieldOfView = fov,
                YawDegrees = yawDeg,
                PitchDegrees = pitchDeg,
            };
        }
    }
}
