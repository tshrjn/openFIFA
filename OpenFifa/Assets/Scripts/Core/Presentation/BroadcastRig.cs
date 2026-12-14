using System;

namespace OpenFifa.Core
{
    /// <summary>
    /// Engine-free placement of the side-on broadcast camera: a fixed height, a depth behind the near touchline that
    /// follows the play across the pitch, and a pitch (downward tilt) held inside
    /// [<see cref="MinPitchDegrees"/>, <see cref="MaxPitchDegrees"/>].
    ///
    /// The old rig sat on a fixed line 28 m back and aimed straight at the play, so its tilt ran from ~9 deg (far
    /// touchline) to ~38 deg (near touchline, close to overhead). Here the camera rides back towards the main stand
    /// when play is on the near side and forward over the lower tier when it is on the far side, so the slant
    /// distance (player size) and the tilt both stay steady; whatever tilt is left over is clamped and the ball simply
    /// sits a little higher or lower in the frame.
    /// </summary>
    public static class BroadcastRig
    {
        /// <summary>Tilt range below the horizon (degrees).</summary>
        public const float MinPitchDegrees = 22f, MaxPitchDegrees = 30f;
        /// <summary>Camera height (m). The stand fit may raise it (never lowers it).</summary>
        public const float DefaultHeight = 25f;
        /// <summary>Depth behind the near touchline (m) with the play on the near touchline / on the far touchline.</summary>
        public const float DefaultNearSetback = 33f, DefaultFarSetback = 16f;
        /// <summary>Vertical field of view (deg): players ~42 px tall at 720p in mid-pitch.</summary>
        public const float DefaultFov = 27f;

        /// <summary>EA FC 26 Tele Broadcast preset constants (~79.8 px player height at 720p / ~11.1% frame height).</summary>
        public const float EaTeleHeight = 18.0f;
        public const float EaTeleNearSetback = 23.0f;
        public const float EaTeleFarSetback = 10.0f;
        public const float EaTeleFov = 17.5f;
        public const float EaTeleMinPitchDegrees = 16.0f;
        public const float EaTeleMaxPitchDegrees = 32.5f;
        public const float EaTeleMaxYawDegrees = 27.0f;
        public const float EaTeleBallScreenFromTop = 0.56f;

        /// <summary>
        /// Camera depth behind the near (+X) touchline for a framed point at <paramref name="focusX"/>: linear from
        /// <paramref name="farSetback"/> (focus on the far touchline, -halfWidth) to <paramref name="nearSetback"/>
        /// (focus on the near touchline, +halfWidth), clamped outside that range.
        /// </summary>
        public static float Setback(float focusX, float halfWidth, float nearSetback, float farSetback)
        {
            if (halfWidth <= 0f) return nearSetback;
            float t = (focusX + halfWidth) / (2f * halfWidth);
            t = t < 0f ? 0f : (t > 1f ? 1f : t);
            return farSetback + (nearSetback - farSetback) * t;
        }

        /// <summary>
        /// Tilt (degrees below the horizon) that puts a ground point <paramref name="horizontalDistance"/> away at
        /// <paramref name="fromTop"/> down the frame, clamped to [<see cref="MinPitchDegrees"/>, <see cref="MaxPitchDegrees"/>].
        /// </summary>
        public static float PitchDegrees(float height, float horizontalDistance, float verticalFovDegrees, float fromTop) =>
            PitchDegrees(height, horizontalDistance, verticalFovDegrees, fromTop, MinPitchDegrees, MaxPitchDegrees);

        /// <summary>
        /// Tilt (degrees below the horizon) that puts a ground point <paramref name="horizontalDistance"/> away at
        /// <paramref name="fromTop"/> down the frame, clamped to [<paramref name="minPitchDegrees"/>, <paramref name="maxPitchDegrees"/>].
        /// </summary>
        public static float PitchDegrees(float height, float horizontalDistance, float verticalFovDegrees, float fromTop,
            float minPitchDegrees, float maxPitchDegrees)
        {
            float pitch = RawPitchDegrees(height, horizontalDistance, verticalFovDegrees, fromTop);
            return pitch < minPitchDegrees ? minPitchDegrees : (pitch > maxPitchDegrees ? maxPitchDegrees : pitch);
        }

        /// <summary>
        /// The tilt the geometry asks for before the broadcast clamp: exactly <paramref name="fromTop"/> down the frame.
        /// (<see cref="PitchDegrees"/> clamps this; the tests check the geometry on this unclamped value.)
        /// </summary>
        public static float RawPitchDegrees(float height, float horizontalDistance, float verticalFovDegrees, float fromTop)
        {
            float below = (float)(Math.Atan2(height, Math.Max(0.01f, horizontalDistance)) * 180.0 / Math.PI);
            return below - BroadcastFraming.PitchUpDegrees(verticalFovDegrees, fromTop);
        }

        /// <summary>
        /// Most the clamp may correct the raw tilt anywhere on the pitch (degrees). The riding depth keeps the raw tilt
        /// within 14.35-35.22 deg at the default height/setbacks (so the clamp trims up to 7.65 deg on the far
        /// touchline and 5.2 at the near corners); a fixed-depth gantry needs 9.8 (28 m), 10.2 (33 m) or 25.5 (16 m).
        /// The ball then sits a little off <see cref="BroadcastFraming.BallScreenFromTop"/> but well inside the frame.
        /// 9 deg sits between the two: 1.35 deg of headroom over the riding rig, so a small rig tweak does not trip the
        /// tests, and still below every fixed gantry (0.8 deg under the closest, 28 m), so the fixed-gantry guard fails.
        /// </summary>
        public const float MaxClampCorrectionDegrees = 9f;

