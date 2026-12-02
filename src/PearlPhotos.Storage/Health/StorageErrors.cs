using Microsoft.Data.Sqlite;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Storage;

/// <summary>Plain-language classification of storage failures (disk full, access denied, database state).</summary>
public static class StorageErrors
{
    public static string DiskFullMessage => Strings.Storage_DiskFull;

    public static string AccessDeniedMessage => Strings.Storage_AccessDenied;

    public static string CatalogBusyMessage => Strings.Storage_CatalogBusy;

    private const int ErrorHandleDiskFull = unchecked((int)0x80070027);
    private const int ErrorDiskFull = unchecked((int)0x80070070);
    private const int SqliteFull = 13;
    private const int SqliteReadOnly = 8;

    public static bool IsDiskFull(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case IOException io when io.HResult is ErrorDiskFull or ErrorHandleDiskFull:
                case SqliteException { SqliteErrorCode: SqliteFull }:
                    return true;
            }
        }

        return false;
    }

    public static bool IsAccessDenied(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is UnauthorizedAccessException or SqliteException { SqliteErrorCode: SqliteReadOnly })
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A short user-facing sentence for a storage failure; never a stack trace.</summary>
    public static string Describe(Exception exception)
        => IsDiskFull(exception)
            ? DiskFullMessage
            : IsAccessDenied(exception)
                ? AccessDeniedMessage
                : IsCatalogBusy(exception)
                    ? CatalogBusyMessage
                    : exception.Message;

    /// <summary>
    /// T12: SQLite found the catalog damaged (SQLITE_CORRUPT 11, SQLITE_NOTADB 26) while using it: the cheap check at
    /// open time (no quick_check after a clean shutdown) cannot see every damage.
    /// </summary>
    public static bool IsCatalogDamaged(Exception exception)
        => exception is SqliteException { SqliteErrorCode: 11 or 26 }
           || (exception.InnerException is { } inner && IsCatalogDamaged(inner));

    public static bool IsCatalogBusy(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqliteException sqlite && CatalogSnapshotCopy.IsBusy(sqlite))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>An <see cref="IOException"/> that looks exactly like Windows' "disk full" (for fault injection).</summary>
    public static IOException CreateDiskFullException()
        => new("There is not enough space on the disk.") { HResult = ErrorDiskFull };
}

/// <summary>The catalog database is gone although the library shows it had one; opening must go through recovery.</summary>
public sealed class CatalogMissingException : InvalidOperationException
{
    public CatalogMissingException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// The catalog was written by a newer Pearl than this one (T90): it is not opened, migrated or restored, and nothing in it
/// is changed.
/// </summary>
/// <summary>T11: the library folder cannot be written by this Windows account. The message is written for people.</summary>
public sealed class LibraryNotWritableException(string message, Exception inner) : UnauthorizedAccessException(message, inner);

public sealed class CatalogFromNewerVersionException : InvalidOperationException
{
    public CatalogFromNewerVersionException(string message, int schemaVersion)
        : base(message)
    {
        SchemaVersion = schemaVersion;
    }

    public int SchemaVersion { get; }
}
