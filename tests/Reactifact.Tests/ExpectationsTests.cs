using Reactifact;

namespace Reactifact.Tests;

public class ExpectationsTests
{
    private sealed record Request(double Amount);
    private sealed record Payment(double Amount);
    private sealed record Inner(double Score, string[] Tags);
    private sealed record Doc(Inner Inner, string Text);

    private static Flow PaymentFlow(Expectation expectation, ExpectationAction action)
    {
        var flow = new Flow("payments");
        var request = flow.Input<Request>();
        var pay = flow.Node<Payment>(
            "pay",
            ctx => new Payment(ctx.Value<Request>(request).Amount),
            Inputs.Of(("req", request)),
            expectations: [expectation],
            onExpectationViolation: action);
        flow.Output(pay);
        return flow;
    }

    [Fact]
    public void Manifest_Is_Deterministic_And_Rejects_Duplicates()
    {
        var expectation = new Expectation
        {
            Id = "positive-amount",
            ArtifactType = nameof(Payment),
            Field = "amount",
            Op = ExpectationOp.Gt,
            Value = 0,
            Description = "refunds are positive",
        };
        var manifest = Expectations.BuildManifest([expectation]);
        Assert.Equal(manifest.ManifestSha256, Expectations.BuildManifest([expectation]).ManifestSha256);
        var changed = expectation with { Value = 100 };
        Assert.NotEqual(manifest.ManifestSha256, Expectations.BuildManifest([changed]).ManifestSha256);

        var duplicate = Assert.Throws<ArgumentException>(() =>
            Expectations.BuildManifest([expectation, expectation]));
        Assert.Contains("duplicate expectation", duplicate.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Ops_And_Dotted_Paths_Evaluate_Over_Json_Payloads()
    {
        var context = new Context();
        var artifact = context.Create(new Doc(new Inner(0.8, ["ok", "audited"]), "refund policy"), "doc:1");

        bool? Check(Func<Expectation, Expectation> configure)
        {
            var expectation = configure(new Expectation { Id = "e", Op = ExpectationOp.Exists });
            var result = Expectations.Evaluate(expectation, artifact);
            Assert.NotNull(result);
            return result!.Passed;
        }

        Assert.True(Check(e => e with { Field = "inner.score", Op = ExpectationOp.Ge, Value = 0.5 }));
        Assert.False(Check(e => e with { Field = "inner.score", Op = ExpectationOp.Lt, Value = 0.5 }));
        Assert.True(Check(e => e with
        {
            Field = "inner.tags",
            Op = ExpectationOp.Contains,
            Value = "ok",
        }));
        Assert.True(Check(e => e with
        {
            Field = "text",
            Op = ExpectationOp.Matches,
            Value = @"refund\s+policy",
        }));
        Assert.False(Check(e => e with
        {
            Field = "text",
            Op = ExpectationOp.In,
            Value = new[] { "other" },
        }));
        Assert.True(Check(e => e with { Field = "inner", Op = ExpectationOp.Exists }));
        Assert.True(Check(e => e with { Field = "missing", Op = ExpectationOp.NotExists }));
        Assert.False(Check(e => e with { Field = "missing", Op = ExpectationOp.Exists }));
        Assert.False(Check(e => e with { Field = "missing", Op = ExpectationOp.Eq, Value = 1 }));

        var other = new Expectation
        {
            Id = "other-type",
            ArtifactType = "Other",
            Field = "amount",
            Op = ExpectationOp.Gt,
            Value = 0,
        };
        Assert.Null(Expectations.Evaluate(other, artifact));
    }

    [Fact]
    public async Task Block_Expectation_Fails_Before_Commit()
    {
        var expectation = new Expectation
        {
            Id = "positive-amount",
            ArtifactType = nameof(Payment),
            Field = "amount",
            Op = ExpectationOp.Gt,
            Value = 0,
        };
        var flow = PaymentFlow(expectation, ExpectationAction.Block);
        var app = flow.BuildApplication(new RunConfig { Traces = true });
        var context = new Context();
        context.Create(new Request(-5), "req:1");

        var error = await Assert.ThrowsAsync<ExpectationViolation>(() => app.RunAsync(context));

        Assert.Equal("positive-amount", error.ExpectationId);
        Assert.False(error.Result.Passed);
        Assert.Equal(nameof(Payment), error.Result.ArtifactType);
        Assert.Equal("0", error.Result.Expected);
        Assert.Equal("-5", error.Result.Actual);
        Assert.False(string.IsNullOrEmpty(error.Result.ManifestSha256));
        Assert.Equal("positive-amount", error.ToDictionary()["result"] is ExpectationResult result
            ? result.ExpectationId
            : null);
        Assert.Empty(context.List<Payment>());
        Assert.NotNull(context.Latest<ExpectationManifest>());
    }

    [Fact]
    public async Task Flag_Expectation_Records_Result_Decision_And_Audit_Receipt()
    {
        var expectation = new Expectation
        {
            Id = "positive-amount",
            ArtifactType = nameof(Payment),
            Field = "amount",
            Op = ExpectationOp.Gt,
            Value = 0,
            Description = "refunds are positive",
        };
        var flow = PaymentFlow(expectation, ExpectationAction.Flag);
        var app = flow.BuildApplication(new RunConfig { Traces = true });

        var run = await app.RunAsync(new Request(-5));

        var payment = run.Require<Payment>();
        Assert.Equal(-5, payment.Data.Amount);
        var recorded = Assert.Single(run.Context.List<ExpectationResult>());
        Assert.Equal("positive-amount", recorded.Data.ExpectationId);
        Assert.Equal(run.Context.Latest<Payment>()!.Id, recorded.Data.ArtifactId);
        Assert.False(recorded.Data.Passed);
        Assert.NotEmpty(recorded.Data.Message);
        Assert.Equal(flow.ExpectationManifest().ManifestSha256, recorded.Data.ManifestSha256);
        Assert.Contains(run.Trace!.Decisions, decision =>
            decision.Kind == "expectation_failed" &&
            decision.Agent == "pay" &&
            decision.Detail["expectation_id"] as string == "positive-amount");

        var report = Audit.BuildReport(run.Context, run.Context.Latest<Payment>()!);
        Assert.Single(report.ExpectationManifests);
        Assert.Equal(flow.ExpectationManifest().ManifestSha256, report.ExpectationManifests[0].ManifestSha256);
        Assert.Single(report.ExpectationResults);
        Assert.Equal("positive-amount", report.ExpectationResults[0].ExpectationId);
        var markdown = Audit.ReportToMarkdown(report);
        Assert.Contains("## Expectations", markdown);
        Assert.Contains("positive-amount", markdown);
        Assert.Contains("### Expectation results", markdown);
    }

    [Fact]
    public async Task Passing_Expectation_Creates_No_Result_Artifact()
    {
        var expectation = new Expectation
        {
            Id = "positive-amount",
            ArtifactType = nameof(Payment),
            Field = "amount",
            Op = ExpectationOp.Ge,
            Value = 0,
        };
        var flow = PaymentFlow(expectation, ExpectationAction.Flag);
        var result = await flow.BuildApplication().RunAsync(new Request(10));

        Assert.Equal(10, result.Require<Payment>().Data.Amount);
        Assert.Empty(result.Context.List<ExpectationResult>());
        Assert.NotNull(result.Context.Latest<ExpectationManifest>());
    }

    [Fact]
    public async Task Chat_Seeds_Expectation_Manifest_Into_Session_Context()
    {
        var expectation = new Expectation
        {
            Id = "positive-amount",
            ArtifactType = nameof(Payment),
            Field = "amount",
            Op = ExpectationOp.Ge,
            Value = 0,
        };
        var flow = PaymentFlow(expectation, ExpectationAction.Flag);
        var store = new InMemorySessionStore();
        var chat = new Chat(flow.BuildApplication(), new ChatConfig
        {
            Store = store,
            SeedFactory = (_, _) => new Request(10),
            ReplyFactory = _ => "ok",
        });

        await chat.InvokeAsync("hello", "s1");

        var session = store.Load("s1");
        Assert.NotNull(session);
        var seeded = session!.Latest<ExpectationManifest>();
        Assert.NotNull(seeded);
        Assert.Equal(flow.ExpectationManifest().ManifestSha256, seeded!.Data.ManifestSha256);
    }

    [Fact]
    public void Flow_Validate_Reports_Duplicate_Expectation_Ids()
    {
        var flow = new Flow("dupes");
        var request = flow.Input<Request>();
        var expectation = new Expectation
        {
            Id = "same-id",
            Op = ExpectationOp.Exists,
        };
        var pay = flow.Node<Payment>(
            "pay",
            ctx => new Payment(ctx.Value<Request>(request).Amount),
            Inputs.Of(("req", request)),
            expectations: [expectation, expectation]);
        flow.Output(pay);

        Assert.Contains(flow.Validate(), error =>
            error.Contains("duplicate expectation", StringComparison.OrdinalIgnoreCase));
        Assert.Throws<FlowValidationException>(() => flow.Compile());
    }
}
