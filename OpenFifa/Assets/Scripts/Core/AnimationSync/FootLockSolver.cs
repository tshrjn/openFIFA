namespace OpenFifa.Core
{
    /// <summary>Tuning for <see cref="FootLockSolver"/>.</summary>
    public struct FootLockConfig
    {
        /// <summary>Maximum horizontal distance (m) from root to pinned foot before clamping prevents leg overstretch.</summary>
        public float MaxReach;
        /// <summary>Seconds to ramp lock weight from 0 to 1 on plant.</summary>
        public float BlendInSeconds;
        /// <summary>Seconds to smoothly release lock weight from 1 to 0 on lift-off.</summary>
        public float ReleaseSeconds;
        /// <summary>Ankle height above ground when pinned on turf (m).</summary>
        public float AnkleHeight;

        public static FootLockConfig Default => new FootLockConfig
        {
            MaxReach = 0.65f,
            BlendInSeconds = 0.04f,
            ReleaseSeconds = 0.08f,
            AnkleHeight = ContactIkSolver.DefaultAnkleHeight,
        };
    }

    /// <summary>
    /// Zero-alloc single-foot world pin solver: locks the stance foot at its planted world-space coordinate, clamps
    /// excessive stretch from the character root, and releases smoothly back to the animated foot on lift-off.
    /// </summary>
    public struct FootLockSolver
    {
        public bool IsPlanted;
        public SimVec3 PinnedWorldPosition;
        /// <summary>Raw linear lock blend 0..1 before smoothstep shaping.</summary>
        public float Weight;

        public void Reset()
        {
            IsPlanted = false;
            PinnedWorldPosition = SimVec3.Zero;
            Weight = 0f;
        }

        /// <summary>
        /// Clamps <paramref name="pinned"/> horizontally within <paramref name="maxReach"/> of
        /// <paramref name="rootWorldPos"/> at <paramref name="pinY"/>.
        /// </summary>
        public static SimVec3 ClampReach(SimVec3 pinned, SimVec3 rootWorldPos, float pinY, float maxReach)
        {
            SimVec3 flat = (pinned - rootWorldPos).Flat;
            float dist = flat.Magnitude;
            if (maxReach > 0f && dist > maxReach)
            {
                SimVec3 dir = flat / dist;
                return new SimVec3(rootWorldPos.X + dir.X * maxReach, pinY, rootWorldPos.Z + dir.Z * maxReach);
            }
            return new SimVec3(pinned.X, pinY, pinned.Z);
        }

        /// <summary>
        /// Updates the lock state for one foot. Returns the world-space target position blended between
        /// <paramref name="animFootWorldPos"/> and the clamped pinned point, plus the smoothstep <paramref name="ikWeight"/>.
        /// </summary>
        public SimVec3 Update(bool shouldLock, SimVec3 animFootWorldPos, SimVec3 rootWorldPos, float groundY, float dt,
            in FootLockConfig cfg, out float ikWeight)
        {
            float pinY = groundY + cfg.AnkleHeight;
            if (dt < 0f) dt = 0f;

            if (shouldLock)
            {
                if (!IsPlanted)
                {
                    PinnedWorldPosition = new SimVec3(animFootWorldPos.X, pinY, animFootWorldPos.Z);
                    IsPlanted = true;
                }
                PinnedWorldPosition = ClampReach(PinnedWorldPosition, rootWorldPos, pinY, cfg.MaxReach);
                Weight = cfg.BlendInSeconds > 0f ? AnimMath.Clamp01(Weight + dt / cfg.BlendInSeconds) : 1f;
            }
            else
            {
                IsPlanted = false;
                if (Weight > 0f)
                {
                    PinnedWorldPosition = ClampReach(PinnedWorldPosition, rootWorldPos, pinY, cfg.MaxReach);
                    Weight = cfg.ReleaseSeconds > 0f ? AnimMath.Clamp01(Weight - dt / cfg.ReleaseSeconds) : 0f;
                }
            }

            ikWeight = AnimMath.SmoothStep01(Weight);
            if (ikWeight <= 0f) return animFootWorldPos;
            return SimVec3.Lerp(animFootWorldPos, PinnedWorldPosition, ikWeight);
        }
    }

    /// <summary>Zero-alloc left + right stance foot lock pair.</summary>
    public struct BipedFootLock
    {
        public FootLockSolver Left;
        public FootLockSolver Right;

        public void Reset()
        {
            Left.Reset();
            Right.Reset();
        }

        public SimVec3 UpdateFoot(ActionSide side, bool shouldLock, SimVec3 animFootWorldPos, SimVec3 rootWorldPos,
            float groundY, float dt, in FootLockConfig cfg, out float ikWeight)
        {
            return side == ActionSide.Left
                ? Left.Update(shouldLock, animFootWorldPos, rootWorldPos, groundY, dt, cfg, out ikWeight)
                : Right.Update(shouldLock, animFootWorldPos, rootWorldPos, groundY, dt, cfg, out ikWeight);
        }
    }
}
