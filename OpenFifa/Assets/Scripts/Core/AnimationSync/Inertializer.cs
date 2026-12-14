using System;

namespace OpenFifa.Core
{
    /// <summary>
    /// Shared Holden MIT critically-damped cubic-spring step math for zero-alloc inertialization.
    /// Analytically integrates x(t) = exp(-y t) (j0 + j1 t), v(t) = exp(-y t) (v0 - y j1 t) where
    /// y = 2 ln(2) / halfLife, matching position and velocity exactly across any timestep.
    /// </summary>
    public static class InertializerMath
    {
        public const float DefaultHalfLife = 0.12f;
        private const float TwoLn2 = 1.38629436f;

        /// <summary>Advances one scalar offset and velocity by <paramref name="dt"/> seconds.</summary>
        public static void StepSpring(ref float offset, ref float velocity, float dt, float halfLife)
        {
            if (dt <= 0f) return;
            float hl = halfLife > 1e-4f ? halfLife : DefaultHalfLife;
            float y = TwoLn2 / hl;
            float j0 = offset;
            float j1 = velocity + j0 * y;
            float eydt = (float)Math.Exp(-y * dt);
            offset = eydt * (j0 + j1 * dt);
            velocity = eydt * (velocity - j1 * y * dt);
        }
    }

    /// <summary>Zero-alloc scalar inertializer (Holden MIT critically damped spring).</summary>
    public struct ScalarInertializer
    {
        public float Offset;
        public float Velocity;
        public float HalfLife;

        public ScalarInertializer(float halfLife)
        {
            Offset = 0f;
            Velocity = 0f;
            HalfLife = halfLife > 0f ? halfLife : InertializerMath.DefaultHalfLife;
        }

        public void Reset()
        {
            Offset = 0f;
            Velocity = 0f;
        }

        /// <summary>
        /// Triggers a transition from <paramref name="prevTarget"/> to <paramref name="newTarget"/>, preserving
        /// any currently decaying offset and velocity so rapid re-transitions never pop.
        /// </summary>
        public void Transition(float prevTarget, float prevVelocity, float newTarget, float newVelocity = 0f)
        {
            Offset = (prevTarget + Offset) - newTarget;
            Velocity = (prevVelocity + Velocity) - newVelocity;
        }

        /// <summary>Triggers a transition directly from an already-blended current output value and velocity.</summary>
        public void TransitionFromOutput(float currentOutput, float currentVelocity, float newTarget, float newVelocity = 0f)
        {
            Offset = currentOutput - newTarget;
            Velocity = currentVelocity - newVelocity;
        }

        /// <summary>Advances the inertializer and returns the smoothed value around <paramref name="targetValue"/>.</summary>
        public float Step(float targetValue, float dt, float halfLife = -1f)
        {
            float hl = halfLife > 0f ? halfLife : (HalfLife > 0f ? HalfLife : InertializerMath.DefaultHalfLife);
            InertializerMath.StepSpring(ref Offset, ref Velocity, dt, hl);
            return targetValue + Offset;
        }

        public bool IsSettled(float posEps = 1e-4f, float velEps = 1e-3f) =>
            Math.Abs(Offset) <= posEps && Math.Abs(Velocity) <= velEps;
    }

    /// <summary>Zero-alloc shortest-path degree angle inertializer wrapped to (-180, 180].</summary>
    public struct AngleInertializer
    {
        public float Offset;
        public float Velocity;
        public float HalfLife;

        public AngleInertializer(float halfLife)
        {
            Offset = 0f;
            Velocity = 0f;
            HalfLife = halfLife > 0f ? halfLife : InertializerMath.DefaultHalfLife;
        }

        public void Reset()
        {
            Offset = 0f;
            Velocity = 0f;
        }

