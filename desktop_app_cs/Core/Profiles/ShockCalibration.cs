namespace InfernoAnalyzer.Core.Profiles;

// Linear stroke-sensor calibration slopes for one axle (left and right share them). Only slopes are stored, so
// zero references do not matter.
public sealed record AxleShockCalibration(
    double WheelPerSensor,
    double DamperPerSensor,
    double? DamperPerWheelFit = null,
    double? WheelR2 = null,
    double? DamperR2 = null,
    double? DamperWheelR2 = null,
    IReadOnlyList<IReadOnlyList<double>>? Points = null,
    IReadOnlyList<int>? ExcludedPoints = null)
{
    public double PotPerWheel => 1.0 / WheelPerSensor;

    public double DamperPerWheel => DamperPerWheelFit ?? DamperPerSensor / WheelPerSensor;
}

public sealed record ShockCalibration(AxleShockCalibration Front, AxleShockCalibration Rear)
{
    public MotionRatios PotWheelRatios() =>
        new(Front.PotPerWheel, Front.PotPerWheel, Rear.PotPerWheel, Rear.PotPerWheel);
}
