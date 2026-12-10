namespace HadIsland.Engine;

/// <summary>
/// Under-damped spring physics interpolator modeled after Apple's SwiftUI/UIKit springs.
/// </summary>
public sealed class SpringValue
{
    public double Value { get; private set; }
    public double Velocity { get; private set; }
    public double Target { get; set; }
    public double Stiffness { get; set; }
    public double Damping { get; set; }

    public SpringValue(double initialValue, double stiffness = 310.0, double damping = 25.5)
    {
        Value = initialValue;
        Target = initialValue;
        Stiffness = stiffness;
        Damping = damping;
    }

    public bool IsSettled =>
        Math.Abs(Target - Value) < 0.08 && Math.Abs(Velocity) < 0.08;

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

        const double maxSubStep = 1.0 / 120.0;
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
