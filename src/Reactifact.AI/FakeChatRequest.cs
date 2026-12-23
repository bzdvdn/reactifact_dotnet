using Microsoft.Extensions.AI;

namespace Reactifact.AI;

/// <summary>One request captured by <see cref="FakeChatClient"/>.</summary>
/// <param name="Messages">Messages sent to the chat client.</param>
/// <param name="Options">Chat options sent with the request, if any.</param>
public sealed record FakeChatRequest(IReadOnlyList<ChatMessage> Messages, ChatOptions? Options);
