namespace PearlPhotos.Storage;

public sealed class LibraryLockException : IOException
{
    public LibraryLockException(string message, LibraryLockStatus? status = null, Exception? innerException = null)
        : base(message, innerException)
    {
        Status = status;
    }

    public LibraryLockStatus? Status { get; }
}
