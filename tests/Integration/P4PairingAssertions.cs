using System;

internal static class P4PairingAssertions
{
    internal static void RequireTick(long expected, long actual, long tolerance)
    {
        if (expected <= 0 || actual <= 0 || tolerance < 0 || Math.Abs(actual - expected) > tolerance)
            throw new InvalidOperationException("Saved clock mismatch. Expected " + expected + ", sampled " + actual +
                ", delta " + (actual - expected) + ", tolerance " + tolerance + ".");
    }

    internal static double RequirePosition(double expectedX, double expectedY, double expectedZ,
        double actualX, double actualY, double actualZ, double tolerance)
    {
        double dx = actualX - expectedX, dy = actualY - expectedY, dz = actualZ - expectedZ;
        double error = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        if (double.IsNaN(error) || double.IsInfinity(error) || tolerance < 0 || error > tolerance)
            throw new InvalidOperationException("Absolute pose mismatch. Error " + error + ", tolerance " + tolerance + ".");
        return error;
    }
}
