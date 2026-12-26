namespace Reactifact.ChatMcp;

/// <summary>Chat seed artifact; <see cref="Text"/> is the default chat seed field.</summary>
public sealed record ChatQuestion(string Text, string SessionId = "");

/// <summary>Terminal chat artifact whose text becomes the reply.</summary>
public sealed record ChatReply(string Text);

/// <summary>JSON body accepted by the small chat convenience endpoint.</summary>
public sealed record ChatTurnRequest(string Message, string SessionId = "demo");
