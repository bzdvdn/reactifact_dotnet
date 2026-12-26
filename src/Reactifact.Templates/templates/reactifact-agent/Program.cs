using Reactifact;
using ReactifactAgentTemplate;

var flow = new Flow("agent");
var question = flow.Input<Question>();
var answer = flow.Node<Answer>("answer", Steps.BuildAnswer, Inputs.Of(("question", question)));
flow.Output(answer);

var app = flow.BuildApplication(new RunConfig { Traces = true });
var result = await app.RunAsync(new Question("What is Reactifact?"));

Console.WriteLine(result.Require<Answer>().Data.Text);
Console.WriteLine($"hash: {result.Hash}");
