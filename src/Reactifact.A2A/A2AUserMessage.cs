namespace Reactifact.A2A;
/// <summary>Default seed artifact created by the A2A server's create-message hook.</summary>
public sealed record A2AUserMessage(string Text, string QueryId = "");
