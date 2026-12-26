using System.Net;
using System.Text;
using System.Text.Json;
using Reactifact;
using Reactifact.MedicLabExample;
using Medic = Reactifact.MedicLabExample.MedicLabExample;

namespace Reactifact.Tests;

public class MedicLabInteractiveTests
{
    private static StringContent Json(string json) =>
        new(json, Encoding.UTF8, "application/json");

    [Fact]
    public async Task Interactive_Flow_Steers_Deepens_And_Stops_With_Report()
    {
        var app = Medic.BuildApplication(interactive: true);
        var context = new Context();
        context.Create(new Question("Does vitamin D prevent colds?"));

        var first = await app.RunAsync(context);
        var pending = Assert.Single(context.PendingQuestions());
        Assert.Equal(ArtifactTypes.IdOf<SteerDecision>(), pending.Data.AnswerTypeId);
        Assert.Contains("Deepen one", pending.Data.Question);
        Assert.Null(first.Context.Latest<ResearchReport>());

        context.ResolveQuestion(pending.Id, new SteerDecision("1"));
        var second = await app.RunAsync(context);
        Assert.Null(second.Context.Latest<ResearchReport>());
        var secondPending = Assert.Single(context.PendingQuestions());
        Assert.Contains("Deepen one", secondPending.Data.Question);
        var deepened = context.List<Hypothesis>().Single(hyp => hyp.Id.EndsWith(":1", StringComparison.Ordinal));
        Assert.Equal(1, deepened.Data.Round);
        Assert.NotEqual("open", deepened.Data.Status);
        Assert.True(context.List<Evidence>().Count > 13);
        Assert.Equal(1, context.Latest<Question>()!.Data.Depth);

        context.ResolveQuestion(secondPending.Id, new SteerDecision("stop"));
        var third = await app.RunAsync(context);
        var report = third.Context.Latest<ResearchReport>()?.Data;
        Assert.NotNull(report);
        Assert.Equal(4, report!.Ranking.Count);
        Assert.Contains("Most supported:", report.Answer);
        Assert.Empty(context.PendingQuestions());
    }

    [Fact]
    public void MedicLab_Chat_Parses_Only_Valid_Steer_Replies()
    {
        var typeId = ArtifactTypes.IdOf(typeof(SteerDecision));
        Assert.Null(MedicLabChat.PendingAnswer("1", "other"));
        Assert.Null(MedicLabChat.PendingAnswer("maybe", typeId));
        Assert.Equal("H3", Assert.IsType<SteerDecision>(MedicLabChat.PendingAnswer("H3", typeId)).Answer);
        Assert.Equal("stop", Assert.IsType<SteerDecision>(MedicLabChat.PendingAnswer("stop", typeId)).Answer);
        Assert.Equal("хватит", Assert.IsType<SteerDecision>(MedicLabChat.PendingAnswer("хватит", typeId)).Answer);
    }

    [Fact]
    public async Task MedicLab_Web_Chat_Deepens_And_Reports_With_Traces()
    {
        var traces = new InMemoryTraceStore();
        await using var web = MedicLabServer.BuildWebApplication(
            url: "http://127.0.0.1:0",
            traceStore: traces);
        await web.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };
        Assert.Contains("medic-lab", await http.GetStringAsync("/"));
        Assert.Contains("\"ok\":true", await http.GetStringAsync("/api/health"));

        using (var first = JsonDocument.Parse(await webPostAsync(http, "/api/chat",
                   """{"message":"Does vitamin D prevent colds?","session_id":"medic-web"}""")))
        {
            Assert.True(first.RootElement.GetProperty("waiting").GetBoolean());
            Assert.Contains("Deepen one", first.RootElement.GetProperty("pendingQuestion").GetString());
        }
        using (var second = JsonDocument.Parse(await webPostAsync(http, "/api/chat",
                   """{"message":"2","session_id":"medic-web"}""")))
        {
            Assert.True(second.RootElement.GetProperty("waiting").GetBoolean());
            Assert.Contains("Deepen one", second.RootElement.GetProperty("pendingQuestion").GetString());
        }
        using (var third = JsonDocument.Parse(await webPostAsync(http, "/api/chat",
                   """{"message":"stop","session_id":"medic-web"}""")))
        {
            Assert.False(third.RootElement.GetProperty("waiting").GetBoolean());
            Assert.Contains("Most supported:", third.RootElement.GetProperty("reply").GetString());
            Assert.Equal(4, third.RootElement.GetProperty("data").GetProperty("report")
                .GetProperty("ranking").GetArrayLength());
        }
        using (var history = JsonDocument.Parse(await http.GetStringAsync("/api/runs/medic-web")))
        {
            Assert.Contains(history.RootElement.GetProperty("messages").EnumerateArray(),
                message => message.GetProperty("role").GetString() == "assistant");
        }
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/traces")).StatusCode);
        Assert.True(traces.List().Count >= 3);
        using (var traceList = JsonDocument.Parse(await http.GetStringAsync("/api/traces")))
        {
            Assert.Equal(JsonValueKind.Array, traceList.RootElement.ValueKind);
            Assert.True(traceList.RootElement.GetArrayLength() >= 3);
        }
    }

    private static async Task<string> webPostAsync(HttpClient http, string path, string body)
    {
        var response = await http.PostAsync(path, Json(body));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }
}
