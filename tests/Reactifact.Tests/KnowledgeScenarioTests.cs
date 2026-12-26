using Reactifact;
using Reactifact.KnowledgeExample;

namespace Reactifact.Tests;

public class KnowledgeScenarioTests
{
    [Fact]
    public async Task Knowledge_Scenarios_Gpu_Greeting_And_Memory_Pass()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-kscenario-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var backend = KnowledgeBackend.Build(
                docs: KnowledgeBackend.DefaultDocsDir(),
                dataDir: Path.Combine(directory, "data"),
                skills: KnowledgeBackend.DefaultSkillsDir());
            await backend.EnsureReadyAsync();

            var gpu = KnowledgeScenarios.GpuCost(backend);
            Assert.Equal(RunOutcome.Completed, gpu.Outcome);
            Assert.Equal(0, gpu.Errors);

            var greeting = KnowledgeScenarios.Greeting(backend);
            Assert.Equal(RunOutcome.Completed, greeting.Outcome);
            Assert.Equal(0, greeting.Errors);

            var memory = await KnowledgeScenarios.MemoryAsync(backend);
            Assert.Contains(KnowledgeScenarios.GpuCostQuestion, memory);
            Assert.Contains("3580", memory);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
