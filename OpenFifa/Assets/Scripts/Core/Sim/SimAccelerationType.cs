namespace OpenFifa.Core
{
    /// <summary>
    /// 7-tier AcceleRATE profile (EA FC style):
    /// Explosive -&gt; MostlyExplosive -&gt; ControlledExplosive -&gt; Controlled -&gt; ControlledLengthy -&gt; MostlyLengthy -&gt; Lengthy.
    /// Explosive builds accelerate quickest from standstill; Lengthy builds pull harder near top speed.
    /// </summary>
    public enum SimAccelerationType
    {
        Controlled = 0,
        Explosive = 1,
        Lengthy = 2,
        MostlyExplosive = 3,
        ControlledExplosive = 4,
        ControlledLengthy = 5,
        MostlyLengthy = 6,
    }
}
