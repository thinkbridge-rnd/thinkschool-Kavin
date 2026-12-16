-- Safe reset between experiments. Run in a THIRD session, or after A and B have COMMIT/ROLLBACK-ed.
-- Fails fast (5 s) instead of hanging if another session still holds locks.
USE ThinkschoolDay9;
GO
SET NOCOUNT ON;
SET LOCK_TIMEOUT 5000;
SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;   -- never leave this session's transaction open
BEGIN TRANSACTION;
    DELETE dbo.Accounts;
    DELETE dbo.Orders;
    INSERT dbo.Accounts (AccountId, Owner, Balance) VALUES (1, N'Alice', 1000.00), (2, N'Bob', 2000.00);
    INSERT dbo.Orders (OrderId, CustomerId, Amount) VALUES (1, 10, 100.00), (2, 11, 150.00), (3, 12, 300.00);
COMMIT TRANSACTION;
SELECT * FROM dbo.Accounts;
SELECT * FROM dbo.Orders;
SELECT @@TRANCOUNT AS OpenTransactionsInThisSession;   -- expect 0
