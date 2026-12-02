using System.Net;

/// <summary>
/// The log messages of <c>Program.cs</c>, whose top-level statements can't hold them.
/// </summary>
internal static partial class Log
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Reached from outside at Host {Host}, X-Forwarded-Host {ForwardedHost}, X-Forwarded-Proto {ForwardedProto}; " +
        "set WebApp__PublicUrl to that address for sign-in to work there")]
    internal static partial void ReachedFromOutside(ILogger logger, string? host, string? forwardedHost, string? forwardedProto);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Where-to-watch click for {ShowId} on {Provider} answered {Status}")]
    internal static partial void OutboundClickAnswered(ILogger logger, Guid showId, string provider, HttpStatusCode status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Where-to-watch click for {ShowId} on {Provider} failed")]
    internal static partial void OutboundClickFailed(ILogger logger, Exception exception, Guid showId, string provider);
}
