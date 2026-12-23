namespace Reactifact;

/// <summary>Named, ordered collection of eval cases.</summary>
/// <typeparam name="TInput">Case input type.</typeparam>
/// <typeparam name="TExpected">Expected output type.</typeparam>
public sealed class EvalDataset<TInput, TExpected>
{
    /// <summary>Creates a dataset and validates that case ids are unique.</summary>
    public EvalDataset(string name, IEnumerable<EvalCase<TInput, TExpected>> cases)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(cases);
        var list = cases.ToArray();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var evalCase in list)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(evalCase.Id);
            if (!seen.Add(evalCase.Id))
            {
                throw new ArgumentException($"duplicate eval case id '{evalCase.Id}'", nameof(cases));
            }
        }
        Name = name;
        Cases = list;
    }

    /// <summary>Dataset name.</summary>
    public string Name { get; }

    /// <summary>Cases in declaration order.</summary>
    public IReadOnlyList<EvalCase<TInput, TExpected>> Cases { get; }
}