        /// <summary>
        /// Full solve for a framed point at <paramref name="focusX"/> (world X; the near touchline is +halfWidth):
        /// camera world X and tilt.
        /// </summary>
        public static void Solve(float focusX, float halfWidth, float height, float nearSetback, float farSetback,
            float verticalFovDegrees, float fromTop, out float cameraX, out float pitchDegrees)
        {
            float setback = Setback(focusX, halfWidth, nearSetback, farSetback);
            cameraX = halfWidth + setback;
            pitchDegrees = PitchDegrees(height, cameraX - focusX, verticalFovDegrees, fromTop);
        }

        /// <summary>The gantry slides along the pitch but stops this far short of each goal line (m).</summary>
        public const float GantryEndInset = 14f;

        /// <summary>
        /// Full broadcast pose for a framed ground point (<paramref name="focusX"/>, <paramref name="focusZ"/>): camera
        /// position, yaw (degrees, Unity convention: -90 = looking along -X, across the pitch from the +X side) and tilt.
        /// The gantry stops <see cref="GantryEndInset"/> short of the goal lines, so near a goal the camera turns
        /// towards it (yaw clamped to <paramref name="maxYawDegrees"/> either side of straight across).
        /// </summary>
        public static void Pose(float focusX, float focusZ, float halfWidth, float halfLength, float height,
            float nearSetback, float farSetback, float verticalFovDegrees, float fromTop, float maxYawDegrees,
            out float camX, out float camY, out float camZ, out float yawDegrees, out float pitchDegrees)
        {
            Pose(focusX, focusZ, halfWidth, halfLength, height, nearSetback, farSetback, verticalFovDegrees, fromTop,
                maxYawDegrees, MinPitchDegrees, MaxPitchDegrees,
                out camX, out camY, out camZ, out yawDegrees, out pitchDegrees);
        }

        /// <summary>
        /// Full broadcast pose with explicit downward tilt clamp bounds
        /// [<paramref name="minPitchDegrees"/>, <paramref name="maxPitchDegrees"/>].
        /// </summary>
        public static void Pose(float focusX, float focusZ, float halfWidth, float halfLength, float height,
            float nearSetback, float farSetback, float verticalFovDegrees, float fromTop, float maxYawDegrees,
            float minPitchDegrees, float maxPitchDegrees,
            out float camX, out float camY, out float camZ, out float yawDegrees, out float pitchDegrees)
        {
            camX = halfWidth + Setback(focusX, halfWidth, nearSetback, farSetback);
            camY = height;
            float zLimit = Math.Max(0f, halfLength - GantryEndInset);
            camZ = focusZ < -zLimit ? -zLimit : (focusZ > zLimit ? zLimit : focusZ);
            HorizontalAim(camX, camZ, focusX, focusZ, maxYawDegrees, out float across, out float dz);
            // Unity yaw = atan2(forward.x, forward.z); the horizontal forward is (-across, dz).
            yawDegrees = (float)(Math.Atan2(-across, dz) * 180.0 / Math.PI);
            float horizontal = (float)Math.Sqrt(across * across + dz * dz);
            pitchDegrees = PitchDegrees(height, horizontal, verticalFovDegrees, fromTop, minPitchDegrees, maxPitchDegrees);
        }

        /// <summary>
        /// The tilt <see cref="Pose"/> would use before the clamp, for the same framed point and rig (camera depth,
        /// gantry end stop and yaw clamp included).
        /// </summary>
        public static float RawPosePitchDegrees(float focusX, float focusZ, float halfWidth, float halfLength, float height,
            float nearSetback, float farSetback, float verticalFovDegrees, float fromTop, float maxYawDegrees)
        {
            float camX = halfWidth + Setback(focusX, halfWidth, nearSetback, farSetback);
            float zLimit = Math.Max(0f, halfLength - GantryEndInset);
            float camZ = focusZ < -zLimit ? -zLimit : (focusZ > zLimit ? zLimit : focusZ);
            HorizontalAim(camX, camZ, focusX, focusZ, maxYawDegrees, out float across, out float dz);
            return RawPitchDegrees(height, (float)Math.Sqrt(across * across + dz * dz), verticalFovDegrees, fromTop);
        }

        /// <summary>
        /// Horizontal aim from the camera to the framed point: <paramref name="across"/> metres towards -X (at least 1)
        /// and <paramref name="dz"/> along the pitch, clamped so the yaw stays within <paramref name="maxYawDegrees"/>.
        /// The sim's camera yaw is atan2(-across, dz) (single precision, as Unity computes it from the camera forward).
        /// </summary>
        public static void HorizontalAim(float camX, float camZ, float focusX, float focusZ, float maxYawDegrees,
            out float across, out float dz)
        {
            across = Math.Max(1f, camX - focusX);
            float maxDz = (float)Math.Tan(maxYawDegrees * Math.PI / 180.0) * across;
            dz = focusZ - camZ;
            dz = dz < -maxDz ? -maxDz : (dz > maxDz ? maxDz : dz);
        }

        /// <summary>Where a ground point <paramref name="horizontalDistance"/> away lands, as a fraction from the top, for a tilt.</summary>
        public static float GroundPointFromTop(float height, float horizontalDistance, float pitchDegrees, float verticalFovDegrees)
        {
            float below = (float)(Math.Atan2(height, Math.Max(0.01f, horizontalDistance)) * 180.0 / Math.PI);
            return BroadcastFraming.FromTopForAngle(verticalFovDegrees, below - pitchDegrees);
        }
    }
}
