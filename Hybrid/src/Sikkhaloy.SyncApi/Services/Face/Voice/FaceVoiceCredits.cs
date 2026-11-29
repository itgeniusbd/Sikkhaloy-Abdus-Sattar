using System.Data;
using Microsoft.Data.SqlClient;

namespace Sikkhaloy.SyncApi.Services.Face.Voice;

/// <summary>
/// The arithmetic of paying for ElevenLabs voice with AI credits. Credits are whole numbers, a line costs a fraction of one, so the part that is not a whole credit yet
/// is kept per school as "milli credits" (1000 = one credit, column AI_School_Wallet.VoiceCarryMilli) and added to the next line: 20 characters at 75 credits per 1000
/// characters are 1.5 credits: 1 is deducted and 0.5 is carried to the next line; the fraction is not lost or rounded up each time.
/// </summary>
public static class FaceVoiceCreditMath
{
    public const int Milli = 1000;

    /// <summary>Milli credits of <paramref name="chars"/> characters (rounded up to the next milli credit).</summary>
    public static long MilliCredits(int chars, decimal creditsPer1000) =>
        chars <= 0 || creditsPer1000 <= 0 ? 0 : (long)Math.Ceiling(chars * creditsPer1000);

    /// <summary>Whole credits that fall due when <paramref name="milli"/> is added to the carried part.</summary>
    public static long WholeCredits(long carryMilli, long milli) => (Math.Max(0, carryMilli) + Math.Max(0, milli)) / Milli;

    /// <summary>The part that stays carried (0 - 999).</summary>
    public static int NewCarry(long carryMilli, long milli) => (int)((Math.Max(0, carryMilli) + Math.Max(0, milli)) % Milli);

    /// <summary>The school may have this line made with ElevenLabs: it has credits left AND they cover the whole credits this line brings due.</summary>
    public static bool CanAfford(int balance, long carryMilli, long milli) => balance > 0 && WholeCredits(carryMilli, milli) <= balance;

    /// <summary>Credits really deducted: never more than the balance, so it can never go below zero.</summary>
    public static int Take(int balance, long carryMilli, long milli) => (int)Math.Min(Math.Max(0, balance), WholeCredits(carryMilli, milli));

    /// <summary>About how many more characters the balance pays for.</summary>
    public static int CharsLeft(int balance, int carryMilli, decimal creditsPer1000)
    {
        if (creditsPer1000 <= 0)
            return int.MaxValue;
        var milli = Math.Max(0L, (long)Math.Max(0, balance) * Milli - Math.Max(0, carryMilli));
        return (int)Math.Min(int.MaxValue, Math.Floor(milli / creditsPer1000));
    }
}

/// <summary>Bought AI credits of a school and its carried part. <see cref="Ready"/> false = the tables / columns are not there (migration not run).</summary>
public sealed record FaceVoiceCreditState(bool Ready, int Balance, int CarryMilli)
{
    public static readonly FaceVoiceCreditState NotReady = new(false, 0, 0);
}

/// <summary>Result of one charge. <see cref="Code"/>: ok | short (the balance was lower than due: everything left was taken, never below zero) | duplicate (already charged) | nowallet | notready | error.</summary>
public sealed record FaceVoiceChargeResult(bool Charged, int Credits, int BalanceAfter, string Code);

/// <summary>Reads and charges the school's AI credits for ElevenLabs voice.</summary>
/// <summary>The ElevenLabs rate in force: AI credits per 1000 characters of new text, and the balance below which the pages warn.</summary>
public sealed record FaceVoiceRate(decimal PerThousand, int LowCredits);

public interface IFaceVoiceCredits
{
    Task<FaceVoiceCreditState> StateAsync(int schoolId, CancellationToken ct);

    /// <summary>
    /// The rate the platform owner set on the Authority page (dbo.AI_Billing_Settings.VoiceCreditsPer1000 / VoiceLowCredits, AI_Voice_Rate_Setting.sql), read at most once a minute.
    /// The two fallbacks (the server file FaceVoice:ElevenLabs:CreditsPer1000Chars / LowCredits, else 75 / 100) are used when the columns or the row are missing.
    /// </summary>
    Task<FaceVoiceRate> RateAsync(decimal fallbackPer1000, int fallbackLow, CancellationToken ct) => Task.FromResult(new FaceVoiceRate(fallbackPer1000, fallbackLow));

    /// <summary>
    /// Deducts the credits of <paramref name="chars"/> new characters. <paramref name="requestId"/> is the idempotency key of this ONE provider call: the same key is never
    /// charged twice (a retry after a lost answer is safe).
    /// </summary>
    Task<FaceVoiceChargeResult> ChargeAsync(int schoolId, int chars, decimal creditsPer1000, string source, string cacheKey, string requestId, CancellationToken ct);
}

/// <summary>
/// SQL implementation on the existing AI credit wallet (dbo.AI_School_Wallet) and ledger (dbo.AI_Credit_Ledger, EntryType 'VoiceConsume': not counted by the AI margin report,
/// which only sums 'Consume' / 'Refund'). The wallet row is locked (UPDLOCK, HOLDLOCK) inside a transaction, so two lines made at the same time cannot both spend the same credit;
/// PaidBalance has a CHECK (>= 0) and the deduction is capped at the balance.
/// </summary>
public sealed class FaceVoiceCredits : IFaceVoiceCredits
{
    private static volatile bool _schemaReady;

    private readonly EduConnectionFactory _connections;
    private readonly ILogger<FaceVoiceCredits>? _log;

    public FaceVoiceCredits(EduConnectionFactory connections, ILogger<FaceVoiceCredits>? log = null)
    {
        _connections = connections;
        _log = log;
    }

    private static readonly TimeSpan RateTtl = TimeSpan.FromMinutes(1);
    private static readonly object RateLock = new();
    private static (DateTime Until, decimal? Per, int? Low) _rate;

    /// <summary>The Authority page saved a new rate: the next voice line reads it from the database again.</summary>
    public static void InvalidateRate()
    {
        lock (RateLock)
            _rate = default;
    }

    public async Task<FaceVoiceRate> RateAsync(decimal fallbackPer1000, int fallbackLow, CancellationToken ct)
    {
        (DateTime Until, decimal? Per, int? Low) cached;
        lock (RateLock)
            cached = _rate;
        if (cached.Until <= DateTime.UtcNow)
        {
            decimal? per = null;
            int? low = null;
            try
            {
                await using var con = _connections.Create();
                await con.OpenAsync(ct);
                await using var cmd = new SqlCommand("""
IF OBJECT_ID(N'dbo.AI_Billing_Settings', N'U') IS NULL
   OR COL_LENGTH(N'dbo.AI_Billing_Settings', N'VoiceCreditsPer1000') IS NULL OR COL_LENGTH(N'dbo.AI_Billing_Settings', N'VoiceLowCredits') IS NULL
    SELECT CAST(NULL AS DECIMAL(10,2)) AS Per, CAST(NULL AS INT) AS Low;
ELSE
    EXEC sys.sp_executesql N'SELECT TOP (1) VoiceCreditsPer1000 AS Per, VoiceLowCredits AS Low FROM dbo.AI_Billing_Settings WHERE SettingsID = 1';
""", con);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                if (await r.ReadAsync(ct))
                {
                    if (!r.IsDBNull(0) && r.GetDecimal(0) is > 0 and <= 10000m)
                        per = r.GetDecimal(0);
                    if (!r.IsDBNull(1) && r.GetInt32(1) is > 0 and <= 1_000_000)
                        low = r.GetInt32(1);
                }
            }
            catch (Exception ex) when (ex is SqlException or InvalidOperationException)
            {
                _log?.LogWarning(ex, "Face voice credits: the rate setting could not be read (the server file / default is used for a minute).");
            }
            cached = (DateTime.UtcNow + RateTtl, per, low);
            lock (RateLock)
                _rate = cached;
        }
        return new FaceVoiceRate(cached.Per ?? fallbackPer1000, cached.Low ?? fallbackLow);
    }

    private static async Task<bool> SchemaReadyAsync(SqlConnection con, CancellationToken ct)
    {
        if (_schemaReady)
            return true;
        await using var cmd = new SqlCommand("""
SELECT CASE WHEN OBJECT_ID(N'dbo.AI_School_Wallet', N'U') IS NOT NULL AND OBJECT_ID(N'dbo.AI_Credit_Ledger', N'U') IS NOT NULL
             AND COL_LENGTH(N'dbo.AI_School_Wallet', N'VoiceCarryMilli') IS NOT NULL
             AND COL_LENGTH(N'dbo.AI_Credit_Ledger', N'VoiceKey') IS NOT NULL
             AND COL_LENGTH(N'dbo.AI_Credit_Ledger', N'VoiceChars') IS NOT NULL
             AND COL_LENGTH(N'dbo.AI_Credit_Ledger', N'VoiceSource') IS NOT NULL
            THEN 1 ELSE 0 END
""", con);
        _schemaReady = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
        return _schemaReady;
    }

