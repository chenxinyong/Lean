using System.Text.Json;
using MarketData.Abstractions;

namespace MarketData.Worker;

public sealed class WorkerHealth
{
    private int _state = (int)SessionConnectionState.Stopped;
    private Exception? _failure;
    private long _checkpoint;
    private long _written;
    private long _dropped;

    public void SetConnection(ConnectionStateChanged changed)
    {
        Volatile.Write(ref _state, (int)changed.State);
    }

    public void SetPersistence(long checkpoint, long written, long dropped)
    {
        Interlocked.Exchange(ref _checkpoint, checkpoint);
        Interlocked.Exchange(ref _written, written);
        Interlocked.Exchange(ref _dropped, dropped);
    }

    public void SetFailure(Exception failure)
    {
        Interlocked.Exchange(ref _failure, failure);
    }

    public async ValueTask WriteAsync(
        string path,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var payload = new
        {
            state = ((SessionConnectionState)Volatile.Read(ref _state)).ToString(),
            healthy = (SessionConnectionState)Volatile.Read(ref _state) ==
                SessionConnectionState.Connected &&
                Volatile.Read(ref _failure) is null &&
                Interlocked.Read(ref _dropped) == 0,
            checkpoint = Interlocked.Read(ref _checkpoint),
            written = Interlocked.Read(ref _written),
            dropped = Interlocked.Read(ref _dropped),
            failure = Volatile.Read(ref _failure)?.Message,
            updatedAt = DateTimeOffset.UtcNow
        };
        await using var stream = File.Create(path + ".tmp");
        await JsonSerializer.SerializeAsync(
            stream,
            payload,
            cancellationToken: cancellationToken);
        await stream.FlushAsync(cancellationToken);
        stream.Close();
        File.Move(path + ".tmp", path, true);
    }
}
