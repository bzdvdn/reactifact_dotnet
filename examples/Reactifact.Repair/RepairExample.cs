using System.Globalization;
using System.Text.Json;

namespace Reactifact.RepairExample;

/// <summary>
/// Budget-aware repair assistant: parses project facts from Russian text,
/// selects a design, plans repair stages, prices materials from the local
/// catalog, warns on budget overflow and replans from the plan stage instead of
/// silently shrinking the estimate total.
/// </summary>
public static class RepairExample
{
    /// <summary>Default demo request.</summary>
    public const string DemoText = "Сделай ремонт ванной 5 м², потолок 2.7 м, стиль минимализм, бюджет 30 тысяч";

    /// <summary>Builds the staged repair flow driven by <see cref="Project.Stage"/>.</summary>
    public static Flow BuildFlow(string? catalogPath = null, double? budgetOverride = null)
    {
        var catalog = RepairServices.LoadCatalog(catalogPath ?? FindDataFile("price.csv"));
        var steps = new RepairSteps(catalog, budgetOverride);
        var flow = new Flow("repair");
        var message = flow.Input<UserMsg>();

        flow.Node<Project>(
            "collect",
            steps.Collect,
            Inputs.Of(("message", message)),
            provenance: null);
        flow.Node<Project>(
            "choose_design",
            steps.ChooseDesign,
            Inputs.Of(("project", flow.Watch<Project>().Where(project => project.Stage == "design_choice"))),
            provenance: null);
        flow.Node<Project>(
            "plan",
            steps.Plan,
            Inputs.Of(("project", flow.Watch<Project>().Where(project => project.Stage == "plan"))),
            provenance: null);
        flow.Node<Project>(
            "estimate",
            steps.Estimate,
            Inputs.Of(("project", flow.Watch<Project>().Where(project => project.Stage == "estimate"))),
            provenance: null);
        var approval = flow.Node<Project>(
            "approval",
            steps.Approval,
            Inputs.Of(("project", flow.Watch<Project>().Where(project => project.Stage == "final_approval"))),
            provenance: null);

        flow.Output(approval.Created);
        return flow;
    }

    /// <summary>Runs the repair assistant CLI.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (args.Contains("--help", StringComparer.OrdinalIgnoreCase) || args.Contains("-h", StringComparer.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync("""
                Reactifact.Repair — budget-aware repair planner

                Usage:
                  dotnet run --project examples/Reactifact.Repair -- [--text <request>] [--budget <rubles>]
                      [--csv <file>] [--json]
                """).ConfigureAwait(false);
            return 0;
        }
        var text = ValueOf(args, "--text") ?? DemoText;
        var budgetRaw = ValueOf(args, "--budget");
        double? budget = null;
        if (budgetRaw is not null)
        {
            if (!double.TryParse(budgetRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) || parsed <= 0)
            {
                await error.WriteLineAsync("--budget must be a positive number").ConfigureAwait(false);
                return 2;
            }
            budget = parsed;
        }
        var csvPath = ValueOf(args, "--csv");
        var json = args.Contains("--json", StringComparer.OrdinalIgnoreCase);
        var result = await BuildFlow(budgetOverride: budget).BuildApplication().RunAsync(new UserMsg(text)).ConfigureAwait(false);
        var project = result.Context.Latest<Project>()?.Data;
        if (project is null)
        {
            var reply = result.Context.Latest<ChatReply>()?.Data.Text ?? "Не удалось построить проект.";
            await output.WriteLineAsync(reply).ConfigureAwait(false);
            return 1;
        }
        if (csvPath is not null)
        {
            await File.WriteAllTextAsync(csvPath, RepairServices.EstimateToCsv(project)).ConfigureAwait(false);
            await output.WriteLineAsync($"CSV: {Path.GetFullPath(csvPath)}").ConfigureAwait(false);
            return 0;
        }
        if (json)
        {
            var payload = new
            {
                stage = project.Stage,
                approved = project.Approved,
                replanned = project.Replanned,
                info = project.Info,
                design = project.DesignChoice,
                palette = project.Palette,
                plan = project.Plan,
                estimate = project.Estimate,
            };
            await output.WriteLineAsync(JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonDefaults.Options) { WriteIndented = true }))
                .ConfigureAwait(false);
            return 0;
        }
        await output.WriteLineAsync($"project: {project.Info.RoomType}, {project.Info.FloorArea} м², бюджет {project.Info.Budget:0.##} ₽").ConfigureAwait(false);
        await output.WriteLineAsync($"design: {project.DesignChoice} ({string.Join(", ", project.Palette.Select(pair => $"{pair.Key}={pair.Value}"))})").ConfigureAwait(false);
        await output.WriteLineAsync("plan:").ConfigureAwait(false);
        foreach (var step in project.Plan)
        {
            await output.WriteLineAsync($"  - {step.Name}: {step.Description} [{string.Join("; ", step.Materials)}]").ConfigureAwait(false);
        }
        if (project.Estimate is { } estimate)
        {
            await output.WriteLineAsync("estimate:").ConfigureAwait(false);
            foreach (var line in estimate.Lines)
            {
                await output.WriteLineAsync(
                    $"  - {line.Name}: {line.Quantity?.ToString("0.##", CultureInfo.InvariantCulture)} {line.Unit} × {line.UnitPrice?.ToString("0.##", CultureInfo.InvariantCulture)} = {line.Total?.ToString("0.##", CultureInfo.InvariantCulture)} ₽")
                    .ConfigureAwait(false);
            }
            await output.WriteLineAsync($"  total: {estimate.Total?.ToString("0.##", CultureInfo.InvariantCulture)} ₽").ConfigureAwait(false);
            foreach (var warning in estimate.Warnings)
            {
                await output.WriteLineAsync($"  warning: {warning}").ConfigureAwait(false);
            }
        }
        await output.WriteLineAsync($"stage: {project.Stage}, approved: {project.Approved}, replanned: {project.Replanned}").ConfigureAwait(false);
        return 0;
    }

    private static string FindDataFile(string name)
    {
        foreach (var root in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var path = Path.Combine(root, "data", name);
            if (File.Exists(path))
            {
                return path;
            }
            var example = Path.Combine(root, "examples", "Reactifact.Repair", "data", name);
            if (File.Exists(example))
            {
                return example;
            }
        }
        throw new FileNotFoundException($"data file not found: {name}");
    }

    private static string? ValueOf(string[] args, string option)
    {
        for (var index = 0; index < args.Length; index++)
        {
            if (string.Equals(args[index], option, StringComparison.Ordinal))
            {
                return index + 1 < args.Length ? args[index + 1] : null;
            }
            if (args[index].StartsWith(option + "=", StringComparison.Ordinal))
            {
                return args[index][(option.Length + 1)..];
            }
        }
        return null;
    }
}
