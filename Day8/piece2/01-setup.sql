-- Day 8 Piece 2 - Step 1: isolated database d8_piece2, Quotes table, the SAME 100,000 deterministic rows as
-- Day 8 Piece 1 (generator copied unchanged from Day8/piece1/02-generate-data.sql), and the two starting indexes:
--   CIX_Quotes_Id    unique clustered index on Id
--   IX_Quotes_Author non-clustered index on Author   (the "original" index that causes the Key Lookup)
-- Re-runnable: only objects inside d8_piece2 are dropped. No other database is touched.
SET NOCOUNT ON;
IF DB_ID(N'd8_piece2') IS NULL CREATE DATABASE d8_piece2;
GO
USE d8_piece2;
GO
DROP TABLE IF EXISTS dbo.ResultBefore;
DROP TABLE IF EXISTS dbo.ResultAfter;
DROP TABLE IF EXISTS dbo.Quotes;
GO
CREATE TABLE dbo.Quotes
(
    Id        INT           NOT NULL,
    Author    NVARCHAR(100) NOT NULL,
    [Text]    NVARCHAR(500) NOT NULL,
    Category  NVARCHAR(50)  NOT NULL,
    CreatedAt DATETIME2(0)  NOT NULL,
    IsDeleted BIT           NOT NULL
);
GO
-- ---- data generator (identical to Day 8 Piece 1) ----
IF EXISTS (SELECT 1 FROM dbo.Quotes) THROW 50001, 'dbo.Quotes is not empty. Re-run 01-create-table.sql first.', 1;
GO
DROP TABLE IF EXISTS #Authors;
CREATE TABLE #Authors (Idx INT NOT NULL PRIMARY KEY, Name NVARCHAR(100) NOT NULL);
INSERT #Authors (Idx, Name) VALUES
 (0,N'Oscar Wilde'),(1,N'Mark Twain'),(2,N'Albert Einstein'),(3,N'Maya Angelou'),(4,N'Confucius'),
 (5,N'Aristotle'),(6,N'Mahatma Gandhi'),(7,N'Winston Churchill'),(8,N'Maria Montessori'),(9,N'Nelson Mandela'),
 (10,N'Eleanor Roosevelt'),(11,N'Benjamin Franklin'),(12,N'Ralph Waldo Emerson'),(13,N'Henry David Thoreau'),(14,N'Lao Tzu'),
 (15,N'Socrates'),(16,N'Plato'),(17,N'Marcus Aurelius'),(18,N'Seneca'),(19,N'Epictetus'),
 (20,N'Abraham Lincoln'),(21,N'Martin Luther King Jr.'),(22,N'Helen Keller'),(23,N'Dalai Lama'),(24,N'Buddha'),
 (25,N'Rumi'),(26,N'Khalil Gibran'),(27,N'Thomas Edison'),(28,N'Steve Jobs'),(29,N'Walt Disney'),
 (30,N'Vincent van Gogh'),(31,N'Pablo Picasso'),(32,N'Leonardo da Vinci'),(33,N'William Shakespeare'),(34,N'Jane Austen'),
 (35,N'Charles Dickens'),(36,N'Virginia Woolf'),(37,N'George Orwell'),(38,N'Ernest Hemingway'),(39,N'Mother Teresa'),
 (40,N'Sun Tzu'),(41,N'Dr. Seuss'),(42,N'Anne Frank'),(43,N'Rabindranath Tagore'),(44,N'Swami Vivekananda'),
 (45,N'A. P. J. Abdul Kalam'),(46,N'Thiruvalluvar'),(47,N'Avvaiyar'),(48,N'Subramania Bharati'),(49,N'Bhagat Singh'),
 (50,N'Sarojini Naidu'),(51,N'Kabir'),(52,N'Chanakya'),(53,N'Rani Lakshmibai'),(54,N'Jawaharlal Nehru'),
 (55,N'Fyodor Dostoevsky'),(56,N'Leo Tolstoy'),(57,N'Franz Kafka'),(58,N'Friedrich Nietzsche'),(59,N'Voltaire'),
 (60,N'Victor Hugo'),(61,N'Antoine de Saint-Exupery'),(62,N'Paulo Coelho'),(63,N'Haruki Murakami'),(64,N'Gabriel Garcia Marquez'),
 (65,N'Toni Morrison'),(66,N'Chinua Achebe'),(67,N'Oprah Winfrey'),(68,N'Malala Yousafzai'),(69,N'Rosa Parks'),
 (70,N'Amelia Earhart'),(71,N'Marie Curie'),(72,N'Isaac Newton'),(73,N'Galileo Galilei'),(74,N'Carl Sagan'),
 (75,N'Stephen Hawking'),(76,N'Richard Feynman'),(77,N'Ada Lovelace'),(78,N'Alan Turing'),(79,N'Grace Hopper');

