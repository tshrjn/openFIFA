namespace OpenFifa.Core
{
    /// <summary>
    /// Legacy Unity-Rigidbody ball configuration retained for backward compatibility with <c>US003_BallConfigTests</c>.
    /// Live match simulation physics is governed exclusively by FIFA Quality Pro <see cref="BallSimConfig"/>.
    /// </summary>
    public class BallPhysicsData
    {
        public float Mass { get; }
        public float Drag { get; }
        public float AngularDrag { get; }
        public float Bounciness { get; }
        public float DynamicFriction { get; }
        public float StaticFriction { get; }

        public BallPhysicsData(
            float mass = 0.43f,
            float drag = 0.1f,
            float angularDrag = 0.5f,
            float bounciness = 0.8f,
            float dynamicFriction = 0.5f,
            float staticFriction = 0.5f)
        {
            Mass = mass;
            Drag = drag;
            AngularDrag = angularDrag;
            Bounciness = bounciness;
            DynamicFriction = dynamicFriction;
            StaticFriction = staticFriction;
        }
    }
}
