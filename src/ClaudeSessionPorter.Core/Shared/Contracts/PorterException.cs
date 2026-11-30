namespace ClaudeSessionPorter.Core.Shared.Contracts;

/// <summary>
/// Expected, user-facing failure (agent running, unsupported version, package invalid, target changed…).
/// <see cref="Exception.Message"/> is safe to show in UI/CLI; technical detail goes in the inner exception / log.
/// </summary>
public sealed class PorterException : Exception
{
    public PorterException(string message) : base(message) { }

    public PorterException(string message, Exception innerException) : base(message, innerException) { }
}
