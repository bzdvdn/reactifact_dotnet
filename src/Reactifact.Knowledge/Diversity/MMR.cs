namespace Reactifact.Knowledge;

/// <summary>Maximal Marginal Relevance settings; lambda 1 is pure relevance, 0 pure novelty.</summary>
public sealed record MMR
{
    /// <summary>Creates MMR settings.</summary>
    /// <param name="lambda">Balance in [0, 1] (default 0.5).</param>
    public MMR(double lambda = 0.5)
    {
        if (lambda is < 0 or > 1)
        {
            throw new ConfigException("MMR.Lambda must be between 0 and 1");
        }
        Lambda = lambda;
    }

    /// <summary>Balance between relevance and novelty.</summary>
    public double Lambda { get; init; }
}
