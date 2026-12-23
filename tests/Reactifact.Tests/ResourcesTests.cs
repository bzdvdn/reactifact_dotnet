using Microsoft.Extensions.DependencyInjection;
using Reactifact;

namespace Reactifact.Tests;

public class ResourcesTests
{
    private sealed record Seed(string Text);
    private sealed record Answer(string Text);

    private interface IGreeter
    {
        string Greet(string name);
    }

    private sealed class HelloGreeter : IGreeter
    {
        public string Greet(string name) => "hello:" + name;
    }

    private sealed class ShoutGreeter : IGreeter
    {
        public string Greet(string name) => "HEY:" + name.ToUpperInvariant();
    }

    private sealed class Store(string name)
    {
        public string Name { get; } = name;
    }

    private sealed class SyncDisposableResource(string name, List<string> log, bool throwOnDispose = false) : IDisposable
    {
        public void Dispose()
        {
            log.Add("sync:" + name);
            if (throwOnDispose)
            {
                throw new InvalidOperationException("dispose failed: " + name);
            }
        }
    }

    private sealed class AsyncDisposableResource(string name, List<string> log) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            log.Add("async:" + name);
            return ValueTask.CompletedTask;
        }
    }

    private static Flow BuildGreetingFlow()
    {
        var flow = new Flow("greeting");
        var seed = flow.Input<Seed>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.Resources.Require<IGreeter>().Greet(ctx.Value<Seed>(seed).Text)),
            Inputs.Of(("seed", seed)));
        flow.Output(answer);
        return flow;
    }

    [Fact]
    public void TypedRegistry_Supports_Types_ResourceKeys_Extras_And_Require()
    {
        var resources = new RuntimeResources();
        var primary = new Store("primary");
        var replica = new Store("replica");
        var replicaKey = new ResourceKey<Store>("replica");

        Assert.Same(primary, resources.Register(primary));
        Assert.Same(replica, resources.Register(replicaKey, replica));
        Assert.Same(primary, resources.Get<Store>());
        Assert.Same(primary, resources.Require<Store>());
        Assert.Same(replica, resources.Require(replicaKey));
        Assert.Same(replica, resources.TryGet(replicaKey));
        Assert.Null(resources.Get(new ResourceKey<Store>("missing")));
        Assert.True(resources.Has<Store>());
        Assert.True(resources.Has(replicaKey));
        Assert.False(resources.Has(new ResourceKey<Store>("missing")));
        Assert.Contains(typeof(Store), resources.Registered);
        Assert.Contains(resources.Registered, key => Equals(key, replicaKey));
        Assert.Equal([typeof(Store)], resources.RegisteredTypes);
        Assert.Equal(2, resources.Values().Count);

        resources.Set("tenant", "acme");
        Assert.Equal("acme", resources.Get("tenant"));
        Assert.Null(resources.Get("missing-extra"));

        var missing = Assert.Throws<MissingResourceException>(() => resources.Require<IGreeter>());
        Assert.Equal(typeof(IGreeter), missing.ServiceType);
        Assert.Contains("required service 'IGreeter'", missing.Message);
        var missingKey = Assert.Throws<MissingResourceException>(() => resources.Require(new ResourceKey<Store>("nope")));
        Assert.Contains("ResourceKey<Store>(nope)", missingKey.Message);
    }

    [Fact]
    public void Resolution_Prefers_Typed_Registrations_And_Overrides_Before_Fallback_Services()
    {
        using var provider = new ServiceCollection()
            .AddSingleton<IGreeter, HelloGreeter>()
            .BuildServiceProvider();
        var resources = new RuntimeResources(provider);

        Assert.Equal("hello:bob", resources.Require<IGreeter>().Greet("bob"));
        Assert.Same(resources, resources.Require<RuntimeResources>());
        Assert.Same(resources, resources.Require<IServiceProvider>());

        var overridden = resources.WithOverride<IGreeter>(new ShoutGreeter());
        Assert.Equal("HEY:BOB", overridden.Require<IGreeter>().Greet("bob"));
        Assert.Equal("hello:bob", resources.Require<IGreeter>().Greet("bob"));

        var typed = new RuntimeResources(provider);
        typed.Register<IGreeter>(new ShoutGreeter());
        Assert.Equal("HEY:BOB", typed.Require<IGreeter>().Greet("bob"));
        Assert.True(typed.Has<IGreeter>());

        var withoutProvider = resources.WithServices(null);
        Assert.False(withoutProvider.Has<IGreeter>());
        Assert.Null(withoutProvider.Get<IGreeter>());
        Assert.Equal("hello:bob", resources.Require<IGreeter>().Greet("bob"));
    }

    [Fact]
    public async Task Application_Uses_RunConfig_Resources_And_Override_For_Node_Collaborators()
    {
        var resources = new RuntimeResources();
        resources.Register<IGreeter>(new HelloGreeter());
        var app = BuildGreetingFlow().BuildApplication(new RunConfig { Resources = resources });

        Assert.Equal("hello:go", (await app.RunAsync(new Seed("go"))).Require<Answer>().Data.Text);

        var overridden = app.Override<IGreeter>(new ShoutGreeter());
        Assert.Equal("HEY:GO", (await overridden.RunAsync(new Seed("go"))).Require<Answer>().Data.Text);
        Assert.Equal("hello:go", (await app.RunAsync(new Seed("go"))).Require<Answer>().Data.Text);

        using var provider = new ServiceCollection()
            .AddSingleton<IGreeter>(new ShoutGreeter())
            .BuildServiceProvider();
        var viaServices = app.WithResources(new RuntimeResources(provider));
        Assert.Equal("HEY:GO", (await viaServices.RunAsync(new Seed("go"))).Require<Answer>().Data.Text);
    }

    [Fact]
    public async Task ScenarioLab_Stub_And_Fault_Override_RuntimeResources()
    {
        var resources = new RuntimeResources();
        resources.Register<IGreeter>(new HelloGreeter());
        var app = BuildGreetingFlow().BuildApplication(new RunConfig { Resources = resources });
        var lab = new ScenarioLab(app);

        var stub = await lab.Scenario("stub wins")
            .Seed(new Seed("go"))
            .Stub<IGreeter>(new ShoutGreeter())
            .RunAsync();
        Assert.Equal("HEY:GO", stub.Context.Latest<Answer>()!.Data.Text);

        var fault = await lab.Scenario("fault")
            .Seed(new Seed("go"))
            .Fault<IGreeter>(new InvalidOperationException("down"))
            .ExpectException<InvalidOperationException>(exception => exception.Message == "down")
            .RunAsync();
        var error = Assert.IsType<NodeExecutionException>(fault.Error);
        Assert.IsType<InvalidOperationException>(error.InnerException);
    }

    [Fact]
    public async Task IdFactory_Controls_Auto_Generated_Ids_For_Context_And_Application_Seeds()
    {
        var resources = new RuntimeResources(idFactory: RuntimeResources.CounterIdFactory("test"));
        var context = new Context(resources);
        var first = context.Create(new Seed("one"));
        var second = context.Create(new Seed("two"));

        Assert.Equal("test:seed:1", first.Id);
        Assert.Equal("test:seed:2", second.Id);
        Assert.Equal(resources, context.Resources);

        var appResources = new RuntimeResources(idFactory: RuntimeResources.CounterIdFactory("run"));
        appResources.Register<IGreeter>(new HelloGreeter());
        var app = BuildGreetingFlow().BuildApplication(new RunConfig { Resources = appResources });
        var result = await app.RunAsync(new Seed("go"));
        Assert.Equal("run:seed:1", Assert.Single(result.Context.List<Seed>()).Id);
        Assert.Equal("hello:go", result.Require<Answer>().Data.Text);
    }

    private interface INameService
    {
        string Value { get; }
    }

    private sealed class NameService(string value) : INameService
    {
        public string Value { get; } = value;
    }

    private sealed class TrackedAsyncDisposable(List<string> log, string name) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            log.Add("closed:" + name);
            return ValueTask.CompletedTask;
        }
    }

    private static Flow BuildNameFlow()
    {
        var flow = new Flow("names");
        var seed = flow.Input<Seed>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.Resources.Require<INameService>().Value + ":" + ctx.Value<Seed>(seed).Text),
            Inputs.Of(("seed", seed)));
        flow.Output(answer);
        return flow;
    }

    [Fact]
    public async Task ResourcesFactory_Creates_Fresh_Resources_Per_Run_With_Context_And_Disposes_Them()
    {
        var closed = new List<string>();
        var seenContexts = new List<ResourceContext>();
        var services = new List<INameService>();
        var factory = new Func<ResourceContext, RuntimeResources>(resourceContext =>
        {
            seenContexts.Add(resourceContext);
            var resources = new RuntimeResources();
            var service = resources.Register<INameService>(new NameService(
                resourceContext.SessionId + ":" +
                (resourceContext.Request.TryGetValue("user", out var user) ? user : "anonymous")));
            services.Add(service);
            resources.Register(new TrackedAsyncDisposable(closed, resourceContext.SessionId), owned: true);
            return resources;
        });
        var app = BuildNameFlow()
            .BuildApplication(new RunConfig { ResourcesFactory = factory })
            .WithResourceContext(new ResourceContext
            {
                SessionId = "s1",
                Request = new Dictionary<string, object?> { ["user"] = "alice" },
                Tick = 3,
            });

        var first = await app.RunAsync(new Seed("one"));
        var second = await app.RunAsync(new Seed("two"));

        Assert.Equal("s1:alice:one", first.Require<Answer>().Data.Text);
        Assert.Equal("s1:alice:two", second.Require<Answer>().Data.Text);
        Assert.Equal(2, seenContexts.Count);
        Assert.All(seenContexts, context =>
        {
            Assert.Equal("s1", context.SessionId);
            Assert.Equal("alice", context.Request["user"]);
            Assert.Equal(3, context.Tick);
        });
        Assert.Equal(2, services.Count);
        Assert.NotSame(services[0], services[1]);
        Assert.Equal(["closed:s1", "closed:s1"], closed.ToArray());
    }

    [Fact]
    public async Task ResourcesFactory_Resources_Are_Overridden_And_Disposed_On_Failure()
    {
        var closed = new List<string>();
        var factory = new Func<ResourceContext, RuntimeResources>(_ =>
        {
            var resources = new RuntimeResources();
            resources.Register<INameService>(new NameService("factory"));
            resources.Register(new TrackedAsyncDisposable(closed, "run"), owned: true);
            return resources;
        });
        var app = BuildNameFlow().BuildApplication(new RunConfig { ResourcesFactory = factory });
        var overridden = app.Override<INameService>(new NameService("override"));

        var result = await overridden.RunAsync(new Seed("x"));
        Assert.Equal("override:x", result.Require<Answer>().Data.Text);
        Assert.Equal(["closed:run"], closed.ToArray());

        closed.Clear();
        var failingFlow = new Flow("failing-factory");
        var prompt = failingFlow.Input<Seed>();
        var failing = failingFlow.Node<Answer>(
            "boom",
            (Func<NodeContext, NodeOutput<Answer>>)(ctx =>
                throw new InvalidOperationException("boom")),
            Inputs.Of(("seed", prompt)));
        failingFlow.Output(failing);
        var failingApp = failingFlow.BuildApplication(new RunConfig { ResourcesFactory = factory });

        await Assert.ThrowsAsync<NodeExecutionException>(() => failingApp.RunAsync(new Seed("x")));
        Assert.Equal(["closed:run"], closed.ToArray());
    }

    [Fact]
    public async Task Owned_Resources_Dispose_Lifo_And_Aggregate_Closer_Errors()
    {
        var log = new List<string>();
        var resources = new RuntimeResources();
        resources.Register(new SyncDisposableResource("first", log), owned: true);
        resources.Register(new AsyncDisposableResource("second", log), owned: true);
        resources.Register(new SyncDisposableResource("third", log, throwOnDispose: true), owned: true);
        resources.Register(new SyncDisposableResource("borrowed", log), owned: false);

        var exception = await Assert.ThrowsAsync<AggregateException>(async () => await resources.DisposeAsync());

        var inner = Assert.Single(exception.InnerExceptions);
        Assert.Contains("dispose failed: third", inner.Message);
        Assert.Equal(["sync:third", "async:second", "sync:first"], log.ToArray());

        await resources.DisposeAsync();
        Assert.Equal(3, log.Count);
    }

    [Fact]
    public async Task ResourceScope_Disposes_Resources_On_Exit()
    {
        var log = new List<string>();
        await using (var scope = RuntimeResources.OpenScope(() =>
        {
            var scoped = new RuntimeResources();
            scoped.Register(new SyncDisposableResource("scoped", log), owned: true);
            return scoped;
        }))
        {
            Assert.NotNull(scope.Resources.Get<SyncDisposableResource>());
            Assert.Empty(log);
        }
        Assert.Equal(["sync:scoped"], log.ToArray());

        var asyncScope = await RuntimeResources.OpenScopeAsync(async () =>
        {
            await Task.Yield();
            var resources = new RuntimeResources();
            resources.Register(new AsyncDisposableResource("async-scoped", log), owned: true);
            return resources;
        });
        await asyncScope.DisposeAsync();
        Assert.Equal(["sync:scoped", "async:async-scoped"], log.ToArray());
    }
}
