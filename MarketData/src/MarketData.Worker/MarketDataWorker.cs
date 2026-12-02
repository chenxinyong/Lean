using MarketData.Persistence.DuckDB;
using MarketData.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace MarketData.Worker;

public sealed class MarketDataWorker : BackgroundService
{
    private readonly WorkerOptions _options;
    private readonly WorkerHealth _health;
    private DuckDbRawMarketDataStore? _store;
    private RawMarketDataWriter? _writer;

    public MarketDataWorker(
        IOptions<WorkerOptions> options,
        WorkerHealth health)
    {
        _options = options.Value;
        _health = health;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            _store = new DuckDbRawMarketDataStore(_options.DatabasePath);
            await _store.OpenAsync(stoppingToken);
            var checkpoint = await _store.GetCheckpointAsync(stoppingToken);
            _writer = new RawMarketDataWriter(
                _store,
                "worker",
                _options.QueueCapacity,
                _options.BatchSize);
            _health.SetPersistence(
                checkpoint ?? 0,
                0,
                0);
            while (!stoppingToken.IsCancellationRequested)
            {
                var metrics = _writer.GetMetrics();
                _health.SetPersistence(
                    checkpoint ?? 0,
                    metrics.Written,
                    metrics.Dropped);
                await _health.WriteAsync(_options.HealthPath, stoppingToken);
                await Task.Delay(
                    TimeSpan.FromSeconds(_options.HealthIntervalSeconds),
                    stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            _health.SetFailure(exception);
            await _health.WriteAsync(_options.HealthPath, CancellationToken.None);
            throw;
        }
        finally
        {
            if (_writer is not null)
            {
                await _writer.DisposeAsync();
            }
            else if (_store is not null)
            {
                await _store.DisposeAsync();
            }
        }
    }
}
