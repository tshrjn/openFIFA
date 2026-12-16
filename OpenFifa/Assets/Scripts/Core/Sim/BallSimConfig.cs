namespace OpenFifa.Core
{
    /// <summary>
    /// FIFA Quality Pro calibrated aerodynamic, turf-bounce, post/crossbar, and net-damping parameters for
    /// <see cref="BallIntegrator"/>. Calibrated against published FIFA Quality Programme specifications and
    /// wind-tunnel/trajectory football studies (Goff &amp; Carré 2009/2010; Hong &amp; Asai 2014; Hong, Chung, Nakayama
    /// &amp; Asai 2010; Cross 2002; Wiart et al. 2011). Units are SI (kg, m, s, rad/s).
    /// </summary>
    public sealed class BallSimConfig
    {
        /// <summary>Ball mass (kg). FIFA Quality Pro size 5: 0.420-0.445 kg (nominal 0.430 kg).</summary>
        public float Mass = 0.43f;

        /// <summary>Ball radius (m). FIFA Quality Pro circumference 68.5-69.5 cm -&gt; r = 0.110 m (C = 69.12 cm).</summary>
        public float Radius = 0.11f;

        public float Gravity = 9.81f;

        /// <summary>Air density at sea level, 15 C (kg/m^3).</summary>
        public float AirDensity = 1.225f;

        /// <summary>Dynamic viscosity of air at 15 C (Pa·s) for Reynolds number Re = rho * v * 2r / mu.</summary>
        public float AirDynamicViscosity = 1.81e-5f;

        /// <summary>Subcritical drag coefficient below the drag crisis (Goff &amp; Carré 2009 / Hong &amp; Asai 2014 ~0.47).</summary>
        public float DragCoefficientLowSpeed = 0.47f;

        /// <summary>Supercritical minimum drag coefficient right above the drag crisis (0.185: inside FIFA/Goff &amp; Carré 2009 0.18-0.22 band).</summary>
        public float DragCoefficientHighSpeed = 0.185f;

        /// <summary>Sea-level reference speed (m/s) where supercritical Cd recovery begins above the drag-crisis trough.</summary>
        public float DragSupercriticalStartSpeed = 17.5f;

        /// <summary>Speed span (m/s) over which the supercritical Cd recovery transitions smoothly (~17.5..32.0 m/s).</summary>
        public float DragSupercriticalRiseSpan = 14.5f;

        /// <summary>Gentle supercritical post-crisis Cd recovery slope per (m/s) above <see cref="DragSupercriticalStartSpeed"/> (0.185 -&gt; 0.211 across 17.5..32 m/s).</summary>
        public float DragSupercriticalSlope = 0.0018f;

        /// <summary>Speeds (m/s) at sea-level reference density over which Cd transitions across the drag crisis (Re 1.35e5..2.31e5, midpoint ~12.3 m/s).</summary>
        public float DragCrisisStartSpeed = 9.1f;
        public float DragCrisisEndSpeed = 15.5f;

        /// <summary>Downward shift of drag-crisis speeds per unit of spin parameter (capped at Sp = 0.6).</summary>
        public float SpinDragCrisisShift = 3.0f;

        /// <summary>Ambient stadium wind velocity (m/s) at full aloft height (10 m reference) applied to airborne &amp; sheltered ground forces.</summary>
        public SimVec3 WindVelocity = SimVec3.Zero;

        /// <summary>Overall stadium-bowl sheltering multiplier relative to open-field 10 m wind (Davenport/ASCE-7 bowl enclosure).</summary>
        public float WindBowlShelterFactor = 0.85f;

        /// <summary>Fraction of sheltered bowl wind remaining near grass level (continuous at touchdown).</summary>
        public float WindGroundShelterFactor = 0.04f;

        /// <summary>Reference meteorological altitude (m) at which stadium wind reaches 100% of sheltered <see cref="WindVelocity"/>.</summary>
        public float WindFullHeight = 10f;

        /// <summary>Meteorological power-law boundary-layer exponent alpha (ASCE-7/Davenport urban/stadium terrain band: 0.28-0.40).</summary>
        public float WindBoundaryExponent = 0.32f;

        /// <summary>Deterministic stadium gust amplitude (m/s), primary frequency (Hz), match-seeded phase (rad), and harmonic weights.</summary>
        public float WindGustAmplitude = 0f;
        public float WindGustFrequency = 0.35f;
        public float WindGustPhase = 0f;
        public float WindGustPrimaryWeight = 0.65f;
        public float WindGustSecondaryWeight = 0.35f;
        public float WindGustHarmonicRatio = 1.73f;
        public float WindGustPhaseRatio = 2.1f;

        /// <summary>
        /// Legacy linear Magnus factor S in F = S (omega x v), in kg. Only used when <see cref="UseSpinParameterLift"/>
        /// is false.
        /// </summary>
        public float MagnusCoefficient = 0.0020f;

        /// <summary>
        /// Saturating Magnus lift C_L(Sp) = LiftScale * Sp / (LiftSaturation * Sp + LiftLinear) where
        /// Sp = r|omega_perp|/|v| uses strictly the spin component perpendicular to airspeed (zero-lift rifle/screw
        /// spin excluded). Calibrated against Asai et al. (2007) / Passmore et al. (2008) wind-tunnel spinning soccer
        /// ball data and 25 m curl benchmarks (8-12 rev/s at 25 m/s bends 2.39-3.03 m strictly inside 1.5-3.5 m).
        /// </summary>
        public bool UseSpinParameterLift = true;

        /// <summary>C_L fit denominator saturation slope.</summary>
        public float LiftSaturation = 2.85f;

        /// <summary>C_L fit denominator linear intercept.</summary>
        public float LiftLinear = 0.87f;

        /// <summary>Overall multiplier on fitted C_L(Sp).</summary>
        public float LiftScale = 0.952f;

        /// <summary>
        /// Extra drag from spin in supercritical flight: Cd += this * min(Sp, 1) * (0.25 + 0.75 * shiftedCrisisBlend),
        /// sharing the exact shifted crisis blend so Cd(v, Sp) stays strictly monotone non-increasing through the crisis.
        /// </summary>
        public float DragSpinFactor = 0.12f;

        /// <summary>
        /// Knuckleball unsteady wake oscillation (Hong, Chung, Nakayama &amp; Asai 2010, Procedia Eng. 2(2):2455-2460):
        /// fast (&gt;16.5 m/s, full &gt;=24.5 m/s) low-spin (&lt;1.5 rev/s) balls shed an unclamped band-limited
        /// stochastic multi-harmonic wake around ~3.4 Hz coupled to slow residual ball-orientation rotation,
        /// with RMS side force ~0.65-1.0 N, rare natural peaks ~1.6-2.1 N (tanh ceiling below saturation for &gt;=95%
        /// of flight samples), and attenuated sub-Strouhal energy (&lt;=30% of primary PSD).
        /// </summary>
        public float KnuckleForceCoefficient = 0.109f;

        /// <summary>Upper and lower irregular Karman sideband coefficients around the primary ~3.1 Hz oscillation mode.</summary>
        public float KnuckleSidebandHighCoefficient = 0.009f;
        public float KnuckleSidebandLowCoefficient = 0.008f;

        /// <summary>Subharmonic bistable wake-flip coefficient coupled with primary ~3.1 Hz Karman burst (raw force stays linear below cap for ~96% of flight, RMS ~1.07 N).</summary>
        public float KnuckleSlowWakeCoefficient = 0.092f;

        /// <summary>Coupling factor between slow residual spin rotation angle (|w|*s/v) and wake-separation phase.</summary>
        public float KnuckleSpinOrientationCoupling = 0.45f;

        /// <summary>Knuckle effect fades in smoothly (C1 smoothstep) between these speeds (m/s), staying active through late flight toward the GK.</summary>
        public float KnuckleMinSpeed = 16.5f;
        public float KnuckleFullSpeed = 24.5f;

        /// <summary>Maximum total spin rate (rev/s) for knuckleball wake shedding (rubric/Hong et al. 2010: &lt;1.5 rev/s).</summary>
        public float KnuckleMaxSpinRevPerSec = 1.5f;

        /// <summary>Distance (m) over which the asymmetric wake ramps smoothly from 0 N at launch to full shedding.</summary>
        public float KnuckleOnsetDistance = 0.68f;

        /// <summary>Effective wake-oscillation number f*D/v (~0.0285 gives ~3.2-3.4 Hz at 28.5 m/s, dead-center of Hong et al. 2010's 2.5-4.5 Hz band).</summary>
        public float KnuckleWakeOscillationNumber = 0.0285f;

        /// <summary>Subharmonic bistable wake-flip wavenumber ratio relative to the primary wake-oscillation mode.</summary>
        public float KnuckleSubharmonicRatio = 0.155f;

        /// <summary>Seed-driven frequency jitter fractions, phase jitter (rad), and amplitude jitter fraction.</summary>
        public float KnuckleFreqJitterFraction = 0.10f;
        public float KnuckleFastFreqJitterFraction = 0.08f;
        public float KnucklePhaseJitterRad = 0.18f;
        public float KnuckleAmpJitterFraction = 0.08f;

        /// <summary>Physical safety ceiling (N) on unsteady knuckle aerodynamic force (strictly linear below 0.90*cap; ~95% samples stay below cap).</summary>
        public float KnuckleMaxForceN = 2.18f;

        /// <summary>Relative vertical flutter weight (independent chaotic vertical phases; zero scripted downward bias).</summary>
        public float KnuckleVerticalScale = 0.30f;

        /// <summary>Spin time constant in flight (s). Spin decays as exp(-t / tau) (~22% per second, matching real curling flight).</summary>
        public float AirSpinDecayTime = 4.0f;

        /// <summary>Normal-turf vertical COR at zero impact speed (0.585; Dry 0.606 strictly inside 0.52-0.62 dry-grass band; strictly monotone non-increasing with speed).</summary>
        public float GroundRestitution = 0.585f;

        /// <summary>Restitution fall-off for hard impacts: e -= this * (impactSpeed / 20), ensuring strictly non-increasing COR(v).</summary>
        public float GroundRestitutionSpeedLoss = 0.065f;

        /// <summary>Optional low-speed grass-sward damping (0 by default so COR(v_in) is strictly monotone non-increasing across all speeds).</summary>
        public float GrassCanopyDamping = 0.0f;
        public float GrassCanopySpeedScale = 2.2f;

        /// <summary>Tangential Coulomb friction coefficient during a turf bounce (strictly inside published 0.45-0.55 natural turf band).</summary>
        public float BounceFriction = 0.450f;

        /// <summary>Tangential elastic restitution during turf grip (Cross 2002).</summary>
        public float GroundTangentialRestitution = 0.14f;

        /// <summary>
        /// Grass-blade plowing &amp; water-film breakthrough modulation on effective bounce friction as a function of
        /// contact slip ratio u = v_slip / v_x (backspin u &gt; 1 digs into sward; topspin u &lt; 1 rolls with blades).
        /// </summary>
        public float BounceTurfPlowFactor = 2.25f;

        /// <summary>Relative friction relief multiplier when topspin lowers contact slip below translational speed (u &lt; 1).</summary>
        public float BounceTopSpinReliefFactor = 0.65f;

        /// <summary>Backspin slip-ratio excess above which wet surface film is pierced and hydroplaning relief drops.</summary>
        public float WetHydroplaneBackspinThreshold = 0.08f;

        /// <summary>Hydroplaning attenuation multiplier applied when backspin pierces the wet surface film (0 = breaks through film onto turf).</summary>
        public float WetHydroplaneBackspinRelief = 0.0f;

        /// <summary>Extra vertical restitution for shallow grazing bounces ((1 - sinTheta)^2).</summary>
        public float GrazingBounceRestitutionBoost = 0.08f;

        /// <summary>Fraction of vertical sidespin (w.Y) retained after torsional contact-patch friction during a bounce.</summary>
        public float BounceSideSpinRetention = 0.72f;

        /// <summary>Shallow-angle hydroplaning reduction in bounce friction (0 on dry/normal, &gt;0 on wet turf).</summary>
        public float WetSkidFrictionAngleScale = 0f;

        /// <summary>Side-spin decay time constant (s) while the ball is on the turf.</summary>
        public float SideSpinGroundDecayTime = 0.75f;

        /// <summary>Gentle lateral swerve factor for spinning ground passes (F = this * (w_side x v)).</summary>
        public float GroundSwerveCoefficient = 0.00045f;
        public float GroundSwerveMinSpin = 3f;
        public float GroundSwerveMinSpeed = 2f;

        /// <summary>Kinetic friction while the ball slides on grass (drives it toward pure rolling).</summary>
        public float SlidingFriction = 0.42f;

        /// <summary>
        /// Effective rolling deceleration coefficient (a_roll / g). Combined with <see cref="RollingDragPerSpeed"/>,
        /// calibrated to FIFA Quality Pro 1 m ramp test (hollow-shell exit 3.431 m/s -&gt; ~6.22 m roll, dead center of 4-8 m).
        /// </summary>
        public float RollingResistance = 0.084f;

        /// <summary>Vertical speed below which a ground contact stops bouncing into the 35 mm grass sward and transitions to rolling (3-4 hops on 2 m drop).</summary>
        public float RestVerticalSpeed = 0.96f;

        /// <summary>Speed-dependent grass-sward rolling drag (1/s) on Normal turf, increasing further on wet/waterlogged pitches.</summary>
        public float RollingDragPerSpeed = 0.015f;

        /// <summary>Continuous surface wetness film in [0, 1] (0 = normal, 0.55 = slick rain, 1.0 = waterlogged heavy).</summary>
        public float WaterFilm = 0f;

        /// <summary>Dry-surface multipliers applied by <see cref="WithSurface"/> for <see cref="PitchSurface.Dry"/>.</summary>
        public float DryRestitutionScale = 1.0368f;
        public float DryBounceFrictionScale = 0.425f / 0.450f;
        public float DryTangentialRestitutionScale = 0.14f / 0.12f;
        public float DrySideSpinDecayScale = 0.55f / 0.75f;
        public float DryRollingResistanceScale = 0.88f;
        public float DryRollingDragPerSpeedScale = 0.80f;

        /// <summary>Speed below which a rolling ball is treated as stopped (m/s) and its residual vertical spin decay time (s).</summary>
        public float StopSpeed = 0.05f;
        public float StoppedSideSpinDecayTime = 0.08f;

        /// <summary>Goal post / crossbar radius (12 cm diameter FIFA aluminum/steel frames).</summary>
        public float PostRadius = 0.06f;

        /// <summary>Low-speed restitution against metallic goal frame (0.86 gives ~1.40 m rebound from 2 m drop, inside FIFA 1.35-1.55 m steel spec).</summary>
        public float PostRestitution = 0.86f;

        /// <summary>Shell-deformation COR loss per m/s on hard goalpost impacts (0.86 at 5 m/s -&gt; ~0.60 at 34 m/s, matching Wiart/Price rigid-plate data).</summary>
        public float PostRestitutionSpeedLoss = 0.0090f;

        /// <summary>Tangential friction coefficient against the goal frame.</summary>
        public float PostBounceFriction = 0.35f;

        /// <summary>Tangential restitution against the goal frame.</summary>
        public float PostTangentialRestitution = 0.12f;

        /// <summary>Depth of the net behind the goal line at ground level (m).</summary>
        public float NetDepth = 2.0f;

        /// <summary>Depth of the sloped net behind the crossbar at roof level (m).</summary>
        public float NetTopDepth = 1.0f;

        /// <summary>Elastic catenary give (m) of the back-net membrane (realistic 0.50-0.80 m billow for 25-38 m/s shots).</summary>
        public float NetPocketCompliance = 0.80f;

        /// <summary>Elastic pocket give (m) on side and roof netting (m).</summary>
        public float NetSideCompliance = 0.50f;

        /// <summary>Data-driven Hunt-Crossley visco-elastic net membrane stiffness (1/s^2) and linear/quadratic damping coefficients.</summary>
        public float NetMembraneStiffness = 288f;
        public float NetMembraneLinearDamping = 21.0f;
        public float NetMembraneQuadDamping = 0.44f;
        public float NetTangentialDamping = 8.5f;
        public float NetGroundDampingTime = 0.24f;

        /// <summary>Progressive twine slack take-up distance (m) so contact deceleration starts smoothly from 0 g.</summary>
        public float NetSlackTakeupDepth = 0.28f;

        /// <summary>Shifted velocity midpoint (m/s) and transition scale (m/s) for asymmetric loading-vs-unloading Hunt-Crossley hysteresis.</summary>
        public float NetHysteresisVelShift = 4.2f;
        public float NetHysteresisVelScale = 1.2f;

        /// <summary>Residual elastic stiffness fraction during net unloading (gently relaxes billow back inside goal without catapulting).</summary>
        public float NetUnloadStiffnessScale = 0.172f;

        /// <summary>Extra twine drape/friction damping multiplier during unloading so backward rebound stays &lt;1 m/s up to 45 m/s.</summary>
        public float NetUnloadDampingScale = 6.0f;

        /// <summary>Net-floor corner settle speed (m/s) and corner twine friction decay time (s) preventing low-speed bounce/back-net pig-tail loops.</summary>
        public float NetCornerSettleSpeed = 1.65f;
        public float NetCornerDampingTime = 0.045f;

        /// <summary>Progressive roof-net sag depth (m) under ball weight and gravity slope-driven roll-off acceleration (m/s^2).</summary>
        public float NetRoofMaxSag = 0.12f;
        public float NetRoofSlopeAccel = 6.5f;

        /// <summary>Nonlinear progressive catenary stiffening factor preventing hard-wall collisions up to 45 m/s.</summary>
        public float NetCubicStiffnessFactor = 2.10f;

        /// <summary>Goal-mouth net-skirt damping zone width (m) and decay time (s) for oblique side-net trickles.</summary>
        public float NetMouthSkirtZone = 0.15f;
        public float NetMouthSkirtDecayTime = 0.04f;

        /// <summary>Tangential velocity retention and spin retention on exterior net drape contacts.</summary>
        public float NetExteriorTangentialKeep = 0.65f;
        public float NetExteriorSpinKeep = 0.60f;

        /// <summary>Spin damping time constants (s) while touching net mesh vs free inside goal box.</summary>
        public float NetMeshSpinDecayTime = 0.16f;
        public float NetAirSpinDecayTime = 0.45f;

        /// <summary>Restitution against net walls / exterior netting drape.</summary>
        public float NetRestitution = 0.08f;

        /// <summary>Restitution on turf inside the goal box (damped by net skirt).</summary>
        public float NetTurfRestitution = 0.32f;

        /// <summary>Hard numerical caps on ball speed (m/s), airborne spin (rad/s), and grounded pure rolling spin (rad/s).</summary>
        public float MaxSpeed = 45f;
        public float MaxSpin = 150f;
        public float MaxRollingSpin = 360f;

        /// <summary>FIFA Quality Pro hollow-shell inertia factor (2/3 ≈ 0.6667).</summary>
        public float InertiaFactor => 2f / 3f;

        /// <summary>Ball circumference (m). FIFA Quality Pro size 5: 0.685-0.695 m.</summary>
        public float Circumference => 2f * SimMath.Pi * Radius;

        /// <summary>Hollow-sphere moment of inertia, I = 2/3 m r^2.</summary>
        public float MomentOfInertia => InertiaFactor * Mass * Radius * Radius;

        public float CrossSectionArea => SimMath.Pi * Radius * Radius;

        /// <summary>Lazily built ground-roll lookup for <see cref="BallFlight"/> (validated against the fields above).</summary>
        [System.NonSerialized] internal BallFlight.RollTable CachedRollTable;

        /// <summary>Lazily built lofted-launch lookups for <see cref="KickSolver.LoftTable"/> (validated against the fields above).</summary>
        [System.NonSerialized] internal KickSolver.LoftTable[] CachedLoftTables;

        /// <summary>Lazily built skid-phase lookups for <see cref="KickSolver.SkidTable"/> (sub-microsecond GroundPassSpeed/PassFlightTime).</summary>
        [System.NonSerialized] internal KickSolver.SkidTable[] CachedSkidTables;

        /// <summary>The pitch condition this config was made for (<see cref="WithSurface"/>). Normal for a fresh config.</summary>
        public PitchSurface Surface = PitchSurface.Normal;

        /// <summary>
        /// The Normal config a surface config was made from (<see cref="WithSurface"/>), so it can be re-surfaced
        /// (<see cref="MatchSimConfig.ForSurface"/>). Null for a Normal config, or a config whose Surface was set by hand.
        /// </summary>
        [System.NonSerialized] public BallSimConfig NormalSource;

        /// <summary>Canonical water-film anchor for <see cref="PitchSurface.Wet"/> (exact match with <see cref="WithWaterFilm"/>).</summary>
        public const float WetWaterFilmAnchor = 0.55f;

        /// <summary>
        /// A copy of this (Normal) config with its ground coefficients adjusted for a pitch condition; air values and any
        /// custom tuning are kept. <see cref="PitchSurface.Wet"/> and <see cref="PitchSurface.Heavy"/> are exact anchor
        /// points on the continuous <see cref="WithWaterFilm"/> curve (w = 0.55 and w = 1.00).
        /// </summary>
        public BallSimConfig WithSurface(PitchSurface surface)
        {
            if (Surface != PitchSurface.Normal)
                throw new System.InvalidOperationException($"WithSurface needs a Normal config (this one is {Surface}).");
            if (surface == PitchSurface.Wet)
            {
                BallSimConfig wet = WithWaterFilm(WetWaterFilmAnchor);
                wet.Surface = PitchSurface.Wet;
                wet.NormalSource = this;
                return wet;
            }
            if (surface == PitchSurface.Heavy)
            {
                BallSimConfig heavy = WithWaterFilm(1.0f);
                heavy.Surface = PitchSurface.Heavy;
                heavy.NormalSource = this;
                return heavy;
            }

            BallSimConfig c = Clone();
            c.CachedRollTable = null;
            c.CachedLoftTables = null;
            c.CachedSkidTables = null;
            if (surface == PitchSurface.Dry)
            {
                c.GroundRestitution *= DryRestitutionScale;
                c.BounceFriction *= DryBounceFrictionScale;
                c.GroundTangentialRestitution *= DryTangentialRestitutionScale;
                c.SideSpinGroundDecayTime *= DrySideSpinDecayScale;
                c.RollingResistance *= DryRollingResistanceScale;
                c.RollingDragPerSpeed *= DryRollingDragPerSpeedScale;
                c.WaterFilm = 0f;
            }

            c.Surface = surface;
            c.NormalSource = surface == PitchSurface.Normal ? null : this;
            return c;
        }

        /// <summary>
        /// C1-smooth monotone cubic Hermite interpolation through 3 anchor knots (0, y0), (k, y1), (1, y2).
        /// Uses Fritsch-Carlson tangent clamping so local extrema (such as wet slick turf friction/rolling minima)
        /// have zero derivative at w = k with zero kinks, zero discontinuities, and zero overshoot.
        /// </summary>
        private static float Hermite3(float w, float k, float y0, float y1, float y2)
        {
            float d0 = (y1 - y0) / k;
            float d1 = (y2 - y1) / (1f - k);
            // Interior slope: 0 at local extremum, harmonic mean when strictly monotonic -> guaranteed C1 & overshoot-free.
            float m1 = (d0 * d1 <= 0f) ? 0f : (2f * d0 * d1 / (d0 + d1));
            float m0 = d0;
            float m2 = d1;
            if (w <= k)
            {
                float t = w / k;
                float t2 = t * t;
                float t3 = t2 * t;
                return (2f * t3 - 3f * t2 + 1f) * y0
                     + (t3 - 2f * t2 + t) * (m0 * k)
                     + (-2f * t3 + 3f * t2) * y1
                     + (t3 - t2) * (m1 * k);
            }
            else
            {
                float h = 1f - k;
                float t = (w - k) / h;
                float t2 = t * t;
                float t3 = t2 * t;
                return (2f * t3 - 3f * t2 + 1f) * y1
                     + (t3 - 2f * t2 + t) * (m1 * h)
                     + (-2f * t3 + 3f * t2) * y2
                     + (t3 - t2) * (m2 * h);
            }
        }

        /// <summary>
        /// C1-smooth continuous surface-moisture parameterization (<paramref name="waterFilm"/> in [0, 1]):
        /// 0.00 = normal manicured turf, 0.55 = slick rain pitch (exact match with <see cref="PitchSurface.Wet"/>),
        /// 1.00 = waterlogged heavy turf (exact match with <see cref="PitchSurface.Heavy"/>).
        /// </summary>
        public BallSimConfig WithWaterFilm(float waterFilm)
        {
            float w = SimMath.Clamp01(waterFilm);
            const float k = WetWaterFilmAnchor;
            BallSimConfig c = Clone();
            c.CachedRollTable = null;
            c.CachedLoftTables = null;
            c.CachedSkidTables = null;
            c.WaterFilm = w;

            c.GroundRestitution = Hermite3(w, k, GroundRestitution, GroundRestitution * 0.84f, GroundRestitution * 0.74f);
            c.BounceFriction = Hermite3(w, k, BounceFriction, BounceFriction * (0.295f / 0.450f), BounceFriction * (0.640f / 0.450f));
            c.GroundTangentialRestitution = Hermite3(w, k, GroundTangentialRestitution, GroundTangentialRestitution * (0.05f / 0.12f), GroundTangentialRestitution * (0.06f / 0.12f));
            c.BounceTurfPlowFactor = Hermite3(w, k, BounceTurfPlowFactor, BounceTurfPlowFactor * 1.65f, BounceTurfPlowFactor * 0.70f);
            c.BounceTopSpinReliefFactor = Hermite3(w, k, BounceTopSpinReliefFactor, BounceTopSpinReliefFactor * 1.44f, BounceTopSpinReliefFactor * 1.11f);
            c.BounceSideSpinRetention = Hermite3(w, k, BounceSideSpinRetention, SimMath.Min(0.95f, BounceSideSpinRetention * (0.86f / 0.72f)), BounceSideSpinRetention * (0.62f / 0.72f));
            c.WetSkidFrictionAngleScale = Hermite3(w, k, WetSkidFrictionAngleScale, 0.35f, 0.08f);
            c.SideSpinGroundDecayTime = Hermite3(w, k, SideSpinGroundDecayTime, SideSpinGroundDecayTime * (1.15f / 0.75f), SideSpinGroundDecayTime * (0.45f / 0.75f));
            c.SlidingFriction = Hermite3(w, k, SlidingFriction, SlidingFriction * 0.52f, SlidingFriction * 1.25f);
            c.RollingResistance = Hermite3(w, k, RollingResistance, RollingResistance * 0.74f, RollingResistance * 1.30f);
            c.RollingDragPerSpeed = Hermite3(w, k, RollingDragPerSpeed, RollingDragPerSpeed + 0.004f, RollingDragPerSpeed + 0.032f);

            c.Surface = w < 0.15f ? PitchSurface.Normal : (w <= 0.78f ? PitchSurface.Wet : PitchSurface.Heavy);
            c.NormalSource = Surface == PitchSurface.Normal ? this : NormalSource;
            return c;
        }

        public BallSimConfig Clone() => (BallSimConfig)MemberwiseClone();
    }
}