DECLARE @Categories TABLE (Idx INT PRIMARY KEY, Name NVARCHAR(50) NOT NULL);
INSERT @Categories VALUES (0,N'Life'),(1,N'Wisdom'),(2,N'Humor'),(3,N'Love'),(4,N'Success'),
 (5,N'Courage'),(6,N'Friendship'),(7,N'Happiness'),(8,N'Education'),(9,N'Leadership');

DECLARE @Openers TABLE (Idx INT PRIMARY KEY, S NVARCHAR(100) NOT NULL);
INSERT @Openers VALUES (0,N'The secret of getting ahead is'),(1,N'Real wisdom begins when you stop'),(2,N'Nothing great was ever achieved without'),
 (3,N'The only way to do great work is'),(4,N'It is not the mountain we conquer but'),(5,N'Happiness is not something ready made, it comes from'),
 (6,N'The journey of a thousand miles starts with'),(7,N'We are what we repeatedly do, so excellence is');
DECLARE @Middles TABLE (Idx INT PRIMARY KEY, S NVARCHAR(100) NOT NULL);
INSERT @Middles VALUES (0,N'getting started and refusing to quit when'),(1,N'asking better questions even when'),(2,N'listening carefully to people when'),
 (3,N'learning something new every day, because'),(4,N'being kind to others, especially when'),(5,N'working steadily on small things while'),
 (6,N'forgiving yourself quickly, since'),(7,N'sharing what you know, even if');
DECLARE @Closers TABLE (Idx INT PRIMARY KEY, S NVARCHAR(100) NOT NULL);
INSERT @Closers VALUES (0,N'nobody is watching.'),(1,N'the road ahead looks uncertain.'),(2,N'the results are slow to arrive.'),
 (3,N'others doubt that it matters.'),(4,N'it would be easier to stop.'),(5,N'the day has been long.'),
 (6,N'the task feels too big.'),(7,N'time seems to be running out.');

