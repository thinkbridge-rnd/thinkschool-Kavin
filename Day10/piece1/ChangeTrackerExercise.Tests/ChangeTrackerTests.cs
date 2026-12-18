using ChangeTrackerExercise;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ChangeTrackerExercise.Tests;

// One database per test class instance (xUnit creates one instance per test), so no test sees
// another test's writes. Small seeds keep this fast; the 10,000-row tests use SeededTenThousandTests.
public sealed class ChangeTrackerTests : IAsyncLifetime
{
    private readonly string _db = $"{ExerciseDatabase.NamePrefix}_Test_{Guid.NewGuid():N}";

    public async ValueTask InitializeAsync() => await ExerciseDatabase.RecreateAndSeedAsync(_db, 10, TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync() => await ExerciseDatabase.DropAsync(_db, TestContext.Current.CancellationToken);

    [Fact]
    public async Task EntityStates_FullLifecycle_ReportsEachState()
    {
        var report = await Demonstrations.EntityStatesAsync(_db, TestContext.Current.CancellationToken);

        report.BeforeAdd.Should().Be(EntityState.Detached);
        report.AfterAdd.Should().Be(EntityState.Added);
        report.AfterSave.Should().Be(EntityState.Unchanged);
        report.AfterModify.Should().Be(EntityState.Modified);
        report.AfterRemove.Should().Be(EntityState.Deleted);
        report.AfterDeleteSave.Should().Be(EntityState.Detached);
        report.NoTrackingLoaded.Should().Be(EntityState.Detached);
    }

    [Fact]
    public async Task IdentityResolution_RepeatedQuote_OnlyTrackingAndResolutionShareInstance()
    {
        var report = await Demonstrations.IdentityResolutionAsync(_db, TestContext.Current.CancellationToken);

        report.NoteCount.Should().BeGreaterThan(1);
        report.TrackingSameInstance.Should().BeTrue();
        report.NoTrackingSameInstance.Should().BeFalse();
        report.IdentityResolutionSameInstance.Should().BeTrue();
    }

    [Fact]
    public async Task IdentityResolution_AcrossQueries_OnlyTrackingKeepsSameInstance()
    {
        var report = await Demonstrations.IdentityResolutionAsync(_db, TestContext.Current.CancellationToken);

        report.TrackingAcrossQueriesSameInstance.Should().BeTrue();
        report.IdentityResolutionAcrossQueriesSameInstance.Should().BeFalse();
    }

    [Fact]
    public async Task IdentityResolution_EntryCounts_AreZeroUnlessTracking()
    {
        var report = await Demonstrations.IdentityResolutionAsync(_db, TestContext.Current.CancellationToken);

        report.TrackingEntries.Should().BeGreaterThan(0);
        report.NoTrackingEntries.Should().Be(0);
        report.IdentityResolutionEntries.Should().Be(0);
    }

    [Fact]
    public async Task Persistence_TrackedModification_IsSavedBySaveChanges()
    {
        var report = await Demonstrations.PersistenceAsync(_db, TestContext.Current.CancellationToken);

        report.TrackedSaveRows.Should().Be(1);
        report.TrackedPersisted.Should().BeTrue();
    }

    [Fact]
    public async Task Persistence_DetachedModification_IsNotSaved()
    {
        var report = await Demonstrations.PersistenceAsync(_db, TestContext.Current.CancellationToken);

        report.DetachedSaveRows.Should().Be(0);
        report.DetachedPersisted.Should().BeFalse();
    }

    [Fact]
    public async Task Persistence_DetachedModificationWithUpdate_IsSaved()
    {
        var report = await Demonstrations.PersistenceAsync(_db, TestContext.Current.CancellationToken);

        report.UpdateSaveRows.Should().Be(1);
        report.UpdatePersisted.Should().BeTrue();
    }
}
