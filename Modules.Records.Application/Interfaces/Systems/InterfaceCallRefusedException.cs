using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Application.Interfaces.Systems;

/// <summary>
/// A system's call its key let in, refused for what its connection allows now (roadmap 1G.0 PR 11, "Keys and the systems
/// routes"). The message is for the system's engineers: it says what to do, and nothing of the agency or its records.
/// </summary>
public sealed class InterfaceCallRefusedException : DomainException
{
    /// <summary>403: the connection does not take that message type.</summary>
    public const string MessageTypeNotAllowedCode = "message-type-not-allowed";

    /// <summary>403: the agency has paused the connection. The message was not stored: send it again later.</summary>
    public const string ConnectionPausedCode = "connection-paused";

    /// <summary>401, as for any other key that does not work: it stopped between the call being let in and being answered.</summary>
    public const string KeyInvalidCode = "key-invalid";

    private InterfaceCallRefusedException(string code, string message)
        : base(code, message)
    {
    }

    public static InterfaceCallRefusedException MessageTypeNotAllowed() => new(MessageTypeNotAllowedCode,
        "This connection does not take that message type. GET /api/v1/systems/ping lists the ones it takes.");

    public static InterfaceCallRefusedException Paused() => new(ConnectionPausedCode,
        "The agency has paused this connection, so the message was not stored. Keep it and send it again later.");

    public static InterfaceCallRefusedException KeyInvalid() => new(KeyInvalidCode, "The connection's key no longer works.");
}