        /// <summary>Triggers a shortest-path angular transition in degrees across +-180 wrap boundaries.</summary>
        public void Transition(float prevTargetDeg, float prevVelDegPerSec, float newTargetDeg, float newVelDegPerSec = 0f)
        {
            Offset = AnimMath.WrapAngle((prevTargetDeg + Offset) - newTargetDeg);
            Velocity = (prevVelDegPerSec + Velocity) - newVelDegPerSec;
        }

        /// <summary>Triggers a shortest-path transition directly from a shown output angle in degrees.</summary>
        public void TransitionFromOutput(float currentAngleDeg, float currentVelDegPerSec, float newTargetDeg, float newVelDegPerSec = 0f)
        {
            Offset = AnimMath.DeltaAngle(newTargetDeg, currentAngleDeg);
            Velocity = currentVelDegPerSec - newVelDegPerSec;
        }

        /// <summary>Advances the inertializer and returns the wrapped angle in (-180, 180].</summary>
        public float Step(float targetAngleDeg, float dt, float halfLife = -1f)
        {
            float hl = halfLife > 0f ? halfLife : (HalfLife > 0f ? HalfLife : InertializerMath.DefaultHalfLife);
            InertializerMath.StepSpring(ref Offset, ref Velocity, dt, hl);
            Offset = AnimMath.WrapAngle(Offset);
            return AnimMath.WrapAngle(targetAngleDeg + Offset);
        }

        public bool IsSettled(float degEps = 0.05f, float velEps = 0.5f) =>
            Math.Abs(Offset) <= degEps && Math.Abs(Velocity) <= velEps;
    }

    /// <summary>Zero-alloc 3D vector inertializer for positions and local offsets.</summary>
    public struct Vec3Inertializer
    {
        public SimVec3 Offset;
        public SimVec3 Velocity;
        public float HalfLife;

        public Vec3Inertializer(float halfLife)
        {
            Offset = SimVec3.Zero;
            Velocity = SimVec3.Zero;
            HalfLife = halfLife > 0f ? halfLife : InertializerMath.DefaultHalfLife;
        }

        public void Reset()
        {
            Offset = SimVec3.Zero;
            Velocity = SimVec3.Zero;
        }

        /// <summary>Triggers a 3D transition, preserving any existing inertialized offset and velocity.</summary>
        public void Transition(SimVec3 prevTarget, SimVec3 prevVelocity, SimVec3 newTarget, SimVec3 newVelocity = default)
        {
            Offset = (prevTarget + Offset) - newTarget;
            Velocity = (prevVelocity + Velocity) - newVelocity;
        }

        /// <summary>Triggers a 3D transition from a shown output vector.</summary>
        public void TransitionFromOutput(SimVec3 currentOutput, SimVec3 currentVelocity, SimVec3 newTarget, SimVec3 newVelocity = default)
        {
            Offset = currentOutput - newTarget;
            Velocity = currentVelocity - newVelocity;
        }

        /// <summary>Advances the 3D inertializer and returns the smoothed vector around <paramref name="target"/>.</summary>
        public SimVec3 Step(SimVec3 target, float dt, float halfLife = -1f)
        {
            float hl = halfLife > 0f ? halfLife : (HalfLife > 0f ? HalfLife : InertializerMath.DefaultHalfLife);
            float ox = Offset.X, oy = Offset.Y, oz = Offset.Z;
            float vx = Velocity.X, vy = Velocity.Y, vz = Velocity.Z;
            InertializerMath.StepSpring(ref ox, ref vx, dt, hl);
            InertializerMath.StepSpring(ref oy, ref vy, dt, hl);
            InertializerMath.StepSpring(ref oz, ref vz, dt, hl);
            Offset = new SimVec3(ox, oy, oz);
            Velocity = new SimVec3(vx, vy, vz);
            return target + Offset;
        }

        public bool IsSettled(float posEps = 1e-4f, float velEps = 1e-3f) =>
            Offset.SqrMagnitude <= posEps * posEps && Velocity.SqrMagnitude <= velEps * velEps;
    }
}
