-- Push: one phone / browser shows pushes of ONE school only (the school that signed in last).
-- Nothing is deleted. Old rows are only switched off (IsActive = 0) and come back on their own when that user signs in again.
-- Run STEP 1 first (read only). Run STEP 2 yourself on the live Edu database when you are happy with it.

-- STEP 1 (read only): tokens / browsers that are active for more than one school
SELECT TokenHash, COUNT(DISTINCT SchoolID) AS Schools, COUNT(*) AS Rows_,
       STRING_AGG(CONCAT(SchoolID, '/', UserType, '/', LastSeen), ' | ') AS Detail
FROM dbo.Hybrid_Push_Fcm WHERE IsActive = 1
GROUP BY TokenHash HAVING COUNT(DISTINCT SchoolID) > 1;

SELECT EndpointHash, COUNT(DISTINCT SchoolID) AS Schools, COUNT(*) AS Rows_
FROM dbo.Hybrid_Push_Subscription WHERE IsActive = 1
GROUP BY EndpointHash HAVING COUNT(DISTINCT SchoolID) > 1;

-- STEP 2 (writes): keep only the school with the newest LastSeen active on each shared token / browser
;WITH x AS (
    SELECT FcmID, SchoolID, LastSeen,
           FIRST_VALUE(SchoolID) OVER (PARTITION BY TokenHash ORDER BY LastSeen DESC, FcmID DESC) AS KeepSchool
    FROM dbo.Hybrid_Push_Fcm WHERE IsActive = 1)
UPDATE f SET IsActive = 0, LastError = N'other school signed in'
FROM dbo.Hybrid_Push_Fcm AS f INNER JOIN x ON x.FcmID = f.FcmID
WHERE x.SchoolID <> x.KeepSchool;

;WITH y AS (
    SELECT SubscriptionID, SchoolID, LastSeen,
           FIRST_VALUE(SchoolID) OVER (PARTITION BY EndpointHash ORDER BY LastSeen DESC, SubscriptionID DESC) AS KeepSchool
    FROM dbo.Hybrid_Push_Subscription WHERE IsActive = 1)
UPDATE s SET IsActive = 0, LastError = N'other school signed in'
FROM dbo.Hybrid_Push_Subscription AS s INNER JOIN y ON y.SubscriptionID = s.SubscriptionID
WHERE y.SchoolID <> y.KeepSchool;