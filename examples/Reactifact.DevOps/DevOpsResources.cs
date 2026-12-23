using Reactifact.AI;

namespace Reactifact.DevOps;

/// <summary>Per-user resource composition for the DevOps assistant.</summary>
public static class DevOpsResources
{
    /// <summary>Builds resources with guardrails, authz principal, namespaced memory and simulated clients.</summary>
    public static RuntimeResources Build(
        ILLMProvider? provider = null,
        string user = "admin1",
        string? memoryDir = null,
        GuardrailAction onViolation = GuardrailAction.Block,
        IK8sClient? k8s = null,
        IGitLabClient? gitlab = null,
        IAnsibleClient? ansible = null,
        IKeyValueStore? memoryBackend = null,
        Microsoft.Extensions.Logging.ILoggerFactory? loggerFactory = null)
    {
        IKeyValueStore backend;
        if (memoryBackend is not null)
        {
            backend = memoryBackend;
        }
        else
        {
            var root = memoryDir ?? Path.Combine(Directory.GetCurrentDirectory(), "memory");
            Directory.CreateDirectory(root);
            backend = new FileKeyValueStore(Path.Combine(root, "memory.json"));
        }
        var memory = new MemoryStore(backend, @namespace: $"user:{user}");
        var resources = new RuntimeResources
        {
            Guardrails = DevOpsGuardrails.Policy(onViolation),
            Principal = DevOpsPolicy.PrincipalFor(user),
            Authorizer = DevOpsPolicy.Policy,
            LoggerFactory = loggerFactory,
        };
        resources.Register(memory);
        if (provider is not null)
        {
            resources.Register(provider);
        }
        RegisterClients(resources, k8s, gitlab, ansible);
        return resources;
    }

    /// <summary>Registers the demo clients on resources (swappable for real ones).</summary>
    public static RuntimeResources RegisterClients(
        RuntimeResources resources,
        IK8sClient? k8s = null,
        IGitLabClient? gitlab = null,
        IAnsibleClient? ansible = null)
    {
        ArgumentNullException.ThrowIfNull(resources);
        resources.Register<IK8sClient>(k8s ?? new FakeK8sClient());
        resources.Register<IGitLabClient>(gitlab ?? new FakeGitLabClient());
        resources.Register<IAnsibleClient>(ansible ?? new FakeAnsibleClient());
        return resources;
    }
}
