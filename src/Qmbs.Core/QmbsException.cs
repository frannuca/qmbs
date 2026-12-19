namespace Qmbs.Core;

/// <summary>Raised when a model, solver or kernel cannot produce a valid result.</summary>
public class QmbsException : Exception
{
    public QmbsException(string message) : base(message) { }
    public QmbsException(string message, Exception inner) : base(message, inner) { }
}
