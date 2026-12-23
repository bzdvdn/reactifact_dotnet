namespace Reactifact.Knowledge;

/// <summary>Vector math and dimension validation helpers.</summary>
public static class VectorMath
{
    /// <summary>Validates a vector length against an optional expected dimension.</summary>
    public static int CheckDimensions(int? expected, IReadOnlyList<float> vector, string backend)
    {
        ArgumentNullException.ThrowIfNull(vector);
        if (vector.Count == 0)
        {
            throw new ConfigException($"{backend} vector must not be empty");
        }
        if (expected is { } size && vector.Count != size)
        {
            throw new ConfigException(
                $"{backend} index is {size}-dimensional, but a {vector.Count}-dimensional vector arrived");
        }
        return vector.Count;
    }

    /// <summary>Cosine similarity in [-1, 1]; zero vectors score 0.</summary>
    public static double Cosine(IReadOnlyList<float> left, IReadOnlyList<float> right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        if (left.Count != right.Count)
        {
            throw new ConfigException($"vector dimensions differ: {left.Count} vs {right.Count}");
        }
        double dot = 0;
        double leftNorm = 0;
        double rightNorm = 0;
        for (var i = 0; i < left.Count; i++)
        {
            dot += left[i] * right[i];
            leftNorm += left[i] * left[i];
            rightNorm += right[i] * right[i];
        }
        if (leftNorm == 0 || rightNorm == 0)
        {
            return 0;
        }
        return dot / (Math.Sqrt(leftNorm) * Math.Sqrt(rightNorm));
    }

    /// <summary>Clamps a similarity score into [-1, 1].</summary>
    public static double Clamp(double value) => Math.Max(-1.0, Math.Min(1.0, value));
}
