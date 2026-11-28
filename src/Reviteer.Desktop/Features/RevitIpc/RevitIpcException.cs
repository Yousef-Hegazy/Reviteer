namespace Reviteer.Desktop.Features.RevitIpc;

/// <summary>
/// Exception raised when a Revit Named Pipe IPC call fails at the protocol or remote handler level.
/// </summary>
public sealed class RevitIpcException : Exception
{
    public RevitIpcException(string message)
        : base(message)
    {
    }

    public RevitIpcException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
