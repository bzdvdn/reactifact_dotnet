using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Reactifact.AspNetCore;

/// <summary>Minimal API endpoints that run and inspect an <see cref="OnlineEvaluator"/> on demand.</summary>
public static class OnlineEvalEndpointExtensions
{
    /// <summary>
    /// Maps <c>POST {prefix}/run</c>, <c>GET {prefix}/report</c> and
    /// <c>GET {prefix}/summary</c> for online evaluation.
    /// </summary>
    public static RouteGroupBuilder MapOnlineEval(
        this IEndpointRouteBuilder endpoints,
        OnlineEvaluator evaluator,
        string prefix = "/api/evals")
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(evaluator);
        var group = endpoints.MapGroup(prefix);
        group.MapPost("/run", async (CancellationToken cancellationToken) =>
        {
            var report = await evaluator.RunOnceAsync(cancellationToken).ConfigureAwait(false);
            return Results.Json(report.ToDictionary(), JsonDefaults.Options);
        });
        group.MapGet("/report", () =>
        {
            if (evaluator.LastReport is not { } report)
            {
                return Results.Json(new Dictionary<string, object?> { ["detail"] = "no eval batch has run yet" },
                    JsonDefaults.Options, statusCode: StatusCodes.Status404NotFound);
            }
            return Results.Json(report.ToDictionary(), JsonDefaults.Options);
        });
        group.MapGet("/summary", () =>
        {
            if (evaluator.LastReport is not { } report)
            {
                return Results.Json(new Dictionary<string, object?> { ["detail"] = "no eval batch has run yet" },
                    JsonDefaults.Options, statusCode: StatusCodes.Status404NotFound);
            }
            return Results.Json(new Dictionary<string, object?>
            {
                ["sampled"] = report.Sampled,
                ["evaluated"] = report.Evaluated,
                ["failed"] = report.Failed,
                ["overall"] = Math.Round(report.Overall, 4),
                ["aggregate"] = report.Aggregate(),
            }, JsonDefaults.Options);
        });
        if (endpoints.ServiceProvider.GetService(typeof(IAuthorizationService)) is not null)
        {
            group.RequireAuthorization();
        }
        return group;
    }
}
