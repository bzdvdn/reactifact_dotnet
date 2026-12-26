using Reactifact.Knowledge;

namespace Reactifact.KnowledgeExample;

/// <summary>Builds per-turn resources for the knowledge assistant.</summary>
public static class KnowledgeResources
{
    /// <summary>Creates resources with knowledge + CSV sources, optional LLM and loaded skills.</summary>
    public static RuntimeResources Build(Reactifact.AI.ILLMProvider? provider, KnowledgeBackend? backend = null)
    {
        backend ??= KnowledgeBackend.Build();
        var resources = new RuntimeResources();
        if (provider is not null)
        {
            resources.Register<Reactifact.AI.ILLMProvider>(provider);
        }
        resources.RegisterSource(backend.Source);
        resources.RegisterSource(new CsvSource(Path.Combine(backend.DocsDir, "costs"), sourceId: "costs"));
        resources.Set("knowledge_backend", backend);
        resources.Set("skills", SkillLibrary.Load(backend.SkillsDir));
        return resources;
    }
}
