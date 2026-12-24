using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Reactifact.RepairExample;

/// <summary>Deterministic repair-domain helpers: facts, geometry, catalog, estimate and rollback.</summary>
public static partial class RepairServices
{
    /// <summary>Priced catalog item.</summary>
    public sealed record CatalogItem(string Name, double Price, string Unit);

    /// <summary>Loads a price catalog from a CSV file (name, price, unit, ...).</summary>
    public static IReadOnlyList<CatalogItem> LoadCatalog(string path)
    {
        var items = new List<CatalogItem>();
        foreach (var row in ParseCsv(File.ReadAllText(path)))
        {
            if (row.Count < 2)
            {
                continue;
            }
            var name = row[0].Trim();
            if (name.Length == 0 ||
                !double.TryParse(row[1].Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var price))
            {
                continue;
            }
            var unit = row.Count > 2 ? row[2].Trim() : "";
            items.Add(new CatalogItem(name, price, unit));
        }
        return items;
    }

    /// <summary>Finds the cheapest best lexical match for a material query.</summary>
    public static CatalogItem? FindItem(IReadOnlyList<CatalogItem> catalog, string query, double minScore = 0.3)
    {
        CatalogItem? best = null;
        var bestScore = minScore;
        var queryTokens = Tokens(query);
        if (queryTokens.Count == 0)
        {
            return null;
        }
        var normalizedQuery = query.Trim().ToLowerInvariant();
        foreach (var item in catalog)
        {
            var normalizedName = item.Name.ToLowerInvariant();
            var nameTokens = Tokens(item.Name);
            var overlap = queryTokens.Count(token => nameTokens.Any(name => name.Contains(token, StringComparison.Ordinal)));
            var score = (double)overlap / queryTokens.Count;
            if (normalizedName.StartsWith(normalizedQuery, StringComparison.Ordinal) ||
                normalizedName.Contains(" " + normalizedQuery, StringComparison.Ordinal))
            {
                score += 0.5;
            }
            if (score < bestScore - 1e-9)
            {
                continue;
            }
            if (best is null || score > bestScore + 1e-9 || (Math.Abs(score - bestScore) <= 1e-9 && item.Price < best.Price))
            {
                best = item;
                bestScore = score;
            }
        }
        return best;
    }

    /// <summary>Extracts conservative project facts from Russian free text.</summary>
    public static ProjectInfo ParseFacts(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lower = text.ToLowerInvariant();
        var facts = new ProjectInfo();
        foreach (var (stem, value) in new[]
        {
            ("детск", "детская"), ("ванн", "ванная"), ("санузел", "санузел"), ("спальн", "спальня"),
            ("кухн", "кухня"), ("гостин", "гостиная"), ("прихож", "прихожая"), ("коридор", "прихожая"), ("офис", "офис"),
        })
        {
            if (lower.Contains(stem, StringComparison.Ordinal))
            {
                facts = facts with { RoomType = value };
                break;
            }
        }
        foreach (var (stem, value) in new[]
        {
            ("скандинав", "скандинавский"), ("сканди", "скандинавский"), ("лофт", "лофт"),
            ("минимал", "минимализм"), ("прованс", "прованс"), ("неоклассик", "неоклассика"),
            ("классик", "классический"), ("современ", "современный"), ("космич", "космический"),
        })
        {
            if (lower.Contains(stem, StringComparison.Ordinal))
            {
                facts = facts with { Style = value };
                break;
            }
        }
        var ceiling = CeilingRegex().Match(text);
        if (ceiling.Success && TryNumber(ceiling.Groups[1].Value, out var height) && height > 0 && height <= 6)
        {
            facts = facts with { CeilingHeight = height };
        }
        var area = AreaRegex().Match(text);
        if (area.Success && !Near(text, area.Index, "потол") && TryNumber(area.Groups[1].Value, out var areaValue) && areaValue > 0)
        {
            facts = facts with { Area = areaValue };
        }
        var budget = BudgetRegex().Match(text);
        if (budget.Success && TryNumber(budget.Groups[1].Value, out var amount))
        {
            var unit = budget.Groups[2].Value.ToLowerInvariant();
            if (unit.StartsWith("тыс", StringComparison.Ordinal) || unit == "к")
            {
                amount *= 1_000;
            }
            else if (unit.StartsWith("млн", StringComparison.Ordinal) || unit.StartsWith("миллион", StringComparison.Ordinal))
            {
                amount *= 1_000_000;
            }
            facts = facts with { Budget = amount };
        }
        else
        {
            var nearBudget = BudgetNearRegex().Match(text);
            if (nearBudget.Success && TryNumber(nearBudget.Groups[1].Value, out var nearAmount))
            {
                facts = facts with { Budget = nearAmount };
            }
        }
        return EnsureGeometry(facts);
    }

