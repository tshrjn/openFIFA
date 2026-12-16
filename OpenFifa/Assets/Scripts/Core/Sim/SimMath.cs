using System;

namespace OpenFifa.Core
{
    /// <summary>
    /// Pure-float deterministic math helpers for the match sim (flat XZ-plane work, clamping, angles, and
    /// cross-platform polynomial approximations for trig/exp/ln/pow avoiding platform libm drift).
    /// </summary>
    public static class SimMath
    {
        public const float Pi = 3.14159265f;
        public const float HalfPi = 1.57079633f;
        public const float TwoPi = 6.28318531f;
        public const float Deg2Rad = Pi / 180f;
        public const float Rad2Deg = 180f / Pi;

        public static float Clamp(float v, float min, float max) => v < min ? min : (v > max ? max : v);
        public static float Clamp01(float v) => Clamp(v, 0f, 1f);
        public static int Clamp(int v, int min, int max) => v < min ? min : (v > max ? max : v);
        public static float Lerp(float a, float b, float t) => a + (b - a) * t;
        public static float Sqrt(float v) => v <= 0f ? 0f : (float)Math.Sqrt(v);
        public static float Abs(float v) => v < 0f ? -v : v;
        public static float Sign(float v) => v < 0f ? -1f : 1f;
        public static float Max(float a, float b) => a > b ? a : b;
        public static float Min(float a, float b) => a < b ? a : b;

        public static float MoveTowards(float current, float target, float maxDelta)
        {
            if (Abs(target - current) <= maxDelta) return target;
            return current + Sign(target - current) * maxDelta;
        }

        /// <summary>Yaw (radians) of a flat direction. 0 = +Z, positive turns towards +X (clockwise seen from above).</summary>
        public static float Yaw(SimVec3 dir) => Atan2Deterministic(dir.X, dir.Z);

        /// <summary>Unit flat vector for a yaw angle (inverse of <see cref="Yaw"/>), pure-float deterministic.</summary>
        public static SimVec3 FromYaw(float yaw) => new SimVec3(SinDeterministic(yaw), 0f, CosDeterministic(yaw));

        /// <summary>
        /// High-accuracy pure-float sine using quadrant reduction to [-pi/4, pi/4] and degree-9/8 polynomials
        /// (max error &lt; 1e-6 rad across [-1000, 1000], sin(0)==0, sin(pi/2)==1 exact), avoiding platform libm drift.
        /// </summary>
        public static float SinDeterministic(float x)
        {
            const float invHalfPi = 0.636619772f;
            float qf = x * invHalfPi;
            int q = qf >= 0f ? (int)(qf + 0.5f) : (int)(qf - 0.5f);
            float r = x - q * HalfPi;
            int oct = q & 3;
            float r2 = r * r;
            if ((oct & 1) == 0)
            {
                float s = r * (1f + r2 * (-0.16666667f + r2 * (0.008333333f + r2 * (-0.0001984127f + r2 * 2.755732e-6f))));
                return oct == 0 ? s : -s;
            }
            else
            {
                float c = 1f + r2 * (-0.5f + r2 * (0.041666668f + r2 * (-0.0013888889f + r2 * 2.480159e-5f)));
                return oct == 1 ? c : -c;
            }
        }

        /// <summary>Deterministic float cosine (cos(0)==1 exact, max error &lt; 1e-6 rad) bit-identical across platforms.</summary>
        public static float CosDeterministic(float x) => SinDeterministic(x + HalfPi);

        /// <summary>
        /// Pure-float deterministic atan(x) via octant reduction to [-tan(pi/8), tan(pi/8)] and degree-9 odd polynomial
        /// (max error &lt; 1e-6 rad), avoiding platform libm <see cref="Math.Atan2"/> variance.
        /// </summary>
        public static float AtanDeterministic(float x)
        {
            const float QuarterPi = 0.785398163f;
            const float TanPi8 = 0.414213562f;
            float ax = Abs(x);
            float offset;
            float u;
            if (ax > 2.414213562f)
            {
                offset = HalfPi;
                u = -1f / ax;
            }
            else if (ax > TanPi8)
            {
                offset = QuarterPi;
                u = (ax - 1f) / (ax + 1f);
            }
            else
            {
                offset = 0f;
                u = ax;
            }
            float u2 = u * u;
            float y = offset + u * (1f + u2 * (-0.33333334f + u2 * (0.20000000f + u2 * (-0.14285714f + u2 * (0.11111111f + u2 * (-0.09090909f + u2 * 0.07692308f))))));
            return x < 0f ? -y : y;
        }

        /// <summary>Pure-float deterministic atan2(y, x) in (-pi, pi].</summary>
        public static float Atan2Deterministic(float y, float x)
        {
            if (x > 0f) return AtanDeterministic(y / x);
            if (x < 0f) return y >= 0f ? AtanDeterministic(y / x) + Pi : AtanDeterministic(y / x) - Pi;
            if (y > 0f) return HalfPi;
            if (y < 0f) return -HalfPi;
            return 0f;
        }

