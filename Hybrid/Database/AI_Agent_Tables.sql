/*
    Sikkhaloy Hybrid - AI assistant (Phase 1): billing, model catalog, pending actions, audit.
    Plan: Hybrid/docs/AI-Agent-Plan.md (sections 3.7, 4.9, 4.11).

    - Idempotent: every object is created only when missing; safe to run more than once.
    - Run on the database the SyncApi uses (ConnectionStrings:EduHybrid, else Edu).
    - Run order: 1) AI_Agent_Tables.sql  2) AI_Agent_Seed.sql  3) AI_Agent_Update_Credits.sql (@Apply = 0 preview, then 1)
    - Credits v2: every message = 1 credit, actions 2-5 credits in total (ToolWeightsJson tier map), 20 free credits
      a month, custom purchase at PricePerCredit (min MinPurchaseCredits). Older installs get the new columns and
      values from AI_Agent_Update_Credits.sql.
    - No existing table is altered. Nothing here is executed automatically by the app.
*/
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

/* ---------- Model catalog (DB-driven; API keys are NEVER stored here, only the provider name) ---------- */
IF OBJECT_ID(N'dbo.AI_Model', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AI_Model
    (
        ModelID              INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_AI_Model PRIMARY KEY,
        Provider             NVARCHAR(20)  NOT NULL,                 -- Google / OpenAI / Anthropic
        ProviderModelId      NVARCHAR(100) NOT NULL,                 -- e.g. gemini-3.1-flash-lite
        DisplayNameBn        NVARCHAR(100) NOT NULL,
        DisplayNameEn        NVARCHAR(100) NOT NULL,
        DescriptionBn        NVARCHAR(300) NULL,
        Tier                 NVARCHAR(20)  NOT NULL,                 -- Basic / Smart / SmartPlus / Pro
        TierLabelBn          NVARCHAR(30)  NOT NULL,
        Multiplier           INT NOT NULL CONSTRAINT DF_AI_Model_Multiplier DEFAULT (1),
        TaskWeightsJson      NVARCHAR(500) NULL,                     -- per-model weights, e.g. {"ocr_marks":2}
        SupportsVision       BIT NOT NULL CONSTRAINT DF_AI_Model_Vision DEFAULT (0),
        SupportsAudio        BIT NOT NULL CONSTRAINT DF_AI_Model_Audio DEFAULT (0),
        CostInputPer1M       DECIMAL(10,4) NOT NULL CONSTRAINT DF_AI_Model_CostIn DEFAULT (0),   -- USD
        CostOutputPer1M      DECIMAL(10,4) NOT NULL CONSTRAINT DF_AI_Model_CostOut DEFAULT (0),  -- USD
        NextCostInputPer1M   DECIMAL(10,4) NULL,
        NextCostOutputPer1M  DECIMAL(10,4) NULL,
        NextCostFrom         DATE NULL,
        CostVerifiedAt       DATE NULL,
        Status               NVARCHAR(20) NOT NULL CONSTRAINT DF_AI_Model_Status DEFAULT (N'Active'), -- Active / Deprecated / Retired / ProviderError
        DeprecatedAfter      DATE NULL,
        FallbackModelID      INT NULL CONSTRAINT FK_AI_Model_Fallback REFERENCES dbo.AI_Model (ModelID),
        IsEnabled            BIT NOT NULL CONSTRAINT DF_AI_Model_Enabled DEFAULT (0),
        SortOrder            INT NOT NULL CONSTRAINT DF_AI_Model_Sort DEFAULT (0),
        UpdatedBy            INT NULL,
        UpdatedAt            DATETIME2 NOT NULL CONSTRAINT DF_AI_Model_UpdatedAt DEFAULT (SYSDATETIME()),
        CONSTRAINT CK_AI_Model_Multiplier CHECK (Multiplier >= 1)
    );
    CREATE UNIQUE INDEX UX_AI_Model_Provider ON dbo.AI_Model (Provider, ProviderModelId);
END
GO

/* ---------- Global settings (single row, SettingsID = 1) ---------- */
IF OBJECT_ID(N'dbo.AI_Billing_Settings', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AI_Billing_Settings
    (
        SettingsID                  INT NOT NULL CONSTRAINT PK_AI_Billing_Settings PRIMARY KEY
                                        CONSTRAINT DF_AI_Billing_Settings_ID DEFAULT (1),
        DefaultMonthlyFreeQuota     INT NOT NULL CONSTRAINT DF_AI_BS_Quota DEFAULT (20),
        LowBalancePercent           INT NOT NULL CONSTRAINT DF_AI_BS_LowPct DEFAULT (80),
        MaxFreeTurnsPerAction       INT NOT NULL CONSTRAINT DF_AI_BS_FreeTurns DEFAULT (10),        -- unused since credits v2 (every message is charged)
        -- action tiers: total credits per task (answer = every message); must match Sikkhaloy.Shared.Agent.AgentActionTiers
        ToolWeightsJson             NVARCHAR(1000) NOT NULL CONSTRAINT DF_AI_BS_Weights DEFAULT (N'{"answer":1,"notice":2,"homework":2,"fee":2,"exam_name":2,"receipt_print":2,"setting":2,"page_action":2,"sms":3,"marks_distribution":3,"admit_card":3,"seat_plan":3,"collect_paper":3,"result_card":3,"marks":4,"routine":4,"exam_routine":4,"routine_photo":4,"exam_routine_photo":4,"ocr_marks":5,"result_publish":5}'),
        IsEnabled                   BIT NOT NULL CONSTRAINT DF_AI_BS_Enabled DEFAULT (1),
        DefaultModelID              INT NULL CONSTRAINT FK_AI_BS_Model REFERENCES dbo.AI_Model (ModelID),
        UsdToBdt                    DECIMAL(10,4) NOT NULL CONSTRAINT DF_AI_BS_Usd DEFAULT (123.20),
        AvgInputTokens              INT NOT NULL CONSTRAINT DF_AI_BS_AvgIn DEFAULT (8000),
        AvgOutputTokens             INT NOT NULL CONSTRAINT DF_AI_BS_AvgOut DEFAULT (800),
        OcrInputTokens              INT NOT NULL CONSTRAINT DF_AI_BS_OcrIn DEFAULT (4000),
        OcrOutputTokens             INT NOT NULL CONSTRAINT DF_AI_BS_OcrOut DEFAULT (1500),
        MinMarginWarnPercent        INT NOT NULL CONSTRAINT DF_AI_BS_Margin DEFAULT (20),
        DeprecationNoticeDays       INT NOT NULL CONSTRAINT DF_AI_BS_DepDays DEFAULT (14),
        GatewayFeePerThousand       DECIMAL(6,2) NOT NULL CONSTRAINT DF_AI_BS_Fee DEFAULT (19),     -- same 1.9% as SMS recharge, added on top for the buyer
        MaxRecipientsPerAction      INT NOT NULL CONSTRAINT DF_AI_BS_MaxRcp DEFAULT (500),
        DailyRecipientLimitPerUser  INT NOT NULL CONSTRAINT DF_AI_BS_DayRcp DEFAULT (2000),
        DailyWriteLimitPerUser      INT NOT NULL CONSTRAINT DF_AI_BS_DayWrite DEFAULT (50),
        DailyDraftLimitPerUser      INT NOT NULL CONSTRAINT DF_AI_BS_DayDraft DEFAULT (100),        -- free drafts/cancels abuse limit
        ChatPerMinuteLimit          INT NOT NULL CONSTRAINT DF_AI_BS_Min DEFAULT (15),
        ChatPerDayLimit             INT NOT NULL CONSTRAINT DF_AI_BS_Day DEFAULT (300),
        MaxToolRounds               INT NOT NULL CONSTRAINT DF_AI_BS_Rounds DEFAULT (5),
        MaxOutputTokens             INT NOT NULL CONSTRAINT DF_AI_BS_MaxOut DEFAULT (1024),
        PendingActionMinutes        INT NOT NULL CONSTRAINT DF_AI_BS_Pending DEFAULT (10),
        PricePerCredit              DECIMAL(10,2) NOT NULL CONSTRAINT DF_AI_BS_Price DEFAULT (1.00),   -- ৳ per purchased credit
        MinPurchaseCredits          INT NOT NULL CONSTRAINT DF_AI_BS_MinBuy DEFAULT (10),
        MaxPurchaseCredits          INT NOT NULL CONSTRAINT DF_AI_BS_MaxBuy DEFAULT (100000),
        UpdatedBy                   INT NULL,
        UpdatedAt                   DATETIME2 NOT NULL CONSTRAINT DF_AI_BS_UpdatedAt DEFAULT (SYSDATETIME()),
        CONSTRAINT CK_AI_Billing_Settings_One CHECK (SettingsID = 1),
        CONSTRAINT CK_AI_Billing_Settings_Quota CHECK (DefaultMonthlyFreeQuota >= 0),
        CONSTRAINT CK_AI_BS_Price CHECK (PricePerCredit > 0),
        CONSTRAINT CK_AI_BS_Buy CHECK (MinPurchaseCredits >= 1 AND MaxPurchaseCredits >= MinPurchaseCredits)
    );
END
GO

/* ---------- Packs (prepaid credit packs, like SMS balance) ---------- */
IF OBJECT_ID(N'dbo.AI_Pack', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AI_Pack
    (
        PackID      INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_AI_Pack PRIMARY KEY,
        PackName    NVARCHAR(100) NOT NULL,
        Credits     INT NOT NULL,
        PriceBdt    DECIMAL(10,2) NOT NULL,
        IsActive    BIT NOT NULL CONSTRAINT DF_AI_Pack_Active DEFAULT (1),
        SortOrder   INT NOT NULL CONSTRAINT DF_AI_Pack_Sort DEFAULT (0),
        CreatedAt   DATETIME2 NOT NULL CONSTRAINT DF_AI_Pack_CreatedAt DEFAULT (SYSDATETIME()),
        UpdatedAt   DATETIME2 NULL,
        CONSTRAINT CK_AI_Pack_Credits CHECK (Credits > 0),
        CONSTRAINT CK_AI_Pack_Price CHECK (PriceBdt >= 0)
    );
END
GO

/* ---------- Per-school wallet (free quota resets lazily by Asia/Dhaka month; paid balance never expires) ---------- */
IF OBJECT_ID(N'dbo.AI_School_Wallet', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AI_School_Wallet
    (
        SchoolID           INT NOT NULL CONSTRAINT PK_AI_School_Wallet PRIMARY KEY,
        PeriodMonth        DATE NOT NULL,                                  -- 1st day of current month (Asia/Dhaka)
        FreeUsed           INT NOT NULL CONSTRAINT DF_AI_SW_FreeUsed DEFAULT (0),
        PaidBalance        INT NOT NULL CONSTRAINT DF_AI_SW_Paid DEFAULT (0),
        FreeQuotaOverride  INT NULL,                                       -- NULL = AI_Billing_Settings.DefaultMonthlyFreeQuota
        LastPackCredits    INT NULL,
        IsEnabled          BIT NOT NULL CONSTRAINT DF_AI_SW_Enabled DEFAULT (1),
        DefaultModelID     INT NULL CONSTRAINT FK_AI_SW_Model REFERENCES dbo.AI_Model (ModelID),
        OcrModelID         INT NULL CONSTRAINT FK_AI_SW_OcrModel REFERENCES dbo.AI_Model (ModelID),
        LowNotifiedAt      DATETIME2 NULL,
        ZeroNotifiedAt     DATETIME2 NULL,
        UpdatedAt          DATETIME2 NOT NULL CONSTRAINT DF_AI_SW_UpdatedAt DEFAULT (SYSDATETIME()),
        CONSTRAINT CK_AI_SW_FreeUsed CHECK (FreeUsed >= 0),
        CONSTRAINT CK_AI_SW_Paid CHECK (PaidBalance >= 0),
        CONSTRAINT CK_AI_SW_Override CHECK (FreeQuotaOverride IS NULL OR FreeQuotaOverride >= 0)
    );
END
GO

/* ---------- Pack purchases (ShurjoPay / Authority top-up / gift) ---------- */
IF OBJECT_ID(N'dbo.AI_Pack_Purchase', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AI_Pack_Purchase
    (
        PurchaseID      INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_AI_Pack_Purchase PRIMARY KEY,
        SchoolID        INT NOT NULL,
        PackID          INT NULL,
        Credits         INT NOT NULL,
        PriceBdt        DECIMAL(10,2) NOT NULL,                             -- price at purchase time
        GatewayFeeBdt   DECIMAL(10,2) NOT NULL CONSTRAINT DF_AI_PP_Fee DEFAULT (0),
        TotalBdt        DECIMAL(10,2) NOT NULL,
        Source          NVARCHAR(20) NOT NULL,                              -- ShurjoPay / Authority / Gift
        Status          NVARCHAR(20) NOT NULL,                              -- Pending / Paid / Failed / Unpaid
        OrderID         NVARCHAR(64) NULL,                                  -- our order id (AIPK_...)
        SP_OrderID      NVARCHAR(64) NULL,                                  -- ShurjoPay order id
        InvoiceID       INT NULL,                                           -- AAP_Invoice
        RegistrationID  INT NULL,
        Note            NVARCHAR(300) NULL,
        CreatedAt       DATETIME2 NOT NULL CONSTRAINT DF_AI_PP_CreatedAt DEFAULT (SYSDATETIME()),
        PaidAt          DATETIME2 NULL,
        CONSTRAINT CK_AI_PP_Credits CHECK (Credits > 0)
    );
    CREATE UNIQUE INDEX UX_AI_Pack_Purchase_SP ON dbo.AI_Pack_Purchase (SP_OrderID) WHERE SP_OrderID IS NOT NULL;
    CREATE UNIQUE INDEX UX_AI_Pack_Purchase_Order ON dbo.AI_Pack_Purchase (OrderID) WHERE OrderID IS NOT NULL;
    CREATE INDEX IX_AI_Pack_Purchase_School ON dbo.AI_Pack_Purchase (SchoolID, CreatedAt);
END
GO

/* ---------- Conversations + messages (message text kept for 90 days, see retention note at the end) ---------- */
IF OBJECT_ID(N'dbo.AI_Agent_Conversation', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AI_Agent_Conversation
    (
        ConversationID   UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_AI_Agent_Conversation PRIMARY KEY,
        SchoolID         INT NOT NULL,
        EducationYearID  INT NOT NULL,
        RegistrationID   INT NOT NULL,
        TurnCount        INT NOT NULL CONSTRAINT DF_AI_AC_Turns DEFAULT (0),
        FreeTurnStreak   INT NOT NULL CONSTRAINT DF_AI_AC_Streak DEFAULT (0),   -- AI turns since the last billable action
        StartedAt        DATETIME2 NOT NULL CONSTRAINT DF_AI_AC_Started DEFAULT (SYSDATETIME()),
        LastAt           DATETIME2 NOT NULL CONSTRAINT DF_AI_AC_Last DEFAULT (SYSDATETIME())
    );
    CREATE INDEX IX_AI_Agent_Conversation_User ON dbo.AI_Agent_Conversation (SchoolID, RegistrationID, LastAt);
END
GO

IF OBJECT_ID(N'dbo.AI_Agent_Message', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AI_Agent_Message
    (
        MessageID        BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_AI_Agent_Message PRIMARY KEY,
        ConversationID   UNIQUEIDENTIFIER NOT NULL,
        SchoolID         INT NOT NULL,
        Role             NVARCHAR(16) NOT NULL,          -- user / model / tool
        ContentJson      NVARCHAR(MAX) NOT NULL,         -- provider-neutral turn (never contains phone numbers)
        CreatedAt        DATETIME2 NOT NULL CONSTRAINT DF_AI_AM_Created DEFAULT (SYSDATETIME())
    );
    CREATE INDEX IX_AI_Agent_Message_Conv ON dbo.AI_Agent_Message (ConversationID, MessageID);
    CREATE INDEX IX_AI_Agent_Message_Created ON dbo.AI_Agent_Message (CreatedAt);
END
GO

/* ---------- Actions: pending confirm cards + audit (single-use, expiring) ---------- */
IF OBJECT_ID(N'dbo.AI_Agent_Action', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AI_Agent_Action
    (
        ActionID          BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_AI_Agent_Action PRIMARY KEY,
        ConversationID    UNIQUEIDENTIFIER NULL,
        SchoolID          INT NOT NULL,
        EducationYearID   INT NOT NULL,
        RegistrationID    INT NOT NULL,
        UserName          NVARCHAR(128) NOT NULL,
        Role              NVARCHAR(50) NOT NULL,
        ToolName          NVARCHAR(64) NOT NULL,
        Kind              NVARCHAR(10) NOT NULL CONSTRAINT DF_AI_AA_Kind DEFAULT (N'Write'),   -- Write / Read
        Status            NVARCHAR(20) NOT NULL,          -- Proposed / Executing / Executed / Cancelled / Failed / Expired
        PayloadJson       NVARCHAR(MAX) NULL,             -- never contains phone numbers
        PayloadHash       CHAR(64) NULL,                  -- SHA-256 of PayloadJson
        ConfirmTokenHash  CHAR(64) NULL,                  -- SHA-256 of the single-use confirm token
        RecipientCount    INT NULL,
        SmsCount          INT NULL,
        ResultJson        NVARCHAR(MAX) NULL,
        Error             NVARCHAR(500) NULL,
        ModelID           INT NULL,
        TaskWeight        INT NULL,
        Multiplier        INT NULL,
        CreditsQuoted     INT NULL,
        CreditsCharged    INT NULL,
        CreatedAt         DATETIME2 NOT NULL CONSTRAINT DF_AI_AA_Created DEFAULT (SYSDATETIME()),
        ExpiresAt         DATETIME2 NULL,
        ConfirmedAt       DATETIME2 NULL,
        ExecutedAt        DATETIME2 NULL
    );
    CREATE INDEX IX_AI_Agent_Action_School ON dbo.AI_Agent_Action (SchoolID, CreatedAt);
    CREATE INDEX IX_AI_Agent_Action_User ON dbo.AI_Agent_Action (RegistrationID, CreatedAt) INCLUDE (Status, Kind, RecipientCount);
END
GO

/* ---------- Credit ledger (UNIQUE (ActionID, EntryType) = no double charge / double refund) ---------- */
IF OBJECT_ID(N'dbo.AI_Credit_Ledger', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AI_Credit_Ledger
    (
        LedgerID          BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_AI_Credit_Ledger PRIMARY KEY,
        SchoolID          INT NOT NULL,
        EntryType         NVARCHAR(20) NOT NULL,          -- MonthlyReset / Consume / Refund / Purchase / Adjust
        FreeDelta         INT NOT NULL CONSTRAINT DF_AI_CL_Free DEFAULT (0),
        PaidDelta         INT NOT NULL CONSTRAINT DF_AI_CL_Paid DEFAULT (0),
        FreeUsedAfter     INT NOT NULL,
        PaidBalanceAfter  INT NOT NULL,
        ActionID          BIGINT NULL,
        PurchaseID        INT NULL,
        ModelID           INT NULL,
        TaskWeight        INT NULL,
        Multiplier        INT NULL,
        RegistrationID    INT NULL,
        Note              NVARCHAR(300) NULL,
        CreatedAt         DATETIME2 NOT NULL CONSTRAINT DF_AI_CL_Created DEFAULT (SYSDATETIME())
    );
    CREATE UNIQUE INDEX UX_AI_Credit_Ledger_Action ON dbo.AI_Credit_Ledger (ActionID, EntryType) WHERE ActionID IS NOT NULL;
    CREATE UNIQUE INDEX UX_AI_Credit_Ledger_Purchase ON dbo.AI_Credit_Ledger (PurchaseID, EntryType) WHERE PurchaseID IS NOT NULL;
    CREATE INDEX IX_AI_Credit_Ledger_School ON dbo.AI_Credit_Ledger (SchoolID, CreatedAt);
END
GO

/* ---------- LLM usage (tokens + real cost) ---------- */
IF OBJECT_ID(N'dbo.AI_Agent_Usage', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AI_Agent_Usage
    (
        UsageID          BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_AI_Agent_Usage PRIMARY KEY,
        SchoolID         INT NOT NULL,
        RegistrationID   INT NOT NULL,
        ConversationID   UNIQUEIDENTIFIER NULL,
        ModelID          INT NULL,
        Model            NVARCHAR(100) NOT NULL,
        InputTokens      INT NOT NULL,
        OutputTokens     INT NOT NULL,
        CostUsd          DECIMAL(12,6) NOT NULL,
        Succeeded        BIT NOT NULL CONSTRAINT DF_AI_AU_Ok DEFAULT (1),
        CreatedAt        DATETIME2 NOT NULL CONSTRAINT DF_AI_AU_Created DEFAULT (SYSDATETIME())
    );
    CREATE INDEX IX_AI_Agent_Usage_School ON dbo.AI_Agent_Usage (SchoolID, CreatedAt);
END
GO

/* ---------- In-app notifications (80% / zero / purchased); no SMS ---------- */
IF OBJECT_ID(N'dbo.AI_Billing_Notification', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AI_Billing_Notification
    (
        NotificationID  BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_AI_Billing_Notification PRIMARY KEY,
        SchoolID        INT NOT NULL,
        Kind            NVARCHAR(20) NOT NULL,           -- Low / Zero / Purchased / ModelSwitch
        Message         NVARCHAR(300) NOT NULL,
        CreatedAt       DATETIME2 NOT NULL CONSTRAINT DF_AI_BN_Created DEFAULT (SYSDATETIME()),
        ReadAt          DATETIME2 NULL
    );
    CREATE INDEX IX_AI_Billing_Notification_School ON dbo.AI_Billing_Notification (SchoolID, CreatedAt);
END
GO

/* ---------- Authority audit log (settings / packs / models / quota / top-up / forced negative margin) ---------- */
IF OBJECT_ID(N'dbo.AI_Billing_AuditLog', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AI_Billing_AuditLog
    (
        AuditID               BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_AI_Billing_AuditLog PRIMARY KEY,
        EntityType            NVARCHAR(30) NOT NULL,     -- Settings / Pack / Model / SchoolQuota / SchoolModel / TopUp / ModelAutoSwitch
        EntityID              INT NULL,
        SchoolID              INT NULL,
        OldJson               NVARCHAR(MAX) NULL,
        NewJson               NVARCHAR(MAX) NULL,
        NegativeMarginForced  BIT NOT NULL CONSTRAINT DF_AI_BAL_Forced DEFAULT (0),
        Reason                NVARCHAR(300) NULL,
        RegistrationID        INT NOT NULL,
        CreatedAt             DATETIME2 NOT NULL CONSTRAINT DF_AI_BAL_Created DEFAULT (SYSDATETIME())
    );
    CREATE INDEX IX_AI_Billing_AuditLog_Created ON dbo.AI_Billing_AuditLog (CreatedAt);
END
GO

/*
    Retention (manual / SQL Agent job, optional): conversation text older than 90 days.
    DELETE FROM dbo.AI_Agent_Message WHERE CreatedAt < DATEADD(DAY, -90, SYSDATETIME());
*/