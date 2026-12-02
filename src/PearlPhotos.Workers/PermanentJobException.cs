namespace PearlPhotos.Workers;

/// <summary>
/// Signals a deterministic job failure that should not be retried.
/// </summary>
public sealed class PermanentJobException : Exception
{
    public PermanentJobException(string message)
        : base(message)
    {
    }

    public PermanentJobException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
