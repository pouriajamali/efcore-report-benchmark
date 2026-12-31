SET NOCOUNT ON;
CREATE TABLE dbo.Sales (
    Id int NOT NULL PRIMARY KEY,
    CustomerId int NOT NULL,
    AmountMinor bigint NOT NULL,
    Paid bit NOT NULL
);

-- First 100 customers get 9,000 sales each, next 10,000 get 10 each.
WITH digit(n) AS (SELECT * FROM (VALUES(0),(1),(2),(3),(4),(5),(6),(7),(8),(9)) t(n)),
numbers(i) AS (
    SELECT a.n + 10*b.n + 100*c.n + 1000*d.n + 10000*e.n + 100000*f.n
    FROM digit a CROSS JOIN digit b CROSS JOIN digit c
    CROSS JOIN digit d CROSS JOIN digit e CROSS JOIN digit f
)
INSERT dbo.Sales WITH (TABLOCK) (Id, CustomerId, AmountMinor, Paid)
SELECT i+1,
       CASE WHEN i<900000 THEN 1+i/9000 ELSE 101+(i-900000)/10 END,
       100 + (37*i + 17) % 1000000,
       CASE WHEN i%10=0 THEN 0 ELSE 1 END
FROM numbers;
CREATE INDEX IX_Sales_Customer_Paid ON dbo.Sales(CustomerId,Paid) INCLUDE(AmountMinor);
UPDATE STATISTICS dbo.Sales WITH FULLSCAN;
