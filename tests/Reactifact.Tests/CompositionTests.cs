using Reactifact;

namespace Reactifact.Tests;

public class CompositionTests
{
    private sealed record Signal(string Source, string Text);
    private sealed record Answer(string Text);
    private sealed record Order(string OrderId, string Sku);
    private sealed record Payment(string OrderId, decimal Amount);
    private sealed record Receipt(string Text);
    private sealed record Question(string QueryId, string Text);
    private sealed record Memory(string QueryId, string Text);
    private sealed record MemoryAnswer(string Text);

    [Fact]
    public async Task AnyOf_Wakes_On_Any_Alternative_Port_And_Resolves_The_Triggering_Artifact()
    {
        var flow = new Flow("anyof");
        var primary = flow.Input<Signal>("primary");
        var fallback = flow.Input<Signal>("fallback");
        var either = flow.AnyOf(primary, fallback);
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.Value<Signal>("signal").Source + ":" + ctx.Value<Signal>("signal").Text),
            Inputs.Of(("signal", either)));
        flow.Output(answer);
        var app = flow.BuildApplication();
        var context = new Context();
        context.Create(new Signal("primary", "p1"), "primary:1");

        var first = await app.RunAsync(context);
        Assert.Equal("primary:p1", first.Require<Answer>().Data.Text);
        var wiringBinding = flow.Wiring().Nodes.Single(node => node.Name == "answer").Inputs.Single();
        Assert.Equal(2, wiringBinding.AnyOfTypes.Count);
        Assert.Contains(ArtifactTypes.IdOf(typeof(Signal)), wiringBinding.AnyOfTypes);

        context.Create(new Signal("fallback", "f1"), "fallback:1");
        var second = await app.RunAsync(context);

        Assert.Equal("fallback:f1", second.Require<Answer>().Data.Text);
        Assert.Equal(2, second.Context.List<Answer>().Count);
    }

    [Fact]
    public async Task AnyOf_Of_Different_Types_Exposes_GetAny()
    {
        var flow = new Flow("anyof-mixed");
        var questions = flow.Input<Question>();
        var signals = flow.Input<Signal>();
        var either = flow.AnyOf(questions, signals);
        var answer = flow.Node<Answer>(
            "answer",
            ctx => ctx.GetAny("input") switch
            {
                Artifact<Signal> signal => new Answer("signal:" + signal.Data.Text),
                Artifact<Question> question => new Answer("question:" + question.Data.Text),
                _ => new Answer("none"),
            },
            Inputs.Of(("input", either)));
        flow.Output(answer);
        var app = flow.BuildApplication();

        var first = await app.RunAsync(new Signal("s", "s0"));
        Assert.Equal("signal:s0", first.Require<Answer>().Data.Text);

        var second = await app.RunAsync(new Question("q1", "why?"));
        Assert.Equal("question:why?", second.Require<Answer>().Data.Text);
    }

    [Fact]
    public async Task Join_Wakes_Only_When_All_Members_With_The_Same_Key_Exist()
    {
        var flow = new Flow("join");
        var orders = flow.Input<Order>();
        var payments = flow.Input<Payment>();
        var (orderPort, paymentPort) = flow.Join(
            orders,
            payments,
            order => order.OrderId,
            payment => payment.OrderId);
        var receipt = flow.Node<Receipt>(
            "receipt",
            ctx => new Receipt(
                ctx.Value<Order>("order").OrderId + ":" +
                ctx.Value<Payment>("payment").Amount.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            Inputs.Of(("order", orderPort), ("payment", paymentPort)));
        flow.Output(receipt);
        var wiring = flow.Wiring();
        var nodeWiring = wiring.Nodes.Single(node => node.Name == "receipt");
        Assert.All(nodeWiring.Inputs, binding => Assert.Equal(0, binding.JoinGroup));
        var app = flow.BuildApplication();

        var context = new Context();
        context.Create(new Order("o1", "sku"), "order:o1");
        var first = await app.RunAsync(context);
        Assert.Null(first.Latest<Receipt>());
        Assert.Equal(0, first.Runs);

        context.Create(new Payment("o1", 100m), "payment:o1");
        var second = await app.RunAsync(context);
        Assert.Equal(1, second.Runs);
        Assert.Equal("o1:100", second.Require<Receipt>().Data.Text);

        // A second order without its payment must not wake the joined node.
        context.Create(new Order("o2", "sku2"), "order:o2");
        var third = await app.RunAsync(context);
        Assert.Equal(0, third.Runs);

        context.Create(new Payment("o2", 50m), "payment:o2");
        var fourth = await app.RunAsync(context);
        Assert.Equal("o2:50", fourth.Context.List<Receipt>()[^1].Data.Text);
    }

    [Fact]
    public async Task Join_Collapses_A_Complete_Group_To_One_Wake_Per_Generation()
    {
        var flow = new Flow("join-debounce");
        var orders = flow.Input<Order>();
        var payments = flow.Input<Payment>();
        var (orderPort, paymentPort) = flow.Join(
            orders,
            payments,
            order => order.OrderId,
            payment => payment.OrderId);
        var receipt = flow.Node<Receipt>(
            "receipt",
            ctx => new Receipt(ctx.Value<Order>("order").Sku + ":" + ctx.Value<Payment>("payment").Amount),
            Inputs.Of(("order", orderPort), ("payment", paymentPort)));
        flow.Output(receipt);
        var app = flow.BuildApplication();
        var context = new Context();
        context.Create(new Order("o9", "sku9"), "order:o9");
        context.Create(new Payment("o9", 7m), "payment:o9");

        var result = await app.RunAsync(context);

        Assert.Equal(1, result.Runs);
        Assert.Equal("sku9:7", result.Require<Receipt>().Data.Text);
    }

    [Fact]
    public void Join_Validation_Requires_All_Group_Ports_To_Be_Bound()
    {
        var flow = new Flow("join-incomplete");
        var orders = flow.Input<Order>();
        var payments = flow.Input<Payment>();
        var (orderPort, _) = flow.Join(
            orders,
            payments,
            order => order.OrderId,
            payment => payment.OrderId);
        var receipt = flow.Node<Receipt>(
            "receipt",
            ctx => new Receipt(ctx.Value<Order>("order").OrderId),
            Inputs.Of(("order", orderPort)));
        flow.Output(receipt);

        var errors = flow.Validate();

        Assert.Contains(errors, error => error.Contains("join group") && error.Contains("must bind all member ports"));
        Assert.Throws<FlowValidationException>(() => flow.Compile());
    }

    [Fact]
    public async Task Scope_Filters_Inputs_By_Trigger_Field_And_Unscoped_Reads_All()
    {
        var flow = new Flow("scoped");
        var questions = flow.Input<Question>();
        var memories = flow.Input<Memory>();
        var answer = flow.Node<MemoryAnswer>(
            "answer",
            ctx => new MemoryAnswer(
                ctx.Value<Question>("question").QueryId + ":" + ctx.Value<Memory>("memory").Text),
            Inputs.Of(("question", questions), ("memory", memories.Readonly())),
            scope: "QueryId");
        var all = flow.Node<MemoryAnswer>(
            "all",
            ctx => new MemoryAnswer(string.Join(",",
                ctx.GetAll<Memory>("memories").Select(memory => memory.Data.Text))),
            Inputs.Of(
                ("question", questions),
                ("memories", memories.Many().Readonly().Unscoped())),
            scope: "QueryId");
        flow.Output(answer);
        flow.Output(all);
        var wiring = flow.Wiring();
        Assert.Equal("QueryId", wiring.Nodes.Single(node => node.Name == "answer").Scope);
        Assert.True(wiring.Nodes.Single(node => node.Name == "all").Inputs
            .Single(binding => binding.Name == "memories").Unscoped);
        var app = flow.BuildApplication();

        var context = new Context();
        context.Create(new Memory("q1", "m1a"), "m1a");
        context.Create(new Memory("q1", "m1b"), "m1b");
        context.Create(new Memory("q2", "m2"), "m2");
        context.Create(new Question("q1", "first"), "question:q1");

        var first = await app.RunAsync(context);

        var answers = first.Context.List<MemoryAnswer>().Select(item => item.Data.Text).ToArray();
        Assert.Contains("q1:m1b", answers);
        Assert.Contains("m1a,m1b,m2", answers);

        context.Create(new Memory("q2", "m2b"), "m2b");
        context.Create(new Question("q2", "second"), "question:q2");
        var second = await app.RunAsync(context);

        answers = second.Context.List<MemoryAnswer>().Select(item => item.Data.Text).ToArray();
        Assert.Contains("q2:m2b", answers);
        Assert.Contains("m1a,m1b,m2,m2b", answers);
    }

    [Fact]
    public async Task Scope_With_Missing_Trigger_Field_Fails_With_Clear_Error()
    {
        var flow = new Flow("bad-scope");
        var questions = flow.Input<Question>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.Value<Question>("question").Text),
            Inputs.Of(("question", questions)),
            scope: "MissingField");
        flow.Output(answer);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            flow.BuildApplication().RunAsync(new Question("q1", "why?")));

        Assert.Contains("scope field 'MissingField'", exception.Message);
    }

    [Fact]
    public void Branch_Is_Isolated_And_Merge_Combines_Artifacts_And_Relations()
    {
        var root = new Context();
        root.Create(new Order("o1", "sku"), "order:1");
        var branchA = root.Branch();
        var branchB = root.Branch();

        Patch PatchA()
        {
            var patch = new Patch { Author = "a" };
            patch.Create(new Payment("o1", 10m), "payment:1");
            patch.Link("payment:1", Relations.DerivedFrom, "order:1");
            return patch;
        }

        Patch PatchB()
        {
            var patch = new Patch { Author = "b" };
            patch.Create(new Answer("b"), "answer:1");
            patch.Link("answer:1", Relations.SupportedBy, "order:1");
            return patch;
        }

        branchA.ApplyPatch(PatchA());
        branchB.ApplyPatch(PatchB());

        var merged = branchA.Merge(branchB);

        Assert.NotNull(merged.Get("payment:1"));
        Assert.NotNull(merged.Get("answer:1"));
        Assert.Equal(2, merged.Relations().Count);
        Assert.Null(branchA.Get("answer:1"));
        Assert.Null(branchB.Get("payment:1"));
        Assert.Equal("merge", merged.Commits[^1].Author);
        Assert.Equal(2, merged.Version);

        // Deterministic: merging equivalent branches produces the same state hash.
        var branchA2 = root.Branch();
        var branchB2 = root.Branch();
        branchA2.ApplyPatch(PatchA());
        branchB2.ApplyPatch(PatchB());
        var merged2 = branchA2.Merge(branchB2);
        Assert.Equal(ContextHashing.ContextHash(merged), ContextHashing.ContextHash(merged2));
    }

    [Fact]
    public void Merge_Resolves_Conflicts_By_Policy_Without_Mutating_Inputs()
    {
        var root = new Context();
        root.Create(new Order("o1", "sku"), "order:1");
        var branchA = root.Branch();
        var branchB = root.Branch();
        branchA.ApplyPatch(new Patch().Update("order:1", new Order("o1", "sku-a")));
        branchB.ApplyPatch(new Patch().Update("order:1", new Order("o1", "sku-b")));

        var exception = Assert.Throws<MergeConflictException>(() => branchA.Merge(branchB));
        var conflict = Assert.Single(exception.Conflicts);
        Assert.Equal("order:1", conflict.ArtifactId);
        Assert.NotEqual(conflict.CurrentHash, conflict.OtherHash);

        var preferCurrent = branchA.Merge(branchB, MergePolicy.PreferCurrent);
        Assert.Equal("sku-a", preferCurrent.Require<Order>("order:1").Data.Sku);

        var preferOther = branchA.Merge(branchB, MergePolicy.PreferOther);
        Assert.Equal("sku-b", preferOther.Require<Order>("order:1").Data.Sku);
        Assert.Equal(3, preferOther.Require<Order>("order:1").Version);

        Assert.Equal("sku-a", branchA.Require<Order>("order:1").Data.Sku);
        Assert.Equal("sku-b", branchB.Require<Order>("order:1").Data.Sku);

        var identical = branchA.Merge(branchA.Branch());
        Assert.Equal(ContextHashing.ContextHash(branchA), ContextHashing.ContextHash(identical));
        Assert.Equal(branchA.Version, identical.Version);
    }
}
