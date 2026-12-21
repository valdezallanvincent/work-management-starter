using System.Diagnostics;

namespace Starter.Infrastructure.Messaging;

public static class MessagingDiagnostics
{
    public const string SourceName = "Starter.Messaging";

    internal static readonly ActivitySource Source = new(SourceName);
}
