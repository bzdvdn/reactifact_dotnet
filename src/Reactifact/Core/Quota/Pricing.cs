namespace Reactifact;

/// <summary>Helpers for applying an injectable <see cref="Pricer"/>.</summary>
public static class Pricing
{
    /// <summary>Applies <paramref name="pricer"/> and validates that the result is finite and non-negative.</summary>
    public static double CostOf(Pricer pricer, string model, long promptTokens, long completionTokens)
    {
        ArgumentNullException.ThrowIfNull(pricer);
        if (promptTokens < 0 || completionTokens < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(promptTokens), "token counts must be non-negative");
        }
        var cost = pricer(model ?? "", promptTokens, completionTokens);
        if (double.IsNaN(cost) || double.IsInfinity(cost) || cost < 0)
        {
            throw new InvalidOperationException("pricer must return a finite non-negative cost");
        }
        return cost;
    }
}
