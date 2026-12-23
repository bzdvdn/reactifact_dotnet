namespace Reactifact.DevOps;

/// <summary>Runnable guardrail demo (no LLM or network required).</summary>
public static class DevOpsSafetyDemo
{
    /// <summary>Runs the guardrail walkthrough.</summary>
    public static async Task RunAsync()
    {
        Console.WriteLine("devops trust & safety — custom guardrails\n");
        var guardrail = new ProductionChangeGuardrail();
        var context = new Context();
        Console.WriteLine("1. A custom guardrail is just Name + Check(data, context):");
        foreach (var text in new[]
                 {
                     "delete the prod pods",
                     "delete the prod pods CHG-1042",
                     "restart the staging cluster",
                 })
        {
            var decision = guardrail.Check(new K8sProblem(text), context);
            Console.WriteLine($"  {text,-46} {decision.Action.ToString().ToLowerInvariant()} {decision.Reason}".TrimEnd());
        }

        Console.WriteLine("\n2. Built-in + custom redaction rewrite the payload before commit:");
        var policy = DevOpsGuardrails.Policy();
        var redacted = policy.Evaluate(new UserMsg("db password=hunter2, ping ops@corp.com"), context);
        Console.WriteLine($"  redacted -> {((UserMsg)redacted.Data!).Text}");

        Console.WriteLine("\n3. End-to-end: the router's produced K8sProblem is blocked:");
        var blocked = DevOpsResources.Build(memoryBackend: new InMemoryKeyValueStore());
        try
        {
            await DevOpsFlow.BuildApplication(blocked).RunAsync(new UserMsg("delete the prod pods"));
            Console.WriteLine("  unexpectedly allowed");
        }
        catch (GuardrailViolation ex)
        {
            Console.WriteLine($"  GuardrailViolation: {ex.Message}");
        }

        Console.WriteLine("\n4. Same policy with onViolation=Flag: allowed:");
        var flagged = DevOpsResources.Build(
            memoryBackend: new InMemoryKeyValueStore(),
            onViolation: GuardrailAction.Flag);
        var result = await DevOpsFlow.BuildApplication(flagged).RunAsync(new UserMsg("delete the prod pods"));
        Console.WriteLine($"  K8sProblem committed: {result.Context.Latest<K8sProblem>() is not null}");
        Console.WriteLine($"  reports: {result.Context.List<K8sReport>().Count}");
    }
}