    /// <summary>Computes geometry fields from area, length, width and ceiling height.</summary>
    public static ProjectInfo EnsureGeometry(ProjectInfo info)
    {
        var area = info.Area;
        var length = info.Length;
        var width = info.Width;
        if (area is null && length is not null && width is not null)
        {
            area = Math.Round(length.Value * width.Value, 2);
        }
        else if (area is not null && length is null && width is null)
        {
            var side = Math.Round(Math.Sqrt(area.Value), 2);
            length = side;
            width = side;
        }
        var height = info.CeilingHeight ?? 2.7;
        var l = length ?? 0;
        var w = width ?? 0;
        return info with
        {
            Area = area,
            Length = length,
            Width = width,
            CeilingHeight = height,
            FloorArea = l > 0 && w > 0 ? Math.Round(l * w, 2) : null,
            WallsArea = l > 0 && w > 0 ? Math.Round(2 * (l + w) * height, 2) : null,
            CeilingArea = l > 0 && w > 0 ? Math.Round(l * w, 2) : null,
            Perimeter = l > 0 && w > 0 ? Math.Round(2 * (l + w), 2) : null,
        };
    }

    /// <summary>Returns fallback design options for a style.</summary>
    public static IReadOnlyList<DesignOption> FallbackDesignOptions(string? style)
    {
        var paletteStyle = style ?? "современный";
        var floor = paletteStyle is "лофт" ? "бетонный пол" : paletteStyle is "скандинавский" ? "светлый ламинат" : "керамогранит";
        return
        [
            new DesignOption("Светлый минимализм", "Светлые стены, белый потолок, практичный пол.", new Dictionary<string, string>
            {
                ["style"] = paletteStyle,
                ["wall_color"] = "светло-бежевый",
                ["ceiling_color"] = "белый",
                ["floor_material"] = floor,
            }),
            new DesignOption("Контрастный акцент", "Акцентная стена и графитовый пол.", new Dictionary<string, string>
            {
                ["style"] = paletteStyle,
                ["wall_color"] = "графит",
                ["ceiling_color"] = "белый",
                ["floor_material"] = "тёмный ламинат",
            }),
            new DesignOption("Тёплый уют", "Тёплая гамма и натуральные оттенки.", new Dictionary<string, string>
            {
                ["style"] = paletteStyle,
                ["wall_color"] = "кремовый",
                ["ceiling_color"] = "белый",
                ["floor_material"] = "паркет",
            }),
        ];
    }

    /// <summary>Builds a deterministic repair plan from project facts.</summary>
    public static IReadOnlyList<PlanStep> BuildPlan(ProjectInfo info, bool budgetAware = false)
    {
        var area = info.FloorArea ?? info.Area ?? 10;
        var steps = new List<PlanStep>
        {
            new("Демонтаж", "Снять старое покрытие стен и пола", [$"Грунтовка ~{Math.Max(1, Math.Round(area / 10))} шт"]),
            new("Черновые работы", "Выровнять стены и потолок", ["Штукатурка ~1 шт", "Шпаклёвка ~1 шт"]),
            new("Отделка стен", "Подготовить и покрасить стены", ["Краска ~1 шт"]),
            new("Укладка пола", "Уложить финишное покрытие", [$"Плитка керамогранит ~{area} м²", "Клей для плитки ~1 шт"]),
        };
        if (budgetAware)
        {
            steps = [steps[0] with { Materials = ["Грунтовка ~1 шт"] }, steps[1] with { Materials = ["Штукатурка ~1 шт"] }];
        }
        return steps;
    }

    /// <summary>Prices a plan against the catalog deterministically.</summary>
    public static Estimate BuildEstimate(IReadOnlyList<PlanStep> plan, IReadOnlyList<CatalogItem> catalog, double? budget = null)
    {
        var lines = new List<EstimateLine>();
        var warnings = new List<string>();
        var unpriced = new List<string>();
        var total = 0.0;
        foreach (var step in plan)
        {
            foreach (var material in step.Materials)
            {
                var (quantity, unit, query) = ParseQuantity(material);
                var item = FindItem(catalog, query);
                if (item is null)
                {
                    unpriced.Add(material);
                    continue;
                }
                double? lineTotal = quantity is null ? null : Math.Round(quantity.Value * item.Price, 2);
                lines.Add(new EstimateLine(item.Name, quantity, item.Unit, item.Price, lineTotal));
                if (lineTotal is not null)
                {
                    total += lineTotal.Value;
                }
            }
        }
        if (unpriced.Count > 0)
        {
            warnings.Add($"Не найдено в каталоге: {string.Join(", ", unpriced.Take(3))}");
        }
        if (lines.Count == 0)
        {
            warnings.Add("Не удалось оценить ни одной позиции");
        }
        if (budget is not null && total > budget.Value * 1.1)
        {
            warnings.Add($"Смета ({total:0.##} ₽) превышает бюджет ({budget:0.##} ₽)");
        }
        return new Estimate
        {
            Lines = lines,
            Subtotal = Math.Round(total, 2),
            Total = Math.Round(total, 2),
            Warnings = warnings,
        };
    }

