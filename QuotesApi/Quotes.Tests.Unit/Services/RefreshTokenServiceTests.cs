using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using QuotesApi.Models;
using QuotesApi.Repositories;
using QuotesApi.Services;
using Xunit;

namespace Quotes.Tests.Unit.Services;

// RefreshTokenService's decisions: issue, rotate, detect reuse, revoke the family,
// reject expired and revoked tokens, and re-check after a concurrency conflict.
//
// The service depends only on interfaces (IRefreshTokenRepository, the
// IDbContextTransaction it returns, IClock, ILogger), so these tests substitute them
// and verify the interactions: no DbSet is mocked and no database is used. Whether the
// transaction really holds SQLite's write lock, and what two real concurrent requests
// do, is database behaviour and stays covered by the integration tests in
// Quotes.Tests.Integration/RefreshTokenApiTests.
public sealed class RefreshTokenServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 4, 5, 6, 7, 8, TimeSpan.Zero);
    private static readonly CancellationToken Ct = CancellationToken.None;

    // A fixed, non-secret 32-byte test key (bytes 0..31), Base64-encoded.
    private const string TestSigningKey = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";

    // ---- IssueAsync (login) ----

    [Fact]
    public async Task IssueAsync_User_AddsHashedTokenInANewFamilyExpiringAfterTheConfiguredLifetime()
    {
        // Arrange
        var repository = Substitute.For<IRefreshTokenRepository>();
        var clock = FixedClock(Now);
        var service = CreateService(repository, clock);
        var user = UserWithId(7);

        // Act
        var raw = await service.IssueAsync(user, Ct);

        // Assert
        raw.Should().HaveLength(43, "32 random bytes are 43 Base64Url characters");
        repository.Received(1).Add(Arg.Is<RefreshToken>(token =>
            token.UserId == 7 &&
            token.Token == TokenService.HashRefreshToken(raw) &&
            token.Token != raw &&
            token.FamilyId != Guid.Empty &&
            token.ExpiresAt == Now.AddDays(7) &&
            token.RevokedAt == null));
        await repository.Received(1).SaveChangesAsync(Ct);
    }

    // ---- RotateAsync: valid token ----

    [Fact]
    public async Task RotateAsync_ActiveToken_RevokesItAndAddsASuccessorInTheSameFamily()
    {
        // Arrange
        var repository = Substitute.For<IRefreshTokenRepository>();
        var transaction = Substitute.For<IDbContextTransaction>();
        repository.BeginWriteTransactionAsync(Ct).Returns(transaction);
        var user = UserWithId(7);
        var current = TokenFor(user, "raw-current", expiresAt: Now.AddDays(1));
        repository.FindByTokenHashAsync(TokenService.HashRefreshToken("raw-current"), Ct).Returns(current);
        var service = CreateService(repository, FixedClock(Now));

        // Act
        var rotation = await service.RotateAsync("raw-current", Ct);

        // Assert
        rotation.Should().NotBeNull();
        rotation!.User.Should().BeSameAs(user);
        rotation.RefreshToken.Should().NotBe("raw-current").And.HaveLength(43);
        current.RevokedAt.Should().Be(Now);
        current.ReplacedByToken.Should().Be(TokenService.HashRefreshToken(rotation.RefreshToken));
        repository.Received(1).Add(Arg.Is<RefreshToken>(next =>
            next.FamilyId == current.FamilyId &&
            next.UserId == 7 &&
            next.Token == TokenService.HashRefreshToken(rotation.RefreshToken) &&
            next.ExpiresAt == Now.AddDays(7)));
        await repository.Received(1).SaveChangesAsync(Ct);
        await transaction.Received(1).CommitAsync(Ct);
        await repository.DidNotReceive().GetFamilyAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RotateAsync_UnknownToken_ReturnsNullAndWritesNothing()
    {
        // Arrange
        var repository = Substitute.For<IRefreshTokenRepository>();
        var transaction = Substitute.For<IDbContextTransaction>();
        repository.BeginWriteTransactionAsync(Ct).Returns(transaction);
        repository.FindByTokenHashAsync(Arg.Any<string>(), Ct).Returns((RefreshToken?)null);
        var service = CreateService(repository, FixedClock(Now));

        // Act
        var rotation = await service.RotateAsync("never-issued", Ct);

        // Assert
        rotation.Should().BeNull();
        await repository.Received(1).FindByTokenHashAsync(TokenService.HashRefreshToken("never-issued"), Ct);
        repository.DidNotReceive().Add(Arg.Any<RefreshToken>());
        await repository.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
        await transaction.DidNotReceive().CommitAsync(Arg.Any<CancellationToken>());
    }

    // ---- RotateAsync: reuse detection ----

    [Fact]
    public async Task RotateAsync_AlreadyRotatedToken_RevokesTheWholeFamilyAndReturnsNull()
    {
        // Arrange: t1 was rotated to t2 an hour ago; t1 is presented again
        var repository = Substitute.For<IRefreshTokenRepository>();
        var transaction = Substitute.For<IDbContextTransaction>();
        repository.BeginWriteTransactionAsync(Ct).Returns(transaction);
        var user = UserWithId(7);
        var rotatedAt = Now.AddHours(-1);
        var first = TokenFor(user, "raw-t1", expiresAt: Now.AddDays(6));
        var second = first.Rotate(TokenService.HashRefreshToken("raw-t2"), rotatedAt, Now.AddDays(7));
        repository.FindByTokenHashAsync(TokenService.HashRefreshToken("raw-t1"), Ct).Returns(first);
        repository.GetFamilyAsync(first.FamilyId, Ct).Returns([first, second]);
        var logger = Substitute.For<ILogger<RefreshTokenService>>();
        var service = CreateService(repository, FixedClock(Now), logger);

        // Act
        var rotation = await service.RotateAsync("raw-t1", Ct);

        // Assert
        rotation.Should().BeNull();
        second.RevokedAt.Should().Be(Now, "the still-active descendant is revoked");
        second.ReplacedByToken.Should().BeNull();
        first.RevokedAt.Should().Be(rotatedAt, "an already revoked token keeps its original timestamp");
        first.ReplacedByToken.Should().Be(TokenService.HashRefreshToken("raw-t2"), "the chain stays intact");
        repository.DidNotReceive().Add(Arg.Any<RefreshToken>());
        await repository.Received(1).SaveChangesAsync(Ct);
        await transaction.Received(1).CommitAsync(Ct);
    }

    [Fact]
    public async Task RotateAsync_AlreadyRotatedToken_LogsASecurityEventWithoutTokensOrHashes()
    {
        // Arrange
        var repository = Substitute.For<IRefreshTokenRepository>();
        repository.BeginWriteTransactionAsync(Ct).Returns(Substitute.For<IDbContextTransaction>());
        var user = UserWithId(7);
        var first = TokenFor(user, "raw-t1", expiresAt: Now.AddDays(6));
        var second = first.Rotate(TokenService.HashRefreshToken("raw-t2"), Now.AddHours(-1), Now.AddDays(7));
        repository.FindByTokenHashAsync(TokenService.HashRefreshToken("raw-t1"), Ct).Returns(first);
        repository.GetFamilyAsync(first.FamilyId, Ct).Returns([first, second]);
        var logger = Substitute.For<ILogger<RefreshTokenService>>();
        var service = CreateService(repository, FixedClock(Now), logger);

        // Act
        await service.RotateAsync("raw-t1", Ct);

        // Assert
        var log = logger.ReceivedCalls().Single(call => call.GetMethodInfo().Name == nameof(ILogger.Log));
        var arguments = log.GetArguments();
        arguments[0].Should().Be(LogLevel.Warning);
        ((EventId)arguments[1]!).Id.Should().Be(4001);
        var message = arguments[2]!.ToString();
        message.Should().Contain("user 7").And.Contain("Revoked 1 remaining token(s)").And.Contain(first.FamilyId.ToString());
        message.Should().NotContain("raw-t1").And.NotContain("raw-t2")
            .And.NotContain(TokenService.HashRefreshToken("raw-t1"))
            .And.NotContain(TokenService.HashRefreshToken("raw-t2"));
    }

    [Fact]
    public async Task RotateAsync_ExpiredButAlreadyRotatedToken_StillRevokesTheFamily()
    {
        // Arrange: reuse is checked before expiry, because an old stale copy still
        // proves the chain leaked while its descendants may be active
        var repository = Substitute.For<IRefreshTokenRepository>();
        var transaction = Substitute.For<IDbContextTransaction>();
        repository.BeginWriteTransactionAsync(Ct).Returns(transaction);
        var user = UserWithId(7);
        var first = TokenFor(user, "raw-t1", expiresAt: Now.AddDays(-1));
        var second = first.Rotate(TokenService.HashRefreshToken("raw-t2"), Now.AddDays(-2), Now.AddDays(5));
        repository.FindByTokenHashAsync(TokenService.HashRefreshToken("raw-t1"), Ct).Returns(first);
        repository.GetFamilyAsync(first.FamilyId, Ct).Returns([first, second]);
        var service = CreateService(repository, FixedClock(Now));

        // Act
        var rotation = await service.RotateAsync("raw-t1", Ct);

        // Assert
        rotation.Should().BeNull();
        second.RevokedAt.Should().Be(Now);
        await repository.Received(1).GetFamilyAsync(first.FamilyId, Ct);
        await transaction.Received(1).CommitAsync(Ct);
    }

    // ---- RotateAsync: expired and revoked tokens ----

    [Theory]
    [InlineData(0L, false)]   // now == ExpiresAt: expired (the boundary is exclusive)
    [InlineData(1L, true)]    // one tick before expiry: still active
    public async Task RotateAsync_TokenAtTheExpiryBoundary_RotatesOnlyBeforeExpiry(long ticksBeforeExpiry, bool expectedRotation)
    {
        // Arrange
        var repository = Substitute.For<IRefreshTokenRepository>();
        var transaction = Substitute.For<IDbContextTransaction>();
        repository.BeginWriteTransactionAsync(Ct).Returns(transaction);
        var expiresAt = Now.AddDays(7);
        var token = TokenFor(UserWithId(7), "raw", expiresAt);
        repository.FindByTokenHashAsync(TokenService.HashRefreshToken("raw"), Ct).Returns(token);
        var service = CreateService(repository, FixedClock(expiresAt.AddTicks(-ticksBeforeExpiry)));

        // Act
        var rotation = await service.RotateAsync("raw", Ct);

        // Assert
        (rotation is not null).Should().Be(expectedRotation);
        repository.Received(expectedRotation ? 1 : 0).Add(Arg.Any<RefreshToken>());
        await transaction.Received(expectedRotation ? 1 : 0).CommitAsync(Ct);
    }

    [Fact]
    public async Task RotateAsync_ExpiredToken_ReturnsNullWithoutRevokingTheFamily()
    {
        // Arrange
        var repository = Substitute.For<IRefreshTokenRepository>();
        var transaction = Substitute.For<IDbContextTransaction>();
        repository.BeginWriteTransactionAsync(Ct).Returns(transaction);
        var token = TokenFor(UserWithId(7), "raw", expiresAt: Now.AddSeconds(-1));
        repository.FindByTokenHashAsync(TokenService.HashRefreshToken("raw"), Ct).Returns(token);
        var service = CreateService(repository, FixedClock(Now));

        // Act
        var rotation = await service.RotateAsync("raw", Ct);

        // Assert
        rotation.Should().BeNull();
        token.RevokedAt.Should().BeNull("expiry alone is not a sign of theft");
        await repository.DidNotReceive().GetFamilyAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        await repository.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
        await transaction.DidNotReceive().CommitAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RotateAsync_TokenRevokedByLogout_ReturnsNullWithoutRevokingTheFamily()
    {
        // Arrange: revoked but never replaced, so it is not reuse
        var repository = Substitute.For<IRefreshTokenRepository>();
        var transaction = Substitute.For<IDbContextTransaction>();
        repository.BeginWriteTransactionAsync(Ct).Returns(transaction);
        var token = TokenFor(UserWithId(7), "raw", expiresAt: Now.AddDays(1));
        var loggedOutAt = Now.AddMinutes(-5);
        token.Revoke(loggedOutAt);
        repository.FindByTokenHashAsync(TokenService.HashRefreshToken("raw"), Ct).Returns(token);
        var service = CreateService(repository, FixedClock(Now));

        // Act
        var rotation = await service.RotateAsync("raw", Ct);

        // Assert
        rotation.Should().BeNull();
        token.RevokedAt.Should().Be(loggedOutAt);
        repository.DidNotReceive().Add(Arg.Any<RefreshToken>());
        await repository.DidNotReceive().GetFamilyAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        await transaction.DidNotReceive().CommitAsync(Arg.Any<CancellationToken>());
    }

    // ---- RotateAsync: concurrency conflict ----

    [Fact]
    public async Task RotateAsync_ConcurrencyConflictThenTokenStillActive_RollsBackRereadsAndRotates()
    {
        // Arrange: the first save conflicts; the fresh read shows the token still active
        var repository = Substitute.For<IRefreshTokenRepository>();
        var firstTransaction = Substitute.For<IDbContextTransaction>();
        var secondTransaction = Substitute.For<IDbContextTransaction>();
        repository.BeginWriteTransactionAsync(Ct).Returns(firstTransaction, secondTransaction);
        var user = UserWithId(7);
        var staleCopy = TokenFor(user, "raw", expiresAt: Now.AddDays(1));
        var freshCopy = TokenFor(user, "raw", expiresAt: Now.AddDays(1));
        repository.FindByTokenHashAsync(TokenService.HashRefreshToken("raw"), Ct).Returns(staleCopy, freshCopy);
        repository.SaveChangesAsync(Ct).Returns(
            _ => throw new DbUpdateConcurrencyException("Another write changed the token."),
            _ => Task.CompletedTask);
        var service = CreateService(repository, FixedClock(Now));

        // Act
        var rotation = await service.RotateAsync("raw", Ct);

        // Assert
        rotation.Should().NotBeNull();
        freshCopy.ReplacedByToken.Should().Be(TokenService.HashRefreshToken(rotation!.RefreshToken));
        await firstTransaction.Received(1).RollbackAsync(CancellationToken.None);
        await firstTransaction.DidNotReceive().CommitAsync(Arg.Any<CancellationToken>());
        repository.Received(1).DiscardChanges();
        await secondTransaction.Received(1).CommitAsync(Ct);
        await repository.Received(2).BeginWriteTransactionAsync(Ct);
    }

    [Fact]
    public async Task RotateAsync_ConcurrencyConflictThenTokenReplacedMeanwhile_DetectsReuseOnTheRetry()
    {
        // Arrange: another request rotated the token between our read and our save
        var repository = Substitute.For<IRefreshTokenRepository>();
        var firstTransaction = Substitute.For<IDbContextTransaction>();
        var secondTransaction = Substitute.For<IDbContextTransaction>();
        repository.BeginWriteTransactionAsync(Ct).Returns(firstTransaction, secondTransaction);
        var user = UserWithId(7);
        var staleCopy = TokenFor(user, "raw", expiresAt: Now.AddDays(1));
        var freshCopy = TokenFor(user, "raw", expiresAt: Now.AddDays(1));
        var winnersToken = freshCopy.Rotate(TokenService.HashRefreshToken("raw-winner"), Now, Now.AddDays(7));
        repository.FindByTokenHashAsync(TokenService.HashRefreshToken("raw"), Ct).Returns(staleCopy, freshCopy);
        repository.GetFamilyAsync(freshCopy.FamilyId, Ct).Returns([freshCopy, winnersToken]);
        repository.SaveChangesAsync(Ct).Returns(
            _ => throw new DbUpdateConcurrencyException("Another write changed the token."),
            _ => Task.CompletedTask);
        var service = CreateService(repository, FixedClock(Now));

        // Act
        var rotation = await service.RotateAsync("raw", Ct);

        // Assert
        rotation.Should().BeNull();
        winnersToken.RevokedAt.Should().Be(Now, "no valid descendant may remain after reuse");
        repository.Received(1).DiscardChanges();
        await secondTransaction.Received(1).CommitAsync(Ct);
    }

    [Fact]
    public async Task RotateAsync_ConcurrencyConflictOnTheRetryToo_PropagatesAfterRollingBackBothTransactions()
    {
        // Arrange: both attempts conflict; the service retries exactly once
        var repository = Substitute.For<IRefreshTokenRepository>();
        var firstTransaction = Substitute.For<IDbContextTransaction>();
        var secondTransaction = Substitute.For<IDbContextTransaction>();
        repository.BeginWriteTransactionAsync(Ct).Returns(firstTransaction, secondTransaction);
        var user = UserWithId(7);
        repository.FindByTokenHashAsync(TokenService.HashRefreshToken("raw"), Ct).Returns(
            TokenFor(user, "raw", expiresAt: Now.AddDays(1)),
            TokenFor(user, "raw", expiresAt: Now.AddDays(1)));
        repository.SaveChangesAsync(Ct).Returns(
            _ => throw new DbUpdateConcurrencyException("First conflict."),
            _ => throw new DbUpdateConcurrencyException("Second conflict."));
        var service = CreateService(repository, FixedClock(Now));

        // Act
        var act = () => service.RotateAsync("raw", Ct);

        // Assert
        await act.Should().ThrowAsync<DbUpdateConcurrencyException>().WithMessage("Second conflict.");
        await firstTransaction.Received(1).RollbackAsync(CancellationToken.None);
        await secondTransaction.Received(1).RollbackAsync(CancellationToken.None);
        await firstTransaction.DidNotReceive().CommitAsync(Arg.Any<CancellationToken>());
        await secondTransaction.DidNotReceive().CommitAsync(Arg.Any<CancellationToken>());
        await firstTransaction.Received(1).DisposeAsync();
        await secondTransaction.Received(1).DisposeAsync();
        repository.Received(1).DiscardChanges();
        await repository.Received(2).BeginWriteTransactionAsync(Ct);
    }

    // ---- RotateAsync: conflict while revoking the family after reuse ----
    //
    // Under SQL Server READ COMMITTED two requests can detect the same reuse and revoke
    // the same family at once; the loser's UPDATE then matches no row. The service
    // finishes the revocation from fresh state in new transactions (bounded) before it
    // reports the reuse.

    [Fact]
    public async Task RotateAsync_ReuseRevocationConflictsAndTheFamilyIsAlreadyRevoked_CommitsIdempotentlyAndReturnsNull()
    {
        // Arrange: t1 was rotated to t2; another request revokes t2 at the same moment
        var repository = Substitute.For<IRefreshTokenRepository>();
        var firstTransaction = Substitute.For<IDbContextTransaction>();
        var recoveryTransaction = Substitute.For<IDbContextTransaction>();
        repository.BeginWriteTransactionAsync(Ct).Returns(firstTransaction, recoveryTransaction);
        var (t1, t2) = RotatedPair(UserWithId(7));
        var (freshT1, freshT2) = RotatedPair(UserWithId(7), t1.FamilyId);
        freshT2.Revoke(Now.AddSeconds(-1)); // the other request's committed revocation
        repository.FindByTokenHashAsync(t1.Token, Ct).Returns(t1);
        repository.GetFamilyAsync(t1.FamilyId, Ct).Returns([t1, t2], [freshT1, freshT2]);
        repository.SaveChangesAsync(Ct).Returns(
            _ => throw new DbUpdateConcurrencyException("t2 was revoked by another request."),
            _ => Task.CompletedTask);
        var logger = Substitute.For<ILogger<RefreshTokenService>>();
        var service = CreateService(repository, FixedClock(Now), logger);

        // Act
        var rotation = await service.RotateAsync("raw-t1", Ct);

        // Assert
        rotation.Should().BeNull();
        freshT2.RevokedAt.Should().Be(Now.AddSeconds(-1), "the other request's revocation is kept, not repeated");
        await firstTransaction.Received(1).RollbackAsync(CancellationToken.None);
        await firstTransaction.DidNotReceive().CommitAsync(Arg.Any<CancellationToken>());
        await firstTransaction.Received(1).DisposeAsync();
        await recoveryTransaction.Received(1).CommitAsync(Ct);
        await recoveryTransaction.Received(1).DisposeAsync();
        repository.Received(1).DiscardChanges();
        repository.DidNotReceive().Add(Arg.Any<RefreshToken>());
        ReuseWarnings(logger).Should().ContainSingle().Which.Should().Contain("Revoked 0 remaining token(s)");
    }

    [Fact]
    public async Task RotateAsync_ReuseRevocationConflictsAndATokenIsStillActive_RevokesItInAFreshTransaction()
    {
        // Arrange: the conflict came from another change; t2 is still active on the re-read
        var repository = Substitute.For<IRefreshTokenRepository>();
        var firstTransaction = Substitute.For<IDbContextTransaction>();
        var recoveryTransaction = Substitute.For<IDbContextTransaction>();
        repository.BeginWriteTransactionAsync(Ct).Returns(firstTransaction, recoveryTransaction);
        var (t1, t2) = RotatedPair(UserWithId(7));
        var (freshT1, freshT2) = RotatedPair(UserWithId(7), t1.FamilyId);
        repository.FindByTokenHashAsync(t1.Token, Ct).Returns(t1);
        repository.GetFamilyAsync(t1.FamilyId, Ct).Returns([t1, t2], [freshT1, freshT2]);
        repository.SaveChangesAsync(Ct).Returns(
            _ => throw new DbUpdateConcurrencyException("Conflict."),
            _ => Task.CompletedTask);
        var logger = Substitute.For<ILogger<RefreshTokenService>>();
        var service = CreateService(repository, FixedClock(Now), logger);

        // Act
        var rotation = await service.RotateAsync("raw-t1", Ct);

        // Assert
        rotation.Should().BeNull();
        freshT2.RevokedAt.Should().Be(Now, "no active descendant may remain after reuse");
        await repository.Received(2).SaveChangesAsync(Ct);
        await recoveryTransaction.Received(1).CommitAsync(Ct);
        ReuseWarnings(logger).Should().ContainSingle().Which.Should().Contain("Revoked 1 remaining token(s)");
    }

    [Fact]
    public async Task RotateAsync_RotationConflictThenReuseRevocationConflict_RecoversWithoutADuplicateReplacement()
    {
        // Arrange: the CI case with three requests. Our rotation conflicts (another
        // request rotated first); the retry detects reuse; revoking the family conflicts
        // with a third request; recovery finds the family revoked.
        var repository = Substitute.For<IRefreshTokenRepository>();
        var rotationTransaction = Substitute.For<IDbContextTransaction>();
        var reuseTransaction = Substitute.For<IDbContextTransaction>();
        var recoveryTransaction = Substitute.For<IDbContextTransaction>();
        repository.BeginWriteTransactionAsync(Ct).Returns(rotationTransaction, reuseTransaction, recoveryTransaction);
        var user = UserWithId(7);
        var staleCopy = TokenFor(user, "raw-t1", expiresAt: Now.AddDays(1));
        var (replacedCopy, winnersToken) = RotatedPair(user, staleCopy.FamilyId);
        var (finalT1, finalT2) = RotatedPair(user, staleCopy.FamilyId);
        finalT2.Revoke(Now);
        repository.FindByTokenHashAsync(TokenService.HashRefreshToken("raw-t1"), Ct).Returns(staleCopy, replacedCopy);
        repository.GetFamilyAsync(staleCopy.FamilyId, Ct).Returns([replacedCopy, winnersToken], [finalT1, finalT2]);
        repository.SaveChangesAsync(Ct).Returns(
            _ => throw new DbUpdateConcurrencyException("Another request rotated t1."),
            _ => throw new DbUpdateConcurrencyException("A third request revoked t2."),
            _ => Task.CompletedTask);
        var service = CreateService(repository, FixedClock(Now));

        // Act
        var rotation = await service.RotateAsync("raw-t1", Ct);

        // Assert: our only replacement was in the rolled-back rotation, never committed
        rotation.Should().BeNull();
        repository.Received(1).Add(Arg.Any<RefreshToken>());
        await rotationTransaction.Received(1).RollbackAsync(CancellationToken.None);
        await rotationTransaction.DidNotReceive().CommitAsync(Arg.Any<CancellationToken>());
        await reuseTransaction.Received(1).RollbackAsync(CancellationToken.None);
        await reuseTransaction.DidNotReceive().CommitAsync(Arg.Any<CancellationToken>());
        await recoveryTransaction.Received(1).CommitAsync(Ct);
        repository.Received(2).DiscardChanges();
        await repository.Received(3).BeginWriteTransactionAsync(Ct);
    }

    [Fact]
    public async Task RotateAsync_ReuseRevocationKeepsConflicting_PropagatesTheConflictAfterTheBoundWithoutReportingReuse()
    {
        // Arrange: every revocation attempt conflicts
        var repository = Substitute.For<IRefreshTokenRepository>();
        var transactions = Enumerable.Range(0, 1 + RefreshTokenService.FamilyRevocationAttempts)
            .Select(_ => Substitute.For<IDbContextTransaction>())
            .ToArray();
        repository.BeginWriteTransactionAsync(Ct).Returns(transactions[0], transactions[1..]);
        var (t1, t2) = RotatedPair(UserWithId(7));
        repository.FindByTokenHashAsync(t1.Token, Ct).Returns(t1);
        repository.GetFamilyAsync(t1.FamilyId, Ct).Returns(_ => [t1, RotatedPair(UserWithId(7), t1.FamilyId).Second]);
        repository.SaveChangesAsync(Ct).Returns(_ => throw new DbUpdateConcurrencyException("Still conflicting."));
        var logger = Substitute.For<ILogger<RefreshTokenService>>();
        var service = CreateService(repository, FixedClock(Now), logger);

        // Act
        var act = () => service.RotateAsync("raw-t1", Ct);

        // Assert: an explicit failure (409), never a 401 that claims the family is revoked
        await act.Should().ThrowAsync<DbUpdateConcurrencyException>().WithMessage("Still conflicting.");
        await repository.Received(1 + RefreshTokenService.FamilyRevocationAttempts).BeginWriteTransactionAsync(Ct);
        foreach (var transaction in transactions)
        {
            await transaction.Received(1).RollbackAsync(CancellationToken.None);
            await transaction.DidNotReceive().CommitAsync(Arg.Any<CancellationToken>());
            await transaction.Received(1).DisposeAsync();
        }

        ReuseWarnings(logger).Should().BeEmpty();
    }

    [Fact]
    public async Task RotateAsync_CancelledAfterAReuseRevocationConflict_StopsBeforeStartingRecovery()
    {
        // Arrange: the client goes away while the first revocation attempt fails
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        var repository = Substitute.For<IRefreshTokenRepository>();
        var firstTransaction = Substitute.For<IDbContextTransaction>();
        repository.BeginWriteTransactionAsync(token).Returns(firstTransaction);
        var (t1, t2) = RotatedPair(UserWithId(7));
        repository.FindByTokenHashAsync(t1.Token, token).Returns(t1);
        repository.GetFamilyAsync(t1.FamilyId, token).Returns([t1, t2]);
        repository.SaveChangesAsync(token).Returns(_ =>
        {
            cancellation.Cancel();
            throw new DbUpdateConcurrencyException("Conflict.");
        });
        var service = CreateService(repository, FixedClock(Now));

        // Act
        var act = () => service.RotateAsync("raw-t1", token);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        await repository.Received(1).BeginWriteTransactionAsync(Arg.Any<CancellationToken>());
        await firstTransaction.Received(1).RollbackAsync(CancellationToken.None);
        await firstTransaction.DidNotReceive().CommitAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RotateAsync_ReuseRevocationFailsWithAnotherDatabaseError_PropagatesWithoutRecovery()
    {
        // Arrange: not a concurrency conflict, so it is not recovered
        var repository = Substitute.For<IRefreshTokenRepository>();
        var transaction = Substitute.For<IDbContextTransaction>();
        repository.BeginWriteTransactionAsync(Ct).Returns(transaction);
        var (t1, t2) = RotatedPair(UserWithId(7));
        repository.FindByTokenHashAsync(t1.Token, Ct).Returns(t1);
        repository.GetFamilyAsync(t1.FamilyId, Ct).Returns([t1, t2]);
        repository.SaveChangesAsync(Ct).Returns(_ => throw new DbUpdateException("Deadlock victim."));
        var service = CreateService(repository, FixedClock(Now));

        // Act
        var act = () => service.RotateAsync("raw-t1", Ct);

        // Assert
        (await act.Should().ThrowAsync<DbUpdateException>()).Which.Should().NotBeOfType<DbUpdateConcurrencyException>();
        await repository.Received(1).BeginWriteTransactionAsync(Ct);
        await transaction.DidNotReceive().CommitAsync(Arg.Any<CancellationToken>());
        await transaction.Received(1).DisposeAsync();
        repository.DidNotReceive().DiscardChanges();
    }

    [Fact]
    public async Task RotateAsync_RecoveryFailsWithAnotherDatabaseError_PropagatesAndRollsBackByDisposal()
    {
        // Arrange: the first attempt conflicts, the recovery attempt hits a different error
        var repository = Substitute.For<IRefreshTokenRepository>();
        var firstTransaction = Substitute.For<IDbContextTransaction>();
        var recoveryTransaction = Substitute.For<IDbContextTransaction>();
        repository.BeginWriteTransactionAsync(Ct).Returns(firstTransaction, recoveryTransaction);
        var (t1, t2) = RotatedPair(UserWithId(7));
        repository.FindByTokenHashAsync(t1.Token, Ct).Returns(t1);
        repository.GetFamilyAsync(t1.FamilyId, Ct).Returns(_ => [t1, RotatedPair(UserWithId(7), t1.FamilyId).Second]);
        repository.SaveChangesAsync(Ct).Returns(
            _ => throw new DbUpdateConcurrencyException("Conflict."),
            _ => throw new DbUpdateException("Connection lost."));
        var logger = Substitute.For<ILogger<RefreshTokenService>>();
        var service = CreateService(repository, FixedClock(Now), logger);

        // Act
        var act = () => service.RotateAsync("raw-t1", Ct);

        // Assert: no further attempt, nothing committed, no reuse reported as handled
        (await act.Should().ThrowAsync<DbUpdateException>()).Which.Message.Should().Be("Connection lost.");
        await repository.Received(2).BeginWriteTransactionAsync(Ct);
        await recoveryTransaction.DidNotReceive().CommitAsync(Arg.Any<CancellationToken>());
        await recoveryTransaction.Received(1).DisposeAsync();
        ReuseWarnings(logger).Should().BeEmpty();
    }

    // ---- RevokeAsync (logout) ----

    [Fact]
    public async Task RevokeAsync_ActiveToken_RevokesItAtTheCurrentTimeAndCommits()
    {
        // Arrange
        var repository = Substitute.For<IRefreshTokenRepository>();
        var transaction = Substitute.For<IDbContextTransaction>();
        repository.BeginWriteTransactionAsync(Ct).Returns(transaction);
        var token = TokenFor(UserWithId(7), "raw", expiresAt: Now.AddDays(1));
        repository.FindByTokenHashAsync(TokenService.HashRefreshToken("raw"), Ct).Returns(token);
        var service = CreateService(repository, FixedClock(Now));

        // Act
        await service.RevokeAsync("raw", Ct);

        // Assert
        token.RevokedAt.Should().Be(Now);
        token.ReplacedByToken.Should().BeNull();
        await repository.Received(1).SaveChangesAsync(Ct);
        await transaction.Received(1).CommitAsync(Ct);
    }

    [Fact]
    public async Task RevokeAsync_AlreadyRevokedToken_KeepsOriginalRevocationAndWritesNothing()
    {
        // Arrange
        var repository = Substitute.For<IRefreshTokenRepository>();
        var transaction = Substitute.For<IDbContextTransaction>();
        repository.BeginWriteTransactionAsync(Ct).Returns(transaction);
        var revoked = TokenFor(UserWithId(7), "raw-revoked", expiresAt: Now.AddDays(1));
        var revokedAt = Now.AddMinutes(-1);
        revoked.Revoke(revokedAt);
        repository.FindByTokenHashAsync(TokenService.HashRefreshToken("raw-revoked"), Ct).Returns(revoked);
        var service = CreateService(repository, FixedClock(Now));

        // Act
        await service.RevokeAsync("raw-revoked", Ct);

        // Assert
        revoked.RevokedAt.Should().Be(revokedAt);
        await repository.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
        await transaction.DidNotReceive().CommitAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RevokeAsync_UnknownToken_WritesNothing()
    {
        // Arrange
        var repository = Substitute.For<IRefreshTokenRepository>();
        var transaction = Substitute.For<IDbContextTransaction>();
        repository.BeginWriteTransactionAsync(Ct).Returns(transaction);
        repository.FindByTokenHashAsync(TokenService.HashRefreshToken("raw-unknown"), Ct).Returns((RefreshToken?)null);
        var service = CreateService(repository, FixedClock(Now));

        // Act
        await service.RevokeAsync("raw-unknown", Ct);

        // Assert
        await repository.Received(1).FindByTokenHashAsync(TokenService.HashRefreshToken("raw-unknown"), Ct);
        await repository.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
        await transaction.DidNotReceive().CommitAsync(Arg.Any<CancellationToken>());
    }

    // ---- Helpers (called explicitly in each Arrange section) ----

    // t1 ("raw-t1"), already rotated an hour ago to t2 ("raw-t2"), which is still active.
    // A given familyId builds a second, independent copy of the same family, as a fresh
    // read from the database would return.
    private static (RefreshToken First, RefreshToken Second) RotatedPair(User user, Guid? familyId = null)
    {
        var first = TokenFor(user, "raw-t1", expiresAt: Now.AddDays(6));
        if (familyId is { } id)
            typeof(RefreshToken).GetProperty(nameof(RefreshToken.FamilyId))!.SetValue(first, id);
        var second = first.Rotate(TokenService.HashRefreshToken("raw-t2"), Now.AddHours(-1), Now.AddDays(7));
        return (first, second);
    }

    // The messages of the reuse-detected security warnings (event 4001) that were logged.
    private static List<string> ReuseWarnings(ILogger<RefreshTokenService> logger) =>
        logger.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ILogger.Log))
            .Select(call => call.GetArguments())
            .Where(arguments => ((EventId)arguments[1]!).Id == 4001)
            .Select(arguments => arguments[2]!.ToString()!)
            .ToList();

    private static IClock FixedClock(DateTimeOffset now)
    {
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(now);
        return clock;
    }

    private static RefreshTokenService CreateService(
        IRefreshTokenRepository repository, IClock clock, ILogger<RefreshTokenService>? logger = null)
    {
        var options = Options.Create(new JwtOptions
        {
            Issuer = "QuotesApi",
            Audience = "QuotesApi.Clients",
            SigningKey = TestSigningKey,
            AccessTokenMinutes = 15,
            RefreshTokenDays = 7
        });
        return new RefreshTokenService(
            repository, new TokenService(options, clock), clock,
            logger ?? Substitute.For<ILogger<RefreshTokenService>>());
    }

    // Id is assigned by the database; set it as EF Core would when loading the user.
    private static User UserWithId(int id)
    {
        var user = new User($"user{id}@example.test", "not-a-real-hash");
        typeof(User).GetProperty(nameof(User.Id))!.SetValue(user, id);
        return user;
    }

    // A stored token for this user with the hash of the given raw value, with User
    // loaded as IRefreshTokenRepository.FindByTokenHashAsync promises ("with User loaded").
    private static RefreshToken TokenFor(User user, string raw, DateTimeOffset expiresAt)
    {
        var token = RefreshToken.StartFamily(user.Id, TokenService.HashRefreshToken(raw), expiresAt);
        typeof(RefreshToken).GetProperty(nameof(RefreshToken.User))!.SetValue(token, user);
        return token;
    }
}
