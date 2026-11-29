-- Read-only diagnostic for V22. Run only if investigating migration readiness.
USE [LiteraHub];
GO
WITH Counts AS (
    SELECT b.BookId, b.Title, b.TotalCopies, b.AvailableCopies AS StoredAvailable,
           b.IsActive, s.Name AS LegacyCondition,
           CASE WHEN s.IsActive=1 AND s.IsBorrowable=1 THEN CONVERT(bigint,b.AvailableCopies) ELSE CONVERT(bigint,0) END AS StandardStock,
           (SELECT COUNT_BIG(*) FROM dbo.BorrowReturns l WHERE l.BookId=b.BookId AND l.Status=N'Borrowed') AS Borrowed,
           (SELECT COUNT_BIG(*) FROM dbo.BookRequests r WHERE r.BookId=b.BookId AND r.Status=N'Ready') AS Reserved
    FROM dbo.Books b JOIN dbo.BookStatuses s ON s.StatusId=b.StatusId
)
SELECT *, CASE WHEN IsActive=1 THEN StandardStock ELSE 0 END AS LendableNow,
       CONVERT(bigint,TotalCopies)-Borrowed-Reserved-StandardStock AS UnassessedUnavailable,
       CASE WHEN TotalCopies < 0 OR StoredAvailable < 0 OR CONVERT(bigint,StoredAvailable)+Borrowed+Reserved>TotalCopies
            THEN N'Conflict' ELSE N'Ready for planning' END AS ReconciliationStatus
FROM Counts ORDER BY BookId;
