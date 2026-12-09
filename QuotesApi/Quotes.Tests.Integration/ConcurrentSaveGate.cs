using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Quotes.Tests.Integration;

// Makes concurrent requests reach the database at the same moment. Arm(sizes) queues
// groups: the next `size` SaveChanges calls are held until all of them have arrived, then
// released together; the following calls form the next group. Arm() is one group of two.
// Each wait is bounded, so a group that never fills fails the request with a
// TimeoutException instead of hanging. Also compiled into Quotes.Tests.SqlServer (linked).
internal sealed class ConcurrentSaveGate : SaveChangesInterceptor
{
    private static readonly TimeSpan GroupTimeout = TimeSpan.FromSeconds(15);

    private readonly Lock _lock = new();
    private readonly Queue<Group> _groups = new();

    public void Arm() => Arm(2);

    public void Arm(params int[] groupSizes)
    {
        if (groupSizes.Length == 0 || groupSizes.Any(size => size < 2))
            throw new ArgumentException("Each group needs at least two participants.", nameof(groupSizes));

        lock (_lock)
        {
            foreach (var size in groupSizes)
                _groups.Enqueue(new Group(size));
        }
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Group? group;
        lock (_lock)
        {
            if (!_groups.TryPeek(out group))
                return result; // not armed, or every group has been released

            if (++group.Arrivals == group.Size)
            {
                _groups.Dequeue();
                group.Complete.SetResult();
            }
        }

        // Every participant of the group must reach SaveChanges before any can write.
        await group.Complete.Task.WaitAsync(GroupTimeout, cancellationToken);
        return result;
    }

    private sealed class Group(int size)
    {
        public int Size { get; } = size;
        public int Arrivals { get; set; }
        public TaskCompletionSource Complete { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
