using Microsoft.EntityFrameworkCore;
using QuotesApi.Models;
using QuotesApi.Repositories;

namespace QuotesApi.Services;

// The user the new pair is for, and the new raw refresh token.
public sealed record RefreshTokenRotation(User User, string RefreshToken);

// Issues, rotates and revokes refresh tokens. Raw tokens exist only in memory
// and in responses; the database sees their SHA-256 hashes.
public sealed class RefreshTokenService
{
    private static readonly EventId ReuseDetectedEvent = new(4001, "RefreshTokenReuseDetected");

    // Attempts to finish a family revocation after it hit a concurrency conflict. Each
    // conflict means another transaction committed a change to a token in this family,
    // so a fresh read usually finds the work done. The bound keeps a request from looping
    // under sustained contention; when it is reached the conflict propagates (409), and
    // reuse is never reported as handled without a committed revocation.
    public const int FamilyRevocationAttempts = 3;

    private readonly IRefreshTokenRepository _repository;
    private readonly TokenService _tokens;
    private readonly IClock _clock;
    private readonly ILogger<RefreshTokenService> _logger;

    public RefreshTokenService(
        IRefreshTokenRepository repository,
        TokenService tokens,
        IClock clock,
        ILogger<RefreshTokenService> logger)
    {
        _repository = repository;
        _tokens = tokens;
        _clock = clock;
        _logger = logger;
    }

    // Login: starts a new family (session) and returns the raw token.
    public async Task<string> IssueAsync(User user, CancellationToken ct)
    {
        var raw = _tokens.CreateRefreshToken();
        var now = _clock.UtcNow;

        _repository.Add(RefreshToken.StartFamily(
            user.Id, TokenService.HashRefreshToken(raw), now + _tokens.RefreshTokenLifetime));
        await _repository.SaveChangesAsync(ct);

        return raw;
    }

    // Returns null for every failure (unknown, expired, revoked, reused), so the
    // caller gives one answer and reveals nothing about which case it was.
    public async Task<RefreshTokenRotation?> RotateAsync(string rawToken, CancellationToken ct)
    {
        var hash = TokenService.HashRefreshToken(rawToken);

        try
        {
            try
            {
                return await TryRotateAsync(hash, ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Another write changed the token between our read and our update.
                // The transaction has been rolled back. Read the token again from the
                // database: if it was replaced meanwhile, this second attempt runs reuse
                // detection and revokes the family.
                _repository.DiscardChanges();
                return await TryRotateAsync(hash, ct);
            }
        }
        catch (FamilyRevocationConflictException conflict)
        {
            // Reuse was detected, but revoking the family conflicted with another
            // transaction that revoked part of it at the same moment (SQL Server READ
            // COMMITTED; on SQLite the write lock prevents this). That transaction has
            // been rolled back. Finish the revocation from fresh database state before
            // reporting the reuse.
            _repository.DiscardChanges();
            var revoked = await RevokeFamilyAfterConflictAsync(conflict.FamilyId, ct);
            LogReuseDetected(conflict.UserId, revoked, conflict.FamilyId);
            return null;
        }
    }

    // Logout: revokes the token if it is still active. Unknown, expired or already
    // revoked tokens are ignored, so logout can safely be repeated.
    public async Task RevokeAsync(string rawToken, CancellationToken ct)
    {
        await using var transaction = await _repository.BeginWriteTransactionAsync(ct);

        var token = await _repository.FindByTokenHashAsync(TokenService.HashRefreshToken(rawToken), ct);
        if (token is null || !token.Revoke(_clock.UtcNow))
            return;

        await _repository.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private async Task<RefreshTokenRotation?> TryRotateAsync(string hash, CancellationToken ct)
    {
        // On SQLite the write lock is held from here until commit or rollback, so the
        // token read below cannot change underneath this request. On SQL Server it can;
        // the RevokedAt concurrency check then fails the save (see RefreshTokenRepository).
        await using var transaction = await _repository.BeginWriteTransactionAsync(ct);

        try
        {
            var token = await _repository.FindByTokenHashAsync(hash, ct);
            if (token is null)
                return null;

            var now = _clock.UtcNow;

            // Checked before expiry: an old, expired token that was replaced is still
            // proof that a stale copy exists, and its descendants may still be active.
            if (token.WasReplaced)
            {
                int revoked;
                try
                {
                    revoked = await RevokeFamilyAsync(token.FamilyId, now, ct);
                    await transaction.CommitAsync(ct);
                }
                catch (DbUpdateConcurrencyException ex)
                {
                    // Only a conflict while revoking the family is recovered (in
                    // RotateAsync); a conflict while rotating keeps its existing handling.
                    await transaction.RollbackAsync(CancellationToken.None);
                    throw new FamilyRevocationConflictException(token.UserId, token.FamilyId, ex);
                }

                LogReuseDetected(token.UserId, revoked, token.FamilyId);
                return null;
            }

            if (!token.IsActive(now))
                return null; // expired, or revoked by logout or an earlier reuse detection

            var raw = _tokens.CreateRefreshToken();
            _repository.Add(token.Rotate(TokenService.HashRefreshToken(raw), now, now + _tokens.RefreshTokenLifetime));
            await _repository.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);

            return new RefreshTokenRotation(token.User, raw);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Release the write lock before the caller re-reads the token.
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    // Each attempt runs in a new transaction and re-reads the family, then revokes what is
    // still active. When another request has already revoked everything, the attempt
    // saves nothing and commits: the revocation is idempotent. Any exception other than a
    // concurrency conflict propagates at once; `await using` rolls the transaction back.
    private async Task<int> RevokeFamilyAfterConflictAsync(Guid familyId, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            await using var transaction = await _repository.BeginWriteTransactionAsync(ct);
            try
            {
                var revoked = await RevokeFamilyAsync(familyId, _clock.UtcNow, ct);
                await transaction.CommitAsync(ct);
                return revoked;
            }
            catch (DbUpdateConcurrencyException)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                if (attempt == FamilyRevocationAttempts)
                    throw;

                _repository.DiscardChanges();
            }
        }
    }

    // Ids only: never the token, its hash or any credential.
    private void LogReuseDetected(int userId, int revoked, Guid familyId) =>
        _logger.LogWarning(ReuseDetectedEvent,
            "Security event: refresh token reuse detected for user {UserId}. Revoked {RevokedCount} remaining token(s) in family {FamilyId}.",
            userId, revoked, familyId);

    // Revokes every still-active token in the family. Tokens that are already
    // revoked keep their RevokedAt and ReplacedByToken.
    private async Task<int> RevokeFamilyAsync(Guid familyId, DateTimeOffset now, CancellationToken ct)
    {
        var revoked = 0;
        foreach (var token in await _repository.GetFamilyAsync(familyId, ct))
        {
            if (token.Revoke(now))
                revoked++;
        }

        await _repository.SaveChangesAsync(ct);
        return revoked;
    }

    // Carries a reuse detection whose family revocation conflicted, from the attempt
    // (whose transaction is rolled back and disposed by then) to RotateAsync. Not a
    // DbUpdateConcurrencyException, so the rotation retry never catches it. Holds ids only.
    private sealed class FamilyRevocationConflictException(int userId, Guid familyId, Exception inner)
        : Exception("Revoking a refresh token family conflicted with another transaction.", inner)
    {
        public int UserId { get; } = userId;
        public Guid FamilyId { get; } = familyId;
    }
}
