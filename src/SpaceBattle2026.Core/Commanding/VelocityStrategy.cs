namespace SpaceBattle2026.Core;

internal sealed class VelocityStrategy : IPropertyStrategy
{
    public object Resolve(IGameItem item) => Calculate(item);

    internal static IntVector Calculate(IGameItem item)
    {
        var angle = (double)item.GetValue("Direction");
        var speed = (double)item.GetValue("Speed");
        return new IntVector(
            ToComponent(Math.Cos(angle), speed),
            ToComponent(Math.Sin(angle), speed));
    }

    private static int ToComponent(double projection, double speed) =>
        checked((int)Math.Round(projection * speed));
}

internal readonly record struct RotationSettings(int DirectionCount, double StepRadians)
{
    public static RotationSettings FromStep(double stepRadians) =>
        new(Math.Max(2, (int)Math.Round(2 * Math.PI / stepRadians)), stepRadians);

    public int AdvanceStep(int currentStep, int delta)
    {
        var modulo = (currentStep + delta) % DirectionCount;
        return modulo < 0 ? modulo + DirectionCount : modulo;
    }

    public double ComputeAngle(double baseDirection, int step)
    {
        if (step == 0)
            return baseDirection;

        var half = DirectionCount / 2;
        var signedStep = step > half ? step - DirectionCount : step;
        return baseDirection + signedStep * StepRadians;
    }
}