DECLARE @M BIGINT = 4294967296, @P1 BIGINT = 2654435761, @P2 BIGINT = 2246822519, @P3 BIGINT = 3266489917, @P4 BIGINT = 668265263, @P5 BIGINT = 374761393;
-- Cheap deterministic hash: multiply by a prime, xor-shift, multiply again, keep 32 bits.
-- A different prime per column gives independent-looking values; the same Id always gives the same value.
;WITH n AS
(
    SELECT TOP (100000) CAST(ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS BIGINT) AS Id
    FROM sys.all_columns AS a CROSS JOIN sys.all_columns AS b
),
h AS
(
    SELECT n.Id,
        (((n.Id * @P1) % @M) ^ (((n.Id * @P1) % @M) / 65536)) * 40503 % @M AS h1,
        (((n.Id * @P2) % @M) ^ (((n.Id * @P2) % @M) / 65536)) * 40503 % @M AS h2,
        (((n.Id * @P3) % @M) ^ (((n.Id * @P3) % @M) / 65536)) * 40503 % @M AS h3,
        (((n.Id * @P4) % @M) ^ (((n.Id * @P4) % @M) / 65536)) * 40503 % @M AS h4,
        (((n.Id * @P5) % @M) ^ (((n.Id * @P5) % @M) / 65536)) * 40503 % @M AS h5
    FROM n
),
u AS
(
    SELECT Id,
        h1 / CAST(@M AS FLOAT) AS u1, h2 / CAST(@M AS FLOAT) AS u2, h3 / CAST(@M AS FLOAT) AS u3,
        h4 / CAST(@M AS FLOAT) AS u4, h5 / CAST(@M AS FLOAT) AS u5, h1, h2, h3, h4, h5
    FROM h
)
INSERT dbo.Quotes (Id, Author, [Text], Category, CreatedAt, IsDeleted)
SELECT
    CAST(u.Id AS INT),
    a.Name,
    CONCAT(o.S, N' ', m.S, N' ', c.S, N' (#', u.Id, N')'),
    cat.Name,
    DATEADD(SECOND, CAST(u.h4 % 86400 AS INT),
            DATEADD(DAY, CAST(FLOOR(4000 * SQRT(u.Id / 100000.0)) AS INT), CAST('2016-01-01' AS DATETIME2(0)))),
    CASE WHEN u.u5 < 0.02 THEN 1 ELSE 0 END
FROM u
JOIN #Authors AS a
  ON a.Idx = CASE WHEN u.u1 < 0.95 THEN CAST(FLOOR(40 * POWER(u.u2, 2)) AS INT)
                  ELSE 40 + CAST(FLOOR(40 * u.u2) AS INT) END
JOIN @Categories AS cat ON cat.Idx = CAST(FLOOR(10 * POWER(u.u3, 1.5)) AS INT)
JOIN @Openers    AS o   ON o.Idx   = CAST(u.h3 % 8 AS INT)
JOIN @Middles    AS m   ON m.Idx   = CAST((u.h4 / 8) % 8 AS INT)
JOIN @Closers    AS c   ON c.Idx   = CAST((u.h5 / 64) % 8 AS INT);
GO
-- Verification: exactly 100,000 rows or the script fails.
DECLARE @rows INT = (SELECT COUNT(*) FROM dbo.Quotes);
IF @rows <> 100000 THROW 50002, 'Row count is not exactly 100000.', 1;
SELECT COUNT(*) AS RowCount_, COUNT(DISTINCT Id) AS DistinctIds, MIN(Id) AS MinId, MAX(Id) AS MaxId,
       MIN(CreatedAt) AS MinCreatedAt, MAX(CreatedAt) AS MaxCreatedAt,
       COUNT(DISTINCT Author) AS DistinctAuthors, SUM(CAST(IsDeleted AS INT)) AS DeletedRows
FROM dbo.Quotes;
-- Author skew: top 5 and bottom 5 by row count (the bottom ones are the "selective" lookups).
SELECT TOP (5) Author, COUNT(*) AS Rows_ FROM dbo.Quotes GROUP BY Author ORDER BY COUNT(*) DESC;
SELECT TOP (5) Author, COUNT(*) AS Rows_ FROM dbo.Quotes GROUP BY Author ORDER BY COUNT(*) ASC;
-- CreatedAt growth: rows per year.
SELECT YEAR(CreatedAt) AS Yr, COUNT(*) AS Rows_ FROM dbo.Quotes GROUP BY YEAR(CreatedAt) ORDER BY Yr;
GO

-- ---- starting indexes ----
CREATE UNIQUE CLUSTERED INDEX CIX_Quotes_Id ON dbo.Quotes (Id);
CREATE NONCLUSTERED INDEX IX_Quotes_Author ON dbo.Quotes (Author);
GO
SELECT i.index_id, i.type_desc, i.name, i.is_unique FROM sys.indexes AS i
WHERE i.object_id = OBJECT_ID(N'dbo.Quotes') ORDER BY i.index_id;
GO