    public async Task<FaceVoiceCreditState> StateAsync(int schoolId, CancellationToken ct)
    {
        if (schoolId <= 0)
            return FaceVoiceCreditState.NotReady;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            if (!await SchemaReadyAsync(con, ct))
                return FaceVoiceCreditState.NotReady;
            await using var cmd = new SqlCommand("SELECT PaidBalance, VoiceCarryMilli FROM dbo.AI_School_Wallet WHERE SchoolID = @SchoolID", con);
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
            await using var r = await cmd.ExecuteReaderAsync(ct);
            return await r.ReadAsync(ct) ? new FaceVoiceCreditState(true, Math.Max(0, r.GetInt32(0)), Math.Clamp(r.GetInt32(1), 0, FaceVoiceCreditMath.Milli - 1)) : new FaceVoiceCreditState(true, 0, 0);
        }
        catch (SqlException ex)
        {
            _log?.LogWarning(ex, "Face voice credits: the balance of school {SchoolID} could not be read.", schoolId);
            return FaceVoiceCreditState.NotReady;
        }
    }

    public async Task<FaceVoiceChargeResult> ChargeAsync(int schoolId, int chars, decimal creditsPer1000, string source, string cacheKey, string requestId, CancellationToken ct)
    {
        var milli = FaceVoiceCreditMath.MilliCredits(chars, creditsPer1000);
        if (schoolId <= 0 || milli <= 0)
            return new(false, 0, 0, "ok");
        var key = requestId.Length > 64 ? requestId[..64] : requestId;
        var src = source.Length > 12 ? source[..12] : source;
        var note = $"ElevenLabs voice ({src}) {chars} chars at {creditsPer1000:0.##} per 1000, line {(cacheKey.Length > 8 ? cacheKey[..8] : cacheKey)}";
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var con = _connections.Create();
                await con.OpenAsync(ct);
                if (!await SchemaReadyAsync(con, ct))
                    return new(false, 0, 0, "notready");
                await using var tx = (SqlTransaction)await con.BeginTransactionAsync(ct);
                await using var cmd = new SqlCommand("""
SET XACT_ABORT ON;
DECLARE @Paid INT, @Used INT, @Carry INT;
SELECT @Paid = PaidBalance, @Used = FreeUsed, @Carry = VoiceCarryMilli
FROM dbo.AI_School_Wallet WITH (UPDLOCK, ROWLOCK, HOLDLOCK)
WHERE SchoolID = @SchoolID;

IF @Paid IS NULL BEGIN SELECT 0 AS Code, 0 AS Taken, 0 AS Balance; RETURN; END;
IF EXISTS (SELECT 1 FROM dbo.AI_Credit_Ledger WITH (UPDLOCK, HOLDLOCK) WHERE SchoolID = @SchoolID AND VoiceKey = @Key)
BEGIN SELECT 4 AS Code, 0 AS Taken, @Paid AS Balance; RETURN; END;

DECLARE @Total BIGINT = CAST(@Carry AS BIGINT) + @Milli;
DECLARE @Whole BIGINT = @Total / 1000;
DECLARE @Take INT = CASE WHEN @Whole > @Paid THEN @Paid ELSE CAST(@Whole AS INT) END;
DECLARE @Code INT = CASE WHEN @Whole > @Paid THEN 3 ELSE 1 END;

UPDATE dbo.AI_School_Wallet
SET PaidBalance = @Paid - @Take, VoiceCarryMilli = CAST(@Total % 1000 AS INT), UpdatedAt = SYSDATETIME()
WHERE SchoolID = @SchoolID;

INSERT INTO dbo.AI_Credit_Ledger (SchoolID, EntryType, FreeDelta, PaidDelta, FreeUsedAfter, PaidBalanceAfter, Note, VoiceKey, VoiceChars, VoiceSource)
VALUES (@SchoolID, N'VoiceConsume', 0, -@Take, @Used, @Paid - @Take, @Note, @Key, @Chars, @Source);

SELECT @Code AS Code, @Take AS Taken, @Paid - @Take AS Balance;
""", con, tx);
                cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
                cmd.Parameters.Add("@Milli", SqlDbType.BigInt).Value = milli;
                cmd.Parameters.Add("@Chars", SqlDbType.Int).Value = chars;
                cmd.Parameters.Add("@Key", SqlDbType.NVarChar, 64).Value = key;
                cmd.Parameters.Add("@Source", SqlDbType.NVarChar, 12).Value = src;
                cmd.Parameters.Add("@Note", SqlDbType.NVarChar, 300).Value = note.Length > 300 ? note[..300] : note;
                int code, taken, balance;
                await using (var r = await cmd.ExecuteReaderAsync(ct))
                {
                    await r.ReadAsync(ct);
                    code = r.GetInt32(0);
                    taken = r.GetInt32(1);
                    balance = r.GetInt32(2);
                }
                await tx.CommitAsync(ct);
                return code switch
                {
                    1 => new(true, taken, balance, "ok"),
                    3 => new(true, taken, balance, "short"),
                    4 => new(false, 0, balance, "duplicate"),
                    _ => new(false, 0, 0, "nowallet")
                };
            }
            catch (SqlException ex) when (attempt < 3 && (ex.Number == 1205 || ex.Number == -2))
            {
                _log?.LogWarning("Face voice credits: charge of school {SchoolID} retried after SQL error {Number} (the same request id is never charged twice).", schoolId, ex.Number);
                await Task.Delay(120 * attempt, CancellationToken.None);
            }
            catch (SqlException ex)
            {
                _log?.LogError(ex, "Face voice credits: charging school {SchoolID} failed.", schoolId);
                return new(false, 0, 0, "error");
            }
        }
    }
}
