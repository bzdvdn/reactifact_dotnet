namespace Reactifact.RepairExample;

/// <summary>User message triggering the repair assistant.</summary>
public sealed record UserMsg(string Text);

/// <summary>Chat reply artifact.</summary>
public sealed record ChatReply(string Text);

/// <summary>Interactive design selection reply.</summary>
public sealed record DesignChoice(string Answer);

/// <summary>Interactive final-approval reply.</summary>
public sealed record ApprovalDecision(bool Approved, string? Reason = null);

/// <summary>Extracted project facts with deterministic geometry.</summary>
public sealed record ProjectInfo
{
    /// <summary>Room type, e.g. ванная.</summary>
    public string? RoomType { get; init; }
    /// <summary>Floor area in square meters.</summary>
    public double? Area { get; init; }
    /// <summary>Ceiling height in meters.</summary>
    public double? CeilingHeight { get; init; }
    /// <summary>Length in meters.</summary>
    public double? Length { get; init; }
    /// <summary>Width in meters.</summary>
    public double? Width { get; init; }
    /// <summary>Budget in rubles.</summary>
    public double? Budget { get; init; }
    /// <summary>Design style keyword.</summary>
    public string? Style { get; init; }
    /// <summary>Wall color.</summary>
    public string? WallColor { get; init; }
    /// <summary>Ceiling color.</summary>
    public string? CeilingColor { get; init; }
    /// <summary>Floor material.</summary>
    public string? FloorMaterial { get; init; }
    /// <summary>Computed floor area.</summary>
    public double? FloorArea { get; init; }
    /// <summary>Computed wall area.</summary>
    public double? WallsArea { get; init; }
    /// <summary>Computed ceiling area.</summary>
    public double? CeilingArea { get; init; }
    /// <summary>Computed perimeter.</summary>
    public double? Perimeter { get; init; }
}

/// <summary>One fallback design option.</summary>
public sealed record DesignOption(string Name, string Description, IReadOnlyDictionary<string, string> Palette);

/// <summary>One repair plan stage with materials.</summary>
public sealed record PlanStep(string Name, string Description, IReadOnlyList<string> Materials);

/// <summary>One priced estimate line.</summary>
public sealed record EstimateLine(string Name, double? Quantity, string Unit, double? UnitPrice, double? Total);

/// <summary>Deterministic material estimate with warnings.</summary>
public sealed record Estimate
{
    /// <summary>Priced lines.</summary>
    public IReadOnlyList<EstimateLine> Lines { get; init; } = [];
    /// <summary>Subtotal in rubles.</summary>
    public double? Subtotal { get; init; }
    /// <summary>Total in rubles.</summary>
    public double? Total { get; init; }
    /// <summary>Warnings including unpriced items and budget checks.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>Project state machine artifact driven by its Stage field.</summary>
public sealed record Project
{
    /// <summary>Current stage: collect → design_choice → plan → estimate → final_approval → assistant.</summary>
    public string Stage { get; init; } = "collect";
    /// <summary>Collected facts and geometry.</summary>
    public ProjectInfo Info { get; init; } = new();
    /// <summary>Fallback design options.</summary>
    public IReadOnlyList<DesignOption> DesignOptions { get; init; } = [];
    /// <summary>Chosen design option name.</summary>
    public string DesignChoice { get; init; } = "";
    /// <summary>Chosen palette.</summary>
    public IReadOnlyDictionary<string, string> Palette { get; init; } = new Dictionary<string, string>();
    /// <summary>Repair plan steps.</summary>
    public IReadOnlyList<PlanStep> Plan { get; init; } = [];
    /// <summary>Computed estimate.</summary>
    public Estimate? Estimate { get; init; }
    /// <summary>Whether the project already replanned once after exceeding budget.</summary>
    public bool Replanned { get; init; }
    /// <summary>Whether the plan was approved.</summary>
    public bool Approved { get; init; }
}
