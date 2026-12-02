namespace PearlPhotos.Media;

public abstract class ExifToolException : Exception
{
    protected ExifToolException(string errorCode, string message)
        : base(message)
    {
        ErrorCode = errorCode;
    }

    protected ExifToolException(string errorCode, string message, Exception innerException)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
    }

    public string ErrorCode { get; }
}

public sealed class ExifToolNotFoundException : ExifToolException
{
    public ExifToolNotFoundException(string message)
        : base("ExifToolNotFound", message)
    {
    }
}

public sealed class ExifToolTimedOutException : ExifToolException
{
    public ExifToolTimedOutException(string message)
        : base("ExifToolTimedOut", message)
    {
    }
}

public sealed class ExifToolFailedException : ExifToolException
{
    public ExifToolFailedException(string message)
        : base("ExifToolFailed", message)
    {
    }

    public ExifToolFailedException(string message, Exception innerException)
        : base("ExifToolFailed", message, innerException)
    {
    }
}

