using System.Net;
using System.Text;
using System.Text.Json;
using Reactifact;
using Reactifact.RepairExample;
using Repair = Reactifact.RepairExample.RepairExample;

namespace Reactifact.Tests;

public class RepairInteractiveTests
{
    private static StringContent Json(string json) =>
        new(json, Encoding.UTF8, "application/json");

    [Fact]
    public async Task Interactive_Flow_Asks_Design_And_Approval_Then_Finalizes()
    {
        var app = Repair.BuildApplication(interactive: true);
        var context = new Context();
        context.Create(new UserMsg(Repair.DemoText));

        await app.RunAsync(context);
        var design = Assert.Single(context.PendingQuestions());
        Assert.Equal(ArtifactTypes.IdOf<DesignChoice>(), design.Data.AnswerTypeId);
        Assert.Contains("Выберите вариант дизайна", design.Data.Question);
        Assert.Equal("design_choice", context.Latest<Project>()!.Data.Stage);

        context.ResolveQuestion(design.Id, new DesignChoice("2"));
        await app.RunAsync(context);
        var approval = Assert.Single(context.PendingQuestions());
        Assert.Equal(ArtifactTypes.IdOf<ApprovalDecision>(), approval.Data.AnswerTypeId);
        Assert.Contains("Согласовать план?", approval.Data.Question);
        var projectBeforeApproval = context.Latest<Project>()!.Data;
        Assert.Equal("final_approval", projectBeforeApproval.Stage);
        Assert.Equal("Контрастный акцент", projectBeforeApproval.DesignChoice);
        Assert.False(projectBeforeApproval.Approved);
        Assert.NotNull(projectBeforeApproval.Estimate);

        context.ResolveQuestion(approval.Id, new ApprovalDecision(true));
        await app.RunAsync(context);
        var project = context.Latest<Project>()!.Data;
        Assert.Equal("assistant", project.Stage);
        Assert.True(project.Approved);
        Assert.Empty(context.PendingQuestions());
        var reply = Assert.Single(context.List<ChatReply>());
        Assert.Contains("согласован", reply.Data.Text);
        Assert.Contains("₽", reply.Data.Text);
    }

    [Fact]
    public void Repair_Chat_Parses_Approval_Replies_Case_Insensitively()
    {
        var typeId = ArtifactTypes.IdOf(typeof(ApprovalDecision));
        Assert.True(Assert.IsType<ApprovalDecision>(RepairChat.PendingAnswer("Да", typeId)).Approved);
        Assert.False(Assert.IsType<ApprovalDecision>(RepairChat.PendingAnswer("нет", typeId)).Approved);
        Assert.Null(RepairChat.PendingAnswer("подумаю", typeId));
        Assert.Equal("2", Assert.IsType<DesignChoice>(
            RepairChat.PendingAnswer("2", ArtifactTypes.IdOf(typeof(DesignChoice)))).Answer);
    }

    [Fact]
    public async Task Repair_Web_Chat_Approval_And_Estimate_Csv()
    {
        var traces = new InMemoryTraceStore();
        await using var web = RepairServer.BuildWebApplication(
            url: "http://127.0.0.1:0",
            traceStore: traces);
        await web.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };
        Assert.Contains("repair-ai", await http.GetStringAsync("/"));

        using (var first = JsonDocument.Parse(await PostAsync(http,
                   $$"""{"message":"{{Repair.DemoText}}","session_id":"repair-web"}""")))
        {
            Assert.True(first.RootElement.GetProperty("waiting").GetBoolean());
            Assert.Contains("Выберите вариант дизайна",
                first.RootElement.GetProperty("pendingQuestion").GetString());
        }
        using (var second = JsonDocument.Parse(await PostAsync(http,
                   """{"message":"1","session_id":"repair-web"}""")))
        {
            Assert.True(second.RootElement.GetProperty("waiting").GetBoolean());
            Assert.Contains("Согласовать план?", second.RootElement.GetProperty("pendingQuestion").GetString());
        }
        using (var third = JsonDocument.Parse(await PostAsync(http,
                   """{"message":"да","session_id":"repair-web"}""")))
        {
            Assert.False(third.RootElement.GetProperty("waiting").GetBoolean());
            Assert.Contains("согласован", third.RootElement.GetProperty("reply").GetString());
            Assert.True(third.RootElement.GetProperty("data").GetProperty("approved").GetBoolean());
            Assert.Equal("assistant", third.RootElement.GetProperty("data").GetProperty("stage").GetString());
        }

        var csv = await http.GetAsync("/api/runs/repair-web/estimate.csv");
        Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
        Assert.StartsWith("text/csv", csv.Content.Headers.ContentType!.ToString());
        Assert.Equal("smeta.csv", csv.Content.Headers.ContentDisposition!.FileName?.Trim('"'));
        var csvText = await csv.Content.ReadAsStringAsync();
        Assert.Contains("План · Комната: ванная", csvText);
        Assert.Contains("Смета", csvText);
        Assert.Contains("Итого", csvText);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/api/runs/missing/estimate.csv")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/traces")).StatusCode);
        Assert.True(traces.List().Count >= 3);
    }

    private static async Task<string> PostAsync(HttpClient http, string path, string body)
    {
        var response = await http.PostAsync(path, Json(body));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private static Task<string> PostAsync(HttpClient http, string body) =>
        PostAsync(http, "/api/chat", body);
}
