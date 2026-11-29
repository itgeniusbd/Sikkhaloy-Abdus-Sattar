/* ============================================================================
   Authority_Account_Lookup_Reset.sql
   ----------------------------------------------------------------------------
   PART 1 : Read-only lookup of the main Authority / Sub-Authority accounts.
            Never shows Password, PasswordSalt, PasswordAnswer or AST.Password.
   PART 2 : (optional) Set a NEW password for one account and unlock it.
            @Apply = 0  -> preview only, nothing is written (default)
            @Apply = 1  -> writes inside a transaction, self-checks, commits

   How the password is stored (same as SIKKHALOY V2 SqlMembershipProvider and
   Hybrid MembershipPasswordVerifier.Hash):
       PasswordFormat = 1 (Hashed)
       PasswordSalt   = Base64(16 random bytes)
       Password       = Base64( SHA1( saltBytes + UTF-16LE(password) ) )
   A password set by this script validates in Hybrid (/login) and in V2.

   Run on EduHybrid first, then on live Edu if needed.
   Do NOT save this file with a real password typed into it.
   ============================================================================ */
SET NOCOUNT ON;

/* ---------------------------- PART 1 : LOOKUP ---------------------------- */
SELECT
    u.UserName,
    r.RoleName,
    ai.Name                                   AS AuthorityName,
    ai.Phone,
    COALESCE(NULLIF(ai.Email, N''), m.Email)  AS Email,
    m.IsApproved,
    m.IsLockedOut,
    m.FailedPasswordAttemptCount,
    m.PasswordFormat,                         -- 1 = Hashed (expected)
    m.LastLoginDate                           AS LastLoginUtc,
    m.LastPasswordChangedDate                 AS LastPasswordChangedUtc,
    reg.RegistrationID,
    reg.Validation                            AS RegistrationValidation,
    CASE WHEN ai.AuthorityID IS NULL THEN 0 ELSE 1 END AS HasAuthorityInfo,
    CASE WHEN m.IsApproved = 1 AND ISNULL(m.IsLockedOut, 0) = 0
              AND reg.Validation = N'Valid' AND ai.AuthorityID IS NOT NULL
              AND m.PasswordFormat IN (0, 1)
         THEN N'OK' ELSE N'CHECK' END         AS HybridLoginReady
FROM dbo.aspnet_Users AS u
INNER JOIN dbo.aspnet_Applications AS a
        ON a.ApplicationId = u.ApplicationId AND a.LoweredApplicationName = N'/'
INNER JOIN dbo.aspnet_UsersInRoles AS ur ON ur.UserId = u.UserId
INNER JOIN dbo.aspnet_Roles AS r
        ON r.RoleId = ur.RoleId AND r.LoweredRoleName IN (N'authority', N'sub-authority')
INNER JOIN dbo.aspnet_Membership AS m ON m.UserId = u.UserId
LEFT  JOIN dbo.Registration AS reg ON reg.UserName = u.UserName
LEFT  JOIN dbo.Authority_Info AS ai ON ai.RegistrationID = reg.RegistrationID
ORDER BY CASE WHEN r.LoweredRoleName = N'authority' THEN 0 ELSE 1 END, u.UserName;
GO

/* ------------------------ PART 2 : PASSWORD RESET ------------------------ */
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @UserName      nvarchar(256) = N'<AUTHORITY_USERNAME>';  -- take it from PART 1
DECLARE @NewPassword   nvarchar(128) = N'<NEW_PASSWORD>';         -- 8..30 chars, keep the N prefix
DECLARE @Unlock        bit = 1;  -- 1 = clear lock-out and failed attempts, set IsApproved = 1
DECLARE @SyncAstTable  bit = 0;  -- 1 = also copy the plain password into legacy dbo.AST (the app does this). Default off.
DECLARE @Apply         bit = 0;  -- 0 = preview only (nothing written), 1 = write

DECLARE @UserId uniqueidentifier, @RoleName nvarchar(256), @OldFormat int,
        @IsApproved bit, @IsLockedOut bit, @RegistrationID int, @Validation nvarchar(50),
        @HasAuthorityInfo bit;

IF @UserName LIKE N'<%>' OR @NewPassword LIKE N'<%>'
BEGIN
    RAISERROR(N'Set @UserName and @NewPassword first (replace the <...> placeholders).', 16, 1);
    RETURN;
END;

IF LEN(@NewPassword) < 8 OR LEN(@NewPassword) > 30 OR @NewPassword <> LTRIM(RTRIM(@NewPassword))
BEGIN
    RAISERROR(N'@NewPassword must be 8-30 characters with no leading/trailing spaces (same rule as the app).', 16, 1);
    RETURN;
END;

SELECT TOP (1)
       @UserId      = u.UserId,
       @OldFormat   = m.PasswordFormat,
       @IsApproved  = m.IsApproved,
       @IsLockedOut = m.IsLockedOut
FROM dbo.aspnet_Users AS u
INNER JOIN dbo.aspnet_Applications AS a
        ON a.ApplicationId = u.ApplicationId AND a.LoweredApplicationName = N'/'
INNER JOIN dbo.aspnet_Membership AS m ON m.UserId = u.UserId
WHERE u.LoweredUserName = LOWER(LTRIM(RTRIM(@UserName)));

IF @UserId IS NULL
BEGIN
    RAISERROR(N'User not found in aspnet_Users/aspnet_Membership (application "/").', 16, 1);
    RETURN;
END;