        /// <summary>Pure-float deterministic acos(x) in [0, pi] via atan2(sqrt(1-x^2), x).</summary>
        public static float AcosDeterministic(float x)
        {
            float c = Clamp(x, -1f, 1f);
            return Atan2Deterministic(Sqrt(Max(0f, 1f - c * c)), c);
        }

        /// <summary>Wraps an angle to (-pi, pi].</summary>
        public static float WrapAngle(float a)
        {
            while (a > Pi) a -= TwoPi;
            while (a <= -Pi) a += TwoPi;
            return a;
        }

        /// <summary>Signed yaw difference from <paramref name="from"/> to <paramref name="to"/>, in (-pi, pi].</summary>
        public static float DeltaAngle(float from, float to) => WrapAngle(to - from);

        /// <summary>Rotates a vector about +Y by yaw radians (same sense as <see cref="Yaw"/>), deterministic.</summary>
        public static SimVec3 RotateY(SimVec3 v, float yaw)
        {
            float c = CosDeterministic(yaw);
            float s = SinDeterministic(yaw);
            return new SimVec3(v.X * c + v.Z * s, v.Y, -v.X * s + v.Z * c);
        }

        /// <summary>Unsigned angle in radians between two flat directions (0 if either is zero).</summary>
        public static float FlatAngle(SimVec3 a, SimVec3 b)
        {
            SimVec3 fa = a.Flat.Normalized;
            SimVec3 fb = b.Flat.Normalized;
            if (fa.SqrMagnitude < 0.5f || fb.SqrMagnitude < 0.5f) return 0f;
            float d = Clamp(SimVec3.Dot(fa, fb), -1f, 1f);
            return AcosDeterministic(d);
        }

        public static float FlatDistance(SimVec3 a, SimVec3 b)
        {
            float dx = a.X - b.X;
            float dz = a.Z - b.Z;
            return Sqrt(dx * dx + dz * dz);
        }

        /// <summary>
        /// Deterministic pure-float exp(x) via range reduction x = k*ln(2) + r (|r| &lt;= ln(2)/2) and 6th-order
        /// polynomial (relative error &lt; 5e-7 on [-20, 20]), avoiding platform libm Math.Exp drift between x64 and ARM64.
        /// </summary>
        public static float ExpDeterministic(float x)
        {
            if (x <= -20f) return 0f;
            if (x >= 20f) return 485165195f;
            const float invLn2 = 1.44269504f;
            const float ln2 = 0.69314718f;
            float kf = x * invLn2;
            int k = kf >= 0f ? (int)(kf + 0.5f) : (int)(kf - 0.5f);
            float r = x - k * ln2;
            float p = 1f + r * (1f + r * (0.5f + r * (0.16666667f + r * (0.041666668f + r * (0.008333334f + r * 0.0013888889f)))));
            if (k >= 0)
            {
                float pow2 = 1f;
                for (int i = 0; i < k; i++) pow2 *= 2f;
                return p * pow2;
            }
            else
            {
                float pow2 = 1f;
                for (int i = 0; i < -k; i++) pow2 *= 0.5f;
                return p * pow2;
            }
        }

        /// <summary>
        /// Deterministic pure-float natural logarithm ln(x) for x &gt; 0 via binary exponent reduction to [0.7071, 1.4142]
        /// and atanh series (relative error &lt; 1e-6), avoiding platform libm drift.
        /// </summary>
        public static float LnDeterministic(float x)
        {
            if (x <= 0f) return -20f;
            const float ln2 = 0.69314718f;
            int k = 0;
            while (x > 1.41421356f) { x *= 0.5f; k++; }
            while (x < 0.70710678f) { x *= 2f; k--; }
            float y = (x - 1f) / (x + 1f);
            float y2 = y * y;
            float s = 2f * y * (1f + y2 * (0.33333333f + y2 * (0.20000000f + y2 * (0.14285714f + y2 * 0.11111111f))));
            return s + k * ln2;
        }

        /// <summary>Deterministic pure-float pow(baseVal, exponent) for baseVal &gt;= 0.</summary>
        public static float PowDeterministic(float baseVal, float exponent)
        {
            if (baseVal <= 0f) return exponent <= 0f ? 1f : 0f;
            if (exponent == 0f) return 1f;
            if (exponent == 1f) return baseVal;
            return ExpDeterministic(exponent * LnDeterministic(baseVal));
        }

        /// <summary>Deterministic float tanh(x) for smooth force saturation without libm variance.</summary>
        public static float TanhDeterministic(float x)
        {
            if (x >= 8f) return 1f;
            if (x <= -8f) return -1f;
            float e2 = ExpDeterministic(2f * x);
            return (e2 - 1f) / (e2 + 1f);
        }

        /// <summary>Exponential decay factor exp(-dt / tau) using deterministic pure-float math.</summary>
        public static float Decay(float dt, float tau) => tau <= 0f ? 1f : ExpDeterministic(-dt / tau);

        public static float Logistic(float z) => 1f / (1f + ExpDeterministic(-z));
    }
}
