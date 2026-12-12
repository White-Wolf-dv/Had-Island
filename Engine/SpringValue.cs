namespace HadIsland.Engine;

public sealed class SpringValue
{
    public double Value { get; private set; }
    public double Velocity { get; private set; }
    public double Target { get; set; }
    public double Stiffness { get; set; }
    public double Damping { get; set; }
    public double Precision { get; set; }

    public SpringValue(
        double initialValue,
        double stiffness = 310.0,
        double damping = 25.5,
        double precision = 0.08)
    {
        Value = initialValue;
        Target = initialValue;
        Stiffness = stiffness;
        Damping = damping;
        Precision = precision;
    }

    public bool IsSettled =>
        Math.Abs(Target - Value) < Precision &&
        Math.Abs(Velocity) < (Precision * 4.0);

    public void Configure(double stiffness, double damping)
    {
        Stiffness = stiffness;
        Damping = damping;
    }

    public void Snap(double value)
    {
        Value = value;
        Target = value;
        Velocity = 0;
    }

    public void Step(double dt)
    {
        if (IsSettled)
        {
            Value = Target;
            Velocity = 0;
            return;
        }

        const double maxSubStep = 1.0 / 180.0;
        double remaining = Math.Min(dt, 0.04);
        while (remaining > 0)
        {
            double step = Math.Min(remaining, maxSubStep);
            double force = (Target - Value) * Stiffness;
            double acceleration = force - (Velocity * Damping);
            Velocity += acceleration * step;
            Value += Velocity * step;
            remaining -= step;
        }
    }
}
