namespace Reactifact.RepairExample;

/// <summary>Typed steps for the staged repair planner.</summary>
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
}