SELECT TOP (1) @RoleName = r.RoleName
FROM dbo.aspnet_UsersInRoles AS ur
INNER JOIN dbo.aspnet_Roles AS r ON r.RoleId = ur.RoleId
WHERE ur.UserId = @UserId AND r.LoweredRoleName IN (N'authority', N'sub-authority')
ORDER BY CASE WHEN r.LoweredRoleName = N'authority' THEN 0 ELSE 1 END;

IF @RoleName IS NULL
BEGIN
    RAISERROR(N'This user is not in the Authority or Sub-Authority role. Nothing done.', 16, 1);
    RETURN;
END;

SELECT TOP (1) @RegistrationID = reg.RegistrationID, @Validation = reg.Validation,
       @HasAuthorityInfo = CASE WHEN ai.AuthorityID IS NULL THEN 0 ELSE 1 END
FROM dbo.Registration AS reg
LEFT JOIN dbo.Authority_Info AS ai ON ai.RegistrationID = reg.RegistrationID
WHERE reg.UserName = LTRIM(RTRIM(@UserName))
ORDER BY CASE WHEN ai.AuthorityID IS NULL THEN 1 ELSE 0 END, reg.RegistrationID;

/* Build the new salt + hash exactly like MembershipPasswordVerifier.Hash */
DECLARE @SaltBin varbinary(16) = CRYPT_GEN_RANDOM(16);
DECLARE @HashBin varbinary(20) = HASHBYTES('SHA1', @SaltBin + CAST(@NewPassword AS varbinary(256)));
DECLARE @SaltB64 nvarchar(128) =
        CAST(N'' AS xml).value('xs:base64Binary(sql:variable("@SaltBin"))', 'nvarchar(128)');
DECLARE @HashB64 nvarchar(128) =
        CAST(N'' AS xml).value('xs:base64Binary(sql:variable("@HashBin"))', 'nvarchar(128)');

/* Preview (no password, salt or hash values are shown) */
SELECT  @UserName                                   AS UserName,
        @RoleName                                   AS RoleName,
        @OldFormat                                  AS CurrentPasswordFormat,
        1                                           AS NewPasswordFormat,
        @IsApproved                                 AS IsApprovedNow,
        @IsLockedOut                                AS IsLockedOutNow,
        CASE WHEN @Unlock = 1 THEN N'will unlock + approve' ELSE N'unchanged' END AS LockAction,
        @RegistrationID                             AS RegistrationID,
        @Validation                                 AS RegistrationValidation,
        @HasAuthorityInfo                           AS HasAuthorityInfo,
        CASE WHEN @SyncAstTable = 1 THEN N'dbo.AST will be updated' ELSE N'dbo.AST not touched' END AS AstAction,
        CASE WHEN @Apply = 1 THEN N'APPLY' ELSE N'PREVIEW ONLY - nothing written' END AS Mode;

IF ISNULL(@Validation, N'') <> N'Valid' OR ISNULL(@HasAuthorityInfo, 0) = 0
    PRINT N'WARNING: Hybrid authority login also needs Registration.Validation = ''Valid'' and an Authority_Info row. This script does not change those.';

IF @Apply = 0
BEGIN
    PRINT N'Preview only. Set @Apply = 1 and run PART 2 again to write.';
    RETURN;
END;

BEGIN TRY
    BEGIN TRANSACTION;

    UPDATE dbo.aspnet_Membership
    SET Password                = @HashB64,
        PasswordSalt            = @SaltB64,
        PasswordFormat          = 1,
        LastPasswordChangedDate = GETUTCDATE(),
        IsLockedOut                      = CASE WHEN @Unlock = 1 THEN 0 ELSE IsLockedOut END,
        IsApproved                       = CASE WHEN @Unlock = 1 THEN 1 ELSE IsApproved END,
        FailedPasswordAttemptCount       = CASE WHEN @Unlock = 1 THEN 0 ELSE FailedPasswordAttemptCount END,
        FailedPasswordAnswerAttemptCount = CASE WHEN @Unlock = 1 THEN 0 ELSE FailedPasswordAnswerAttemptCount END
    WHERE UserId = @UserId;

    IF @@ROWCOUNT <> 1
        THROW 50001, N'Expected to update exactly 1 aspnet_Membership row. Rolled back.', 1;

    /* Self-check: re-read the stored salt and recompute the hash the way login does */
    DECLARE @StoredSalt nvarchar(128), @StoredHash nvarchar(128);
    SELECT @StoredSalt = PasswordSalt, @StoredHash = Password
    FROM dbo.aspnet_Membership WHERE UserId = @UserId;

    DECLARE @StoredSaltBin varbinary(16) =
            CAST(N'' AS xml).value('xs:base64Binary(sql:variable("@StoredSalt"))', 'varbinary(16)');
    DECLARE @CheckBin varbinary(20) =
            HASHBYTES('SHA1', @StoredSaltBin + CAST(@NewPassword AS varbinary(256)));
    DECLARE @CheckB64 nvarchar(128) =
            CAST(N'' AS xml).value('xs:base64Binary(sql:variable("@CheckBin"))', 'nvarchar(128)');

    IF @CheckB64 IS NULL OR @CheckB64 <> @StoredHash
        THROW 50002, N'Self-check failed: new hash does not verify. Rolled back.', 1;

    IF @SyncAstTable = 1 AND @RegistrationID IS NOT NULL AND OBJECT_ID(N'dbo.AST', N'U') IS NOT NULL
        UPDATE dbo.AST SET Password = @NewPassword WHERE RegistrationID = @RegistrationID;

    COMMIT TRANSACTION;
    PRINT N'Done: password changed and self-check passed for ' + @UserName + N'.';
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    DECLARE @Err nvarchar(4000) = ERROR_MESSAGE();
    RAISERROR(N'Rolled back: %s', 16, 1, @Err);
END CATCH;
GO
