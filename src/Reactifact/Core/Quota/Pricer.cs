namespace Reactifact;

/// <summary>Computes the cost of one LLM call from model and token counts.</summary>
/// <param name="model">Model id reported by the provider (or request).</param>
/// <param name="promptTokens">Prompt/input tokens.</param>
/// <param name="completionTokens">Completion/output tokens.</param>
/// <returns>Cost in any unit the caller uses consistently with <see cref="Budget.MaxCost"/>.</returns>
public delegate double Pricer(string model, long promptTokens, long completionTokens);
