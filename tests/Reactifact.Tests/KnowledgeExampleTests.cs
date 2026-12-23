using Reactifact;
using Reactifact.Knowledge;
using Reactifact.KnowledgeExample;

namespace Reactifact.Tests;

public class KnowledgeExampleTests
{
    private static KnowledgeBackend TempBackend(string directory) =>
        KnowledgeBackend.Build(
            docs: Path.Combine(directory, "docs"),
            dataDir: Path.Combine(directory, "data"),
            skills: Path.Combine(directory, "skills"));

    private static string CopyExampleCorpus()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-kex-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        CopyDirectory(KnowledgeBackend.DefaultDocsDir(), Path.Combine(directory, "docs"));
        CopyDirectory(KnowledgeBackend.DefaultSkillsDir(), Path.Combine(directory, "skills"));
        return directory;
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            var target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    [Fact]
    public async Task Flagship_Question_Computes_Gpu_Total_And_Answers_With_Sources()
    {
        var directory = CopyExampleCorpus();
        try
        {
            var backend = TempBackend(directory);
            await backend.EnsureReadyAsync();
            var app = KnowledgeAssistant.BuildApplication(provider: null, backend);
            var result = await app.RunAsync(new UserQuery("how much does gpu cost in total?", "demo"));

            var calculation = Assert.Single(result.Context.List<Calculation>());
            Assert.Equal(3580, calculation.Data.Value, 3);
            Assert.Equal("gpu cost usd", calculation.Data.Column);
            Assert.Equal(4, calculation.Data.Rows);
            var answer = Assert.Single(result.Context.List<Answer>());
            Assert.Contains("3580", answer.Data.Text);
            Assert.Contains("costs:gpu_usage.csv", answer.Data.Sources);
            Assert.NotEmpty(result.Context.List<Evidence>());
            Assert.NotEmpty(result.Context.List<Claim>());
            Assert.Equal("answered", Assert.Single(result.Context.List<ResearchTurn>()).Data.Status);
            Assert.Equal(answer.Data.Text, KnowledgeAssistant.TerminalReply(result));
            var state = Assert.IsType<Dictionary<string, object?>>(KnowledgeAssistant.State(result));
            Assert.Contains("3580", state["reply"]!.ToString());
            var calculations = Assert.IsType<Dictionary<string, object?>[]>(state["calculations"]);
            Assert.Single(calculations);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Greeting_And_Direct_Questions_Do_Not_Research()
    {
        var directory = CopyExampleCorpus();
        try
        {
            var backend = TempBackend(directory);
            var app = KnowledgeAssistant.BuildApplication(provider: null, backend);
            var greeting = await app.RunAsync(new UserQuery("hello there", "s1"));
            var reply = Assert.Single(greeting.Context.List<ChatReply>());
            Assert.Equal("greeting", reply.Data.Kind);
            Assert.Equal(KnowledgeCommon.GreetingText, reply.Data.Text);
            Assert.Empty(greeting.Context.List<ResearchTurn>());
            Assert.Equal(reply.Data.Text, KnowledgeAssistant.TerminalReply(greeting));

            var direct = await app.RunAsync(new UserQuery("Nice weather today", "s1"));
            var directReply = Assert.Single(direct.Context.List<ChatReply>());
            Assert.Equal("direct", directReply.Data.Kind);
            Assert.Equal("This question doesn't require consulting the documentation.", directReply.Data.Text);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Offline_Retrieval_Eval_Passes_Recall_Threshold()
    {
        var output = new StringWriter();
        var ok = await KnowledgeEvalDemo.RunAsync(output);
        Assert.True(ok);
        var text = output.ToString();
        Assert.Contains("dense:", text);
        Assert.Contains("hybrid:", text);
        Assert.Contains("recall=1.000", text);
    }
}
