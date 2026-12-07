namespace MarketData.Adapters.Ctp;

internal static class SubscriptionBatchExecutor
{
    public static async Task ExecuteAsync<T>(
        IEnumerable<T[]> batches,
        Func<T[], CancellationToken, Task> execute,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(batches);
        ArgumentNullException.ThrowIfNull(execute);
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(timeout),
                "订阅超时时间必须大于 0。");
        }

        foreach (var batch in batches)
        {
            // 每批单独计时，避免一个慢批次耗尽所有批次的等待时间。
            using var timeoutCts = new CancellationTokenSource(timeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                timeoutCts.Token);
            await execute(batch, linked.Token).WaitAsync(linked.Token);
        }
    }
}
