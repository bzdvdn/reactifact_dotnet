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
    public static Flow BuildFlow(string? catalogPath = null, double? budgetOverride = null, bool interactive = false)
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
        if (interactive)
        {
            flow.Node<Project>(
                "ask_design",
                steps.AskDesign,
                Inputs.Of(("project", flow.Watch<Project>().Where(project => project.Stage == "design_choice"))),
                provenance: null);
            flow.Node<Project>(
                "apply_design",
                steps.ApplyDesign,
                Inputs.Of(("answer", flow.Watch<DesignChoice>("design"))),
                provenance: null);
        }
        else
        {
            flow.Node<Project>(
                "choose_design",
                steps.ChooseDesign,
                Inputs.Of(("project", flow.Watch<Project>().Where(project => project.Stage == "design_choice"))),
                provenance: null);
        }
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
        if (interactive)
        {
            flow.Node<Project>(
                "ask_approval",
                steps.AskApproval,
                Inputs.Of(("project", flow.Watch<Project>().Where(project => project.Stage == "final_approval"))),
                provenance: null);
            var applyApproval = flow.Node<Project>(
                "apply_approval",
                steps.ApplyApproval,
                Inputs.Of(("answer", flow.Watch<ApprovalDecision>("approval"))),
                provenance: null);
            flow.Output(applyApproval.Created);
        }
        else
        {
            var approval = flow.Node<Project>(
                "approval",
                steps.Approval,
                Inputs.Of(("project", flow.Watch<Project>().Where(project => project.Stage == "final_approval"))),
                provenance: null);
            flow.Output(approval.Created);
        }
        return flow;
    }

    /// <summary>Builds the repair application (deterministic or interactive).</summary>
    public static Application BuildApplication(
        bool interactive = false,
        ITraceStore? traceStore = null,
        string? catalogPath = null,
        double? budgetOverride = null) =>
        BuildFlow(catalogPath, budgetOverride, interactive).BuildApplication(new RunConfig
        {
            Traces = true,
            TraceStore = traceStore,
            Budget = new Budget { MaxRuns = 200 },
        });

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
                  dotnet run --project examples/Reactifact.Repair -- chat
                  dotnet run --project examples/Reactifact.Repair -- web [--url=<url>] [--data=<dir>]

                chat runs the interactive design/approval HITL loop.
                web starts the ASP.NET Core host on :5088.
                """).ConfigureAwait(false);
            return 0;
        }
        if (args.Contains("web", StringComparer.OrdinalIgnoreCase) || args.Contains("--web", StringComparer.OrdinalIgnoreCase))
        {
            var webUrl = args.FirstOrDefault(argument => argument.StartsWith("--url=", StringComparison.Ordinal))?[6..]
                         ?? "http://127.0.0.1:5088";
            var dataDir = args.FirstOrDefault(argument => argument.StartsWith("--data=", StringComparison.Ordinal))?[7..];
            await using var web = RepairServer.BuildWebApplication(webUrl, dataDir);
            await output.WriteLineAsync($"Reactifact repair web: {webUrl}").ConfigureAwait(false);
            await output.WriteLineAsync($"Chat: {webUrl}/api/chat  Traces: {webUrl}/traces").ConfigureAwait(false);
            await web.RunAsync().ConfigureAwait(false);
            return 0;
        }
        if (args.Contains("chat", StringComparer.OrdinalIgnoreCase))
        {
            var chat = RepairChat.BuildChat();
            await output.WriteLineAsync("Ремонтный ассистент. Опишите комнату (тип, площадь, бюджет).").ConfigureAwait(false);
            while (true)
            {
                await output.WriteAsync("Вы: ").ConfigureAwait(false);
                var input = Console.ReadLine();
                if (input is null)
                {
                    break;
                }
                input = input.Trim();
                if (input.Length == 0)
                {
                    continue;
                }
                if (input is "exit" or "quit")
                {
                    break;
                }
                if (input == "new")
                {
                    await chat.DeleteSessionAsync(RepairChat.SessionId).ConfigureAwait(false);
                    await output.WriteLineAsync("Новая сессия.").ConfigureAwait(false);
                    continue;
                }
                var turn = await chat.InvokeAsync(input, RepairChat.SessionId).ConfigureAwait(false);
                await output.WriteLineAsync(turn.Waiting ? turn.PendingQuestion ?? turn.Reply : turn.Reply).ConfigureAwait(false);
            }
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
        var result = await BuildApplication(budgetOverride: budget).RunAsync(new UserMsg(text)).ConfigureAwait(false);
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
