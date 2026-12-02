using System.Runtime.ExceptionServices;
using System.Threading.Channels;

namespace PearlPhotos.Import;

/// <summary>
/// Copies a file off the iPhone with the device and the disk working at the same time (T71): while one chunk is written,
/// the next is read. One after the other, a 50 MB/s device and a 70 MB/s disk give 29 MB/s, which is what the iPhone XS
/// session measured; side by side they give close to the slower of the two. Memory stays at a few chunks whatever the
/// file's size: the reader waits for a free buffer.
/// </summary>
internal static class WpdStreamCopy
{
    /// <summary>Chunks read ahead of the disk.</summary>
    private const int ReadAhead = 3;

    /// <param name="read">Fills the buffer from the device and returns how many bytes it got; 0 at the end. Runs on the caller's side.</param>
    public static async Task<long> CopyAsync(Func<byte[], int> read, Stream destination, int chunkSize, CancellationToken cancellationToken)
    {
        var filled = Channel.CreateBounded<(byte[] Buffer, int Count)>(new BoundedChannelOptions(ReadAhead) { SingleReader = true, SingleWriter = true });
        var free = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        for (var index = 0; index <= ReadAhead; index++)
        {
            free.Writer.TryWrite(new byte[chunkSize]);
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var writer = WriteAllAsync(filled.Reader, free.Writer, destination, stop);
        var total = 0L;
        try
        {
            while (true)
            {
                var buffer = await free.Reader.ReadAsync(stop.Token).ConfigureAwait(false);
                var count = read(buffer);
                if (count <= 0)
                {
                    break;
                }

                await filled.Writer.WriteAsync((buffer, count), stop.Token).ConfigureAwait(false);
                total += count;
            }

            filled.Writer.Complete();
        }
        catch
        {
            // The device failed or the copy was stopped: the disk stops too, and nothing writes after this returns.
            filled.Writer.TryComplete();
            stop.Cancel();
            try
            {
                await writer.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // A write that failed first is the reason: thrown below instead of the reader's "stopped".
            }

            if (writer.Exception?.InnerException is { } writeFailure and not OperationCanceledException)
            {
                ExceptionDispatchInfo.Throw(writeFailure);
            }

            throw;
        }

        await writer.ConfigureAwait(false);
        return total;
    }

    private static async Task WriteAllAsync(
        ChannelReader<(byte[] Buffer, int Count)> filled,
        ChannelWriter<byte[]> free,
        Stream destination,
        CancellationTokenSource stop)
    {
        try
        {
            await foreach (var (buffer, count) in filled.ReadAllAsync(stop.Token).ConfigureAwait(false))
            {
                await destination.WriteAsync(buffer.AsMemory(0, count), stop.Token).ConfigureAwait(false);
                free.TryWrite(buffer);
            }
        }
        catch
        {
            // The reader waits on the channels with this token: it stops at once.
            stop.Cancel();
            throw;
        }
    }
}
