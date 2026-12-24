namespace Reactifact.ChatExampleNamespace;
/// <summary>Single message model written by both user and assistant sides.</summary>
public sealed record ConversationMessage(string Role, string Text, int Turn = 0);
