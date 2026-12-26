using Microsoft.Extensions.DependencyInjection;
using Reactifact;
using Reactifact.AspNetCore;
using Reactifact.Hosting;
using ReactifactWebTemplate;

var builder = WebApplication.CreateBuilder(args);

var flow = new Flow("agent");
var question = flow.Input<Question>();
var answer = flow.Node<Answer>("answer", Steps.BuildAnswer, Inputs.Of(("question", question)));
flow.Output(answer);

builder.Services.AddReactifact(options =>
{
    options.Flow = flow;
    options.RunConfig = new RunConfig
    {
        Traces = true,
        Budget = new Budget { MaxRuns = 20 },
    };
});

var app = builder.Build();
var reactifact = app.Services.GetRequiredService<Application>();

app.MapReactifactChat(reactifact, new ReactifactChatOptions
{
    SeedFactory = message => new Question(message),
    ReplyFactory = result => result.Context.Latest<Answer>()?.Data.Text ?? "No answer.",
});
app.MapReactifactDashboard(reactifact);
app.MapGet("/health", () => Results.Json(new { ok = true }));

app.Run();
