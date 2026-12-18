using Microsoft.EntityFrameworkCore;
using QuotesApi.Models;

namespace ChangeTrackerExercise;

public sealed record EntityStateReport(
    EntityState BeforeAdd,
    EntityState AfterAdd,
    EntityState AfterSave,
    EntityState AfterModify,
    EntityState AfterRemove,
    EntityState AfterDeleteSave,
    EntityState NoTrackingLoaded);

public sealed record IdentityReport(
    bool TrackingSameInstance,
    bool NoTrackingSameInstance,
    bool IdentityResolutionSameInstance,
    int NoteCount,
    int TrackingEntries,
    int NoTrackingEntries,
    int IdentityResolutionEntries,
    bool TrackingAcrossQueriesSameInstance,
    bool IdentityResolutionAcrossQueriesSameInstance);

public sealed record PersistenceReport(
    int TrackedSaveRows,
    bool TrackedPersisted,
    int DetachedSaveRows,
    bool DetachedPersisted,
    int UpdateSaveRows,
    bool UpdatePersisted);

// Each method uses the database it is given. Quote has private setters, so the only public
// way to modify an existing quote is the domain method Delete() (soft delete, sets
// IsDeleted); it is used as "the modification" throughout.
public static class Demonstrations
{
    public static async Task<EntityStateReport> EntityStatesAsync(string databaseName, CancellationToken ct = default)
    {
        await using var context = ExerciseDatabase.CreateContext(databaseName);
        var quote = Quote.Create("State Demo", "Entity state demo", "demo:states").Value;

        var beforeAdd = context.Entry(quote).State;           // not tracked yet

        context.Quotes.Add(quote);
        var afterAdd = context.Entry(quote).State;            // INSERT pending

        await context.SaveChangesAsync(ct);
        var afterSave = context.Entry(quote).State;           // matches the database

        quote.Delete();
        context.ChangeTracker.DetectChanges();                // compares against the snapshot
        var afterModify = context.Entry(quote).State;

        context.Quotes.Remove(quote);
        var afterRemove = context.Entry(quote).State;         // DELETE pending

        await context.SaveChangesAsync(ct);
        var afterDeleteSave = context.Entry(quote).State;     // row gone, entry no longer tracked

        var loaded = await context.Quotes.AsNoTracking().OrderBy(q => q.Id).FirstAsync(ct);
        var noTrackingLoaded = context.Entry(loaded).State;

        return new EntityStateReport(beforeAdd, afterAdd, afterSave, afterModify, afterRemove, afterDeleteSave, noTrackingLoaded);
    }

    // Quote 1 has several notes, so "notes with their quote" returns the same Quote on several rows.
    public static async Task<IdentityReport> IdentityResolutionAsync(string databaseName, CancellationToken ct = default)
    {
        await using var tracking = ExerciseDatabase.CreateContext(databaseName);
        var trackedNotes = await NotesOfQuoteOne(tracking).AsTracking().ToListAsync(ct);

        await using var noTracking = ExerciseDatabase.CreateContext(databaseName);
        var plainNotes = await NotesOfQuoteOne(noTracking).AsNoTracking().ToListAsync(ct);

        await using var resolved = ExerciseDatabase.CreateContext(databaseName);
        var resolvedNotes = await NotesOfQuoteOne(resolved).AsNoTrackingWithIdentityResolution().ToListAsync(ct);

        // Identity resolution is per query: a second query gets new instances unless the context tracks.
        var trackedAgain = await NotesOfQuoteOne(tracking).AsTracking().ToListAsync(ct);
        var resolvedAgain = await NotesOfQuoteOne(resolved).AsNoTrackingWithIdentityResolution().ToListAsync(ct);

        return new IdentityReport(
            TrackingSameInstance: ReferenceEquals(trackedNotes[0].Quote, trackedNotes[1].Quote),
            NoTrackingSameInstance: ReferenceEquals(plainNotes[0].Quote, plainNotes[1].Quote),
            IdentityResolutionSameInstance: ReferenceEquals(resolvedNotes[0].Quote, resolvedNotes[1].Quote),
            NoteCount: trackedNotes.Count,
            TrackingEntries: tracking.ChangeTracker.Entries().Count(),
            NoTrackingEntries: noTracking.ChangeTracker.Entries().Count(),
            IdentityResolutionEntries: resolved.ChangeTracker.Entries().Count(),
            TrackingAcrossQueriesSameInstance: ReferenceEquals(trackedNotes[0].Quote, trackedAgain[0].Quote),
            IdentityResolutionAcrossQueriesSameInstance: ReferenceEquals(resolvedNotes[0].Quote, resolvedAgain[0].Quote));
    }

    // Soft-deletes quotes 1, 2 and 3 of the database (one per scenario).
    public static async Task<PersistenceReport> PersistenceAsync(string databaseName, CancellationToken ct = default)
    {
        int trackedRows;
        await using (var context = ExerciseDatabase.CreateContext(databaseName))
        {
            var quote = await context.Quotes.AsTracking().SingleAsync(q => q.Id == 1, ct);
            quote.Delete();
            trackedRows = await context.SaveChangesAsync(ct);
        }

        int detachedRows;
        await using (var context = ExerciseDatabase.CreateContext(databaseName))
        {
            var quote = await context.Quotes.AsNoTracking().SingleAsync(q => q.Id == 2, ct);
            quote.Delete();                                   // the context does not know this object
            detachedRows = await context.SaveChangesAsync(ct);
        }

        int updateRows;
        await using (var context = ExerciseDatabase.CreateContext(databaseName))
        {
            var quote = await context.Quotes.AsNoTracking().SingleAsync(q => q.Id == 3, ct);
            quote.Delete();
            context.Quotes.Update(quote);                     // explicitly re-attach as Modified
            updateRows = await context.SaveChangesAsync(ct);
        }

        await using var verify = ExerciseDatabase.CreateContext(databaseName);
        return new PersistenceReport(
            trackedRows, await IsDeletedAsync(verify, 1, ct),
            detachedRows, await IsDeletedAsync(verify, 2, ct),
            updateRows, await IsDeletedAsync(verify, 3, ct));
    }

    private static IQueryable<QuoteNote> NotesOfQuoteOne(ExerciseDbContext context) =>
        context.Notes.Include(n => n.Quote).Where(n => n.QuoteId == 1).OrderBy(n => n.Id);

    private static Task<bool> IsDeletedAsync(ExerciseDbContext context, int id, CancellationToken ct) =>
        context.Quotes.AsNoTracking().Where(q => q.Id == id).Select(q => q.IsDeleted).SingleAsync(ct);
}