    /// <summary>Renders the approved proposal as a semicolon-separated CSV worksheet.</summary>
    public static string EstimateToCsv(Project project)
    {
        static string Ru(double? value) => value is null ? "" : value.Value.ToString("0.##", CultureInfo.InvariantCulture).Replace('.', ',');
        var builder = new StringBuilder("\ufeff");
        builder.AppendLine($"План · Комната: {project.Info.RoomType ?? ""}");
        for (var index = 0; index < project.Plan.Count; index++)
        {
            var step = project.Plan[index];
            builder.AppendLine($"{index + 1};{Escape(step.Name)};{Escape(step.Description)}");
        }
        if (project.Estimate is { } estimate)
        {
            builder.AppendLine();
            builder.AppendLine("Смета");
            builder.AppendLine("Описание;Кол-во;Ед;Цена за ед;Сумма");
            foreach (var line in estimate.Lines)
            {
                builder.AppendLine($"{Escape(line.Name)};{Ru(line.Quantity)};{Escape(line.Unit)};{Ru(line.UnitPrice)};{Ru(line.Total)}");
            }
            builder.AppendLine($"Итого;;;;{Ru(estimate.Total)}");
            foreach (var warning in estimate.Warnings)
            {
                builder.AppendLine($"Примечание:;{Escape(warning)}");
            }
        }
        return builder.ToString();
    }

    /// <summary>Returns the earliest stage invalidated by changed fields.</summary>
    public static string RollbackTarget(IReadOnlyCollection<string> changedFields)
    {
        var order = new[] { "collect", "design_choice", "plan", "estimate" };
        var stages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["room_type"] = "collect",
            ["style"] = "design_choice",
            ["wall_color"] = "design_choice",
            ["ceiling_color"] = "design_choice",
            ["floor_material"] = "design_choice",
            ["area"] = "plan",
            ["length"] = "plan",
            ["width"] = "plan",
            ["ceiling_height"] = "plan",
            ["budget"] = "estimate",
        };
        return changedFields
            .Select(field => stages.GetValueOrDefault(field))
            .Where(stage => stage is not null)
            .OrderBy(stage => Array.IndexOf(order, stage))
            .FirstOrDefault() ?? "estimate";
    }

    private static (double? Quantity, string Unit, string Query) ParseQuantity(string material)
    {
        var match = QuantityRegex().Match(material);
        var query = QuantityRegex().Replace(material, "").Trim(' ', '.', ',', '-');
        if (!match.Success || !TryNumber(match.Groups[1].Value, out var quantity))
        {
            return (null, "", query);
        }
        return (quantity, match.Groups[2].Value.ToLowerInvariant(), query);
    }

    private static bool TryNumber(string raw, out double value) =>
        double.TryParse(raw.Replace(" ", "").Replace(",", "."), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static bool Near(string text, int position, string word) =>
        text[Math.Max(0, position - 16)..position].Contains(word, StringComparison.OrdinalIgnoreCase);

    private static List<string> Tokens(string text)
    {
        var tokens = new List<string>();
        var builder = new StringBuilder();
        foreach (var ch in text.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch))
            {
                builder.Append(ch);
            }
            else if (builder.Length > 0)
            {
                tokens.Add(builder.ToString().TrimEnd('а', 'я', 'ы', 'и', 'й', 'ь', 'е', 'о', 'у'));
                builder.Clear();
            }
        }
        if (builder.Length > 0)
        {
            tokens.Add(builder.ToString().TrimEnd('а', 'я', 'ы', 'и', 'й', 'ь', 'е', 'о', 'у'));
        }
        return tokens.Where(token => token.Length >= 2).Distinct(StringComparer.Ordinal).ToList();
    }

    private static List<List<string>> ParseCsv(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var index = 0; index < text.Length; index++)
        {
            var ch = text[index];
            if (quoted)
            {
                if (ch == '"' && index + 1 < text.Length && text[index + 1] == '"')
                {
                    field.Append('"');
                    index++;
                }
                else if (ch == '"')
                {
                    quoted = false;
                }
                else
                {
                    field.Append(ch);
                }
            }
            else if (ch == '"')
            {
                quoted = true;
            }
            else if (ch == ',')
            {
                row.Add(field.ToString());
                field.Clear();
            }
            else if (ch == '\n')
            {
                row.Add(field.ToString().TrimEnd('\r'));
                field.Clear();
                rows.Add(row);
                row = [];
            }
            else
            {
                field.Append(ch);
            }
        }
        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }
        return rows;
    }

    private static string Escape(string value) => value.Replace("\"", "\"\"", StringComparison.Ordinal);

    [GeneratedRegex(@"(\d+(?:[.,]\d+)?)\s*(?:м²|м2|кв\.?\s*м|метр\w*|\bм\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AreaRegex();

    [GeneratedRegex(@"потол\w*[^\d]{0,12}(\d+(?:[.,]\d+)?)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CeilingRegex();

    [GeneratedRegex(@"(\d[\d\s]*(?:[.,]\d+)?)\s*(тыс\w*|к\b|млн\w*|миллион\w*|руб\w*|₽|р\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BudgetRegex();

    [GeneratedRegex(@"(?:бюджет\w*|потратить|уложиться)\D{0,12}(\d[\d\s]*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BudgetNearRegex();

    [GeneratedRegex(@"[~≈]\s*(\d+(?:[.,]\d+)?)\s*(м²|м2|[а-яё]{1,8})?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QuantityRegex();
}
