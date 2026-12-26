namespace Reactifact.RepairExample;

/// <summary>Typed steps for the staged repair planner (deterministic and interactive modes).</summary>
internal sealed class RepairSteps(
    IReadOnlyList<RepairServices.CatalogItem> catalog,
    double? budgetOverride)
{
    [Node]
    public NodeOutput<Project> Collect(Artifact<UserMsg> message, Changes changes)
    {
        var info = RepairServices.ParseFacts(message.Data.Text);
        if (budgetOverride is not null)
        {
            info = info with { Budget = budgetOverride };
        }
        if (info.RoomType is null || info.Area is null || info.Budget is null)
        {
            changes.Create(new ChatReply("Уточните тип помещения, площадь и бюджет."), "reply:collect");
            return NodeOutput<Project>.None;
        }
        var project = new Project
        {
            Stage = "design_choice",
            Info = info,
            DesignOptions = RepairServices.FallbackDesignOptions(info.Style),
        };
        changes.Create(project, "project:1");
        return NodeOutput<Project>.None;
    }

    [Node]
    public NodeOutput<Project> ChooseDesign(Artifact<Project> project, Changes changes)
    {
        var option = project.Data.DesignOptions[0];
        changes.Update(project.Id, project.Data with
        {
            Stage = "plan",
            DesignChoice = option.Name,
            Palette = option.Palette,
        });
        return NodeOutput<Project>.None;
    }

    [Node]
    public NodeOutput<Project> AskDesign(
        Artifact<Project> project,
        IReadOnlyContext context,
        Human<Project> human)
    {
        if (context.HasPendingQuestion())
        {
            return NodeOutput<Project>.None;
        }
        var options = string.Join("\n", project.Data.DesignOptions.Select((option, index) =>
            $"  {index + 1}. {option.Name} — {option.Description}"));
        return human.Ask<DesignChoice>(
            $"Выберите вариант дизайна:\n{options}\n\nОтветьте номером варианта (например, 1).",
            QuestionKind.General,
            notes: new Dictionary<string, object?> { ["project_id"] = project.Id },
            id: $"design:{project.Id}");
    }

    [Node]
    public NodeOutput<Project> ApplyDesign(
        Artifact<DesignChoice> answer,
        IReadOnlyContext context,
        Changes changes)
    {
        var project = context.List<Project>().LastOrDefault();
        if (project is null || project.Data.Stage != "design_choice")
        {
            return NodeOutput<Project>.None;
        }
        var options = project.Data.DesignOptions;
        var raw = (answer.Data.Answer ?? "").Trim();
        DesignOption? option = null;
        if (int.TryParse(raw, out var number) && number >= 1 && number <= options.Count)
        {
            option = options[number - 1];
        }
        option ??= options.FirstOrDefault(candidate =>
                        string.Equals(candidate.Name, raw, StringComparison.OrdinalIgnoreCase))
                    ?? options.FirstOrDefault();
        if (option is null)
        {
            return NodeOutput<Project>.None;
        }
        changes.Update(project.Id, project.Data with
        {
            Stage = "plan",
            DesignChoice = option.Name,
            Palette = option.Palette,
        });
        return NodeOutput<Project>.None;
    }

    [Node]
    public NodeOutput<Project> Plan(Artifact<Project> project, Changes changes)
    {
        var steps = RepairServices.BuildPlan(project.Data.Info);
        changes.Update(project.Id, project.Data with { Stage = "estimate", Plan = steps });
        return NodeOutput<Project>.None;
    }

    [Node]
    public NodeOutput<Project> Estimate(Artifact<Project> project, Changes changes)
    {
        var data = project.Data;
        var estimateData = RepairServices.BuildEstimate(data.Plan, catalog, data.Info.Budget);
        if (data.Estimate is null &&
            data.Info.Budget is { } budget && estimateData.Total > budget * 1.1 && !data.Replanned)
        {
            changes.Update(project.Id, data with
            {
                Stage = "estimate",
                Plan = RepairServices.BuildPlan(data.Info, budgetAware: true),
                Replanned = true,
            });
            return NodeOutput<Project>.None;
        }
        changes.Update(project.Id, data with
        {
            Stage = "final_approval",
            Estimate = estimateData,
        });
        return NodeOutput<Project>.None;
    }

    [Node]
    public NodeOutput<Project> Approval(Artifact<Project> project, Changes changes)
    {
        var approved = project.Data with { Stage = "assistant", Approved = true };
        changes.Update(project.Id, approved);
        changes.Create(new ChatReply($"План из {approved.Plan.Count} этапов согласован. Итого: {approved.Estimate?.Total:0.##} ₽."), "reply:done");
        return NodeOutput<Project>.None;
    }

    [Node]
    public NodeOutput<Project> AskApproval(
        Artifact<Project> project,
        IReadOnlyContext context,
        Human<Project> human)
    {
        if (context.HasPendingQuestion())
        {
            return NodeOutput<Project>.None;
        }
        var total = project.Data.Estimate?.Total ?? 0;
        var warnings = project.Data.Estimate?.Warnings.Count > 0
            ? "\n" + string.Join("\n", project.Data.Estimate.Warnings)
            : "";
        return human.Ask<ApprovalDecision>(
            $"Смета готова: {total:0.##} ₽.{warnings}\n\nСогласовать план? Ответьте «да» или «нет».",
            QuestionKind.Approval,
            notes: new Dictionary<string, object?>
            {
                ["project_id"] = project.Id,
                ["total"] = total,
            },
            id: $"approval:{project.Id}");
    }

    [Node]
    public NodeOutput<Project> ApplyApproval(
        Artifact<ApprovalDecision> answer,
        IReadOnlyContext context,
        Changes changes)
    {
        var project = context.List<Project>().LastOrDefault();
        if (project is null || project.Data.Stage != "final_approval")
        {
            return NodeOutput<Project>.None;
        }
        var approved = answer.Data.Approved;
        changes.Update(project.Id, project.Data with
        {
            Stage = "assistant",
            Approved = approved,
        });
        var total = project.Data.Estimate?.Total;
        var reply = approved
            ? $"План из {project.Data.Plan.Count} этапов согласован. Итого: {total:0.##} ₽."
            : $"План отклонён. Итого: {total:0.##} ₽. Измените бюджет или опишите проект заново.";
        changes.Create(new ChatReply(reply), $"reply:{project.Id}:done");
        return NodeOutput<Project>.None;
    }
}
