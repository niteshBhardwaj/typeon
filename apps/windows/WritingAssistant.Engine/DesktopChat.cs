using TypeOn.Inference;
using TypeOn.Preferences;

namespace WritingAssistant.Engine;

public sealed record ChatAttachment(string Name, string Text, ulong Revision);

public sealed class DesktopChat
{
    public const int PassageLimit = 4096;

    public ChatAttachment? Attachment { get; private set; }

    public void Attach(ChatAttachment attachment)
    {
        if (string.IsNullOrWhiteSpace(attachment.Name) || string.IsNullOrWhiteSpace(attachment.Text) ||
            attachment.Text.Length > PassageLimit)
            throw new ArgumentException("Choose a passage of up to 4,096 characters.");
        Attachment = attachment;
    }

    public void RemoveAttachment() => Attachment = null;

    public Task<InferenceAttempt> Send(InferenceClient client, PreferenceAccount account, string key, string locale,
        string prompt, CancellationToken token) =>
        Send((input, cancellation) => client.Preview(account, key, input, cancellation), locale, prompt, token);

    public Task<InferenceAttempt> Send(Func<InferenceRequest, CancellationToken, Task<InferenceAttempt>> sender,
        string locale, string prompt, CancellationToken token)
    {
        var attachment = Attachment;
        var input = new InferenceRequest(InferenceRequest.Version, Guid.NewGuid(), Guid.NewGuid(),
            attachment?.Revision ?? 0, "chat", locale, attachment?.Text ?? "", prompt.Trim());
        return sender(input, token);
    }
}
