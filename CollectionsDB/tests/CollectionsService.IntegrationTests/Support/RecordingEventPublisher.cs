using CollectionsDB.Persistence;
using CollectionsDB.Services.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SaveApp.Contracts;

namespace CollectionsService.IntegrationTests.Support;

/// <summary>
/// An <see cref="IEventPublisher"/> for repository tests: a plain transaction, and events recorded in memory.
/// Like CAP, an event counts only if its transaction commits.
/// </summary>
public sealed class RecordingEventPublisher(CollectionsDBContext db, string userId) : IEventPublisher
{
    private readonly List<CollectionsEvent> _pending = [];

    public List<CollectionsEvent> Published { get; } = [];

    public string UserId => userId;

    /// <summary>Makes the next <see cref="PublishAsync"/> throw, as CAP does when it can't store the message.</summary>
    public bool FailNext { get; set; }

    public async Task<IDbContextTransaction> BeginAsync()
    {
        _pending.Clear();
        return new Recorded(await db.Database.BeginTransactionAsync(), this);
    }

    public Task PublishAsync(CollectionsEvent e)
    {
        if (FailNext)
        {
            FailNext = false;
            throw new InvalidOperationException("publish failed");
        }
        _pending.Add(e);
        return Task.CompletedTask;
    }

    // Moves the pending events to Published on commit, drops them otherwise.
    private sealed class Recorded(IDbContextTransaction inner, RecordingEventPublisher owner) : IDbContextTransaction
    {
        public Guid TransactionId => inner.TransactionId;

        public void Commit() => CommitAsync().GetAwaiter().GetResult();

        public async Task CommitAsync(CancellationToken cancellationToken = default)
        {
            await inner.CommitAsync(cancellationToken);
            owner.Published.AddRange(owner._pending);
            owner._pending.Clear();
        }

        public void Rollback() => inner.Rollback();
        public Task RollbackAsync(CancellationToken cancellationToken = default) => inner.RollbackAsync(cancellationToken);
        public void Dispose() => inner.Dispose();
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
