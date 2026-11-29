/*
    Sikkhaloy Hybrid - AI assistant (Phase 1) default data. Run AFTER AI_Agent_Tables.sql.
    Idempotent: inserts only what is missing and never overwrites values changed later from the Authority panel.

    Defaults (all editable later from /authority/ai-billing):
      - Monthly free quota 20 credits per institution (credits v2)
      - Every message 1 credit; actions 2-5 credits in total (tier map in ToolWeightsJson, column default)
      - Custom purchase: any number of credits at 1 ৳ each, minimum 10 (PricePerCredit / MinPurchaseCredits)
      - Legacy pack "AI 200" = 200 credits for 200 BDT (hidden in the UI)
      - Then run AI_Agent_Update_Credits.sql (@Apply = 0 preview, then 1) on installs made before credits v2
      - Model catalog per AI-Agent-Plan.md section 4.10; global default model = Gemini 3.1 Flash-Lite (x1)
      - Only Google (Gemini) models are enabled: Phase 1 ships the Gemini adapter only.
        OpenAI / Anthropic rows stay disabled until their adapter + API key exist.
      - Invoice category 'AI' (AAP_Invoice_Category) for pack purchases
      - Authority pages 'AI Billing' (/authority/ai-billing) and 'Messages' (/authority/messages) in
        Authority_Link_Pages so they can be granted in Page Access (no grants; same as Authority_Pages_Register.sql)
*/
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;
GO

/* ---------- Model catalog ---------- */
INSERT INTO dbo.AI_Model
    (Provider, ProviderModelId, DisplayNameBn, DisplayNameEn, DescriptionBn, Tier, TierLabelBn, Multiplier,
     SupportsVision, CostInputPer1M, CostOutputPer1M, NextCostInputPer1M, NextCostOutputPer1M, NextCostFrom,
     CostVerifiedAt, Status, IsEnabled, SortOrder)
SELECT v.Provider, v.ProviderModelId, v.DisplayNameBn, v.DisplayNameEn, v.DescriptionBn, v.Tier, v.TierLabelBn, v.Multiplier,
       v.SupportsVision, v.CostIn, v.CostOut, v.NextIn, v.NextOut, v.NextFrom,
       '2026-10-06', N'Active', v.IsEnabled, v.SortOrder
FROM (VALUES
    (N'Google',    N'gemini-3.1-flash-lite', N'জেমিনি ৩.১ ফ্ল্যাশ-লাইট (প্রস্তাবিত)', N'Gemini 3.1 Flash-Lite', N'দ্রুত ও সাশ্রয়ী, প্রতিদিনের কাজের জন্য প্রস্তাবিত',      N'Basic',     N'সাধারণ',  1, 1, CAST(0.25 AS DECIMAL(10,4)), CAST(1.50 AS DECIMAL(10,4)),  CAST(NULL AS DECIMAL(10,4)), CAST(NULL AS DECIMAL(10,4)), CAST(NULL AS DATE), 1, 1),
    (N'Google',    N'gemini-2.5-flash-lite', N'জেমিনি ২.৫ ফ্ল্যাশ-লাইট (সাশ্রয়ী)',  N'Gemini 2.5 Flash-Lite', N'সবচেয়ে সাশ্রয়ী, সহজ কাজের জন্য',                      N'Basic',     N'সাধারণ',  1, 1, 0.10, 0.40,  NULL, NULL, NULL, 1, 2),
    (N'OpenAI',    N'gpt-6-luna',            N'জিপিটি-৬ লুনা',                      N'GPT-6 Luna',            N'OpenAI-এর ছোট মডেল (adapter এখনো নেই)',               N'Basic',     N'সাধারণ',  1, 0, 0.10, 0.50,  NULL, NULL, NULL, 0, 3),
    (N'OpenAI',    N'gpt-4o-mini',           N'জিপিটি-৪o মিনি',                     N'GPT-4o mini',           N'পুরোনো মডেল',                                          N'Basic',     N'সাধারণ',  1, 1, 0.15, 0.60,  NULL, NULL, NULL, 0, 4),
    (N'Google',    N'gemini-3.5-flash-lite', N'জেমিনি ৩.৫ ফ্ল্যাশ-লাইট',             N'Gemini 3.5 Flash-Lite', N'আরও স্মার্ট, জটিল নির্দেশ ভালো বোঝে',                  N'Smart',     N'স্মার্ট',  2, 1, 0.30, 2.50,  NULL, NULL, NULL, 1, 5),
    (N'Google',    N'gemini-2.5-flash',      N'জেমিনি ২.৫ ফ্ল্যাশ',                  N'Gemini 2.5 Flash',      N'পুরোনো প্রজন্মের স্মার্ট মডেল',                          N'Smart',     N'স্মার্ট',  2, 1, 0.30, 2.50,  NULL, NULL, NULL, 0, 6),
    (N'Google',    N'gemini-3.7-flash',      N'জেমিনি ৩.৭ ফ্ল্যাশ',                  N'Gemini 3.7 Flash',      N'সবচেয়ে দক্ষ জেমিনি ফ্ল্যাশ, হাতের লেখা পড়তে ভালো',      N'SmartPlus', N'স্মার্ট+', 3, 1, 0.75, 3.75,  1.50, 7.50, '2027-01-01', 1, 7),
    (N'Anthropic', N'claude-haiku-4-5',      N'ক্লড হাইকু ৪.৫',                      N'Claude Haiku 4.5',      N'Anthropic মডেল (adapter এখনো নেই)',                    N'SmartPlus', N'স্মার্ট+', 3, 0, 1.00, 5.00,  NULL, NULL, NULL, 0, 8),
    (N'OpenAI',    N'gpt-6.1-sol',           N'জিপিটি-৬.১ সল (প্রো)',                N'GPT-6.1 Sol',           N'প্রো মডেল (adapter এখনো নেই)',                         N'Pro',       N'প্রো',     6, 0, 2.00, 10.00, NULL, NULL, NULL, 0, 9)
) AS v (Provider, ProviderModelId, DisplayNameBn, DisplayNameEn, DescriptionBn, Tier, TierLabelBn, Multiplier,
        SupportsVision, CostIn, CostOut, NextIn, NextOut, NextFrom, IsEnabled, SortOrder)
WHERE NOT EXISTS (SELECT 1 FROM dbo.AI_Model AS m WHERE m.Provider = v.Provider AND m.ProviderModelId = v.ProviderModelId);
GO

/* Fallback chain (only where not set yet) */
UPDATE m SET m.FallbackModelID = f.ModelID
FROM dbo.AI_Model AS m
INNER JOIN (VALUES
    (N'gemini-3.1-flash-lite', N'gemini-2.5-flash-lite'),
    (N'gemini-2.5-flash-lite', N'gemini-3.1-flash-lite'),
    (N'gpt-6-luna',            N'gemini-3.1-flash-lite'),
    (N'gpt-4o-mini',           N'gpt-6-luna'),
    (N'gemini-3.5-flash-lite', N'gemini-3.1-flash-lite'),
    (N'gemini-2.5-flash',      N'gemini-3.5-flash-lite'),
    (N'gemini-3.7-flash',      N'gemini-3.5-flash-lite'),
    (N'claude-haiku-4-5',      N'gemini-3.7-flash'),
    (N'gpt-6.1-sol',           N'gemini-3.7-flash')
) AS x (ModelKey, FallbackKey) ON x.ModelKey = m.ProviderModelId
INNER JOIN dbo.AI_Model AS f ON f.ProviderModelId = x.FallbackKey
WHERE m.FallbackModelID IS NULL;
GO

/* ---------- Global settings row (DefaultMonthlyFreeQuota = 100 by column default) ---------- */
/* Credits v2: 20 free credits a month; tiers / price per credit / min purchase come from the column defaults
   (AI_Agent_Tables.sql). An existing install gets them from AI_Agent_Update_Credits.sql (run after this file). */
IF NOT EXISTS (SELECT 1 FROM dbo.AI_Billing_Settings WHERE SettingsID = 1)
    INSERT INTO dbo.AI_Billing_Settings (SettingsID, DefaultMonthlyFreeQuota, DefaultModelID)
    SELECT 1, 20, (SELECT TOP (1) ModelID FROM dbo.AI_Model WHERE Provider = N'Google' AND ProviderModelId = N'gemini-3.1-flash-lite');
GO

UPDATE dbo.AI_Billing_Settings
SET DefaultModelID = (SELECT TOP (1) ModelID FROM dbo.AI_Model WHERE Provider = N'Google' AND ProviderModelId = N'gemini-3.1-flash-lite')
WHERE SettingsID = 1 AND DefaultModelID IS NULL;
GO

/* ---------- Default pack: 200 credits = 200 BDT (legacy: the app now sells any number of credits at PricePerCredit;
   packs are hidden in the UI and kept only for old purchase rows) ---------- */
IF NOT EXISTS (SELECT 1 FROM dbo.AI_Pack)
    INSERT INTO dbo.AI_Pack (PackName, Credits, PriceBdt, IsActive, SortOrder)
    VALUES (N'AI 200', 200, 200.00, 1, 1);
GO

/* ---------- Invoice category 'AI' (pack purchases appear in Paid Invoice / Online Payment reports) ---------- */
IF NOT EXISTS (SELECT 1 FROM dbo.AAP_Invoice_Category WHERE InvoiceCategory = N'AI')
    INSERT INTO dbo.AAP_Invoice_Category (InvoiceCategory, Insert_Date)
    VALUES (N'AI', CAST(GETDATE() AS DATE));
GO

/* ---------- Authority pages for Page Access (/authority/page-access) ---------- */
/* Main Authority always has them; a Sub-Authority only when granted. Nothing is granted here. */
INSERT INTO dbo.Authority_Link_Category (Category, Ascending)
SELECT DISTINCT v.Category, (SELECT ISNULL(MAX(Ascending), 0) + 1 FROM dbo.Authority_Link_Category)
FROM (VALUES (N'/authority/ai-billing', N'Accounts'), (N'/authority/messages', N'Basic Option')) AS v (PageURL, Category)
WHERE NOT EXISTS (SELECT 1 FROM dbo.Authority_Link_Category AS c WHERE LTRIM(RTRIM(c.Category)) = v.Category)
  AND NOT EXISTS (SELECT 1 FROM dbo.Authority_Link_Pages AS x WHERE LTRIM(RTRIM(x.PageURL)) = v.PageURL);

INSERT INTO dbo.Authority_Link_Pages (LinkCategoryID, SubCategoryID, RoleId, PageURL, PageTitle, Ascending)
SELECT c.LinkCategoryID, NULL, NULL, v.PageURL, v.PageTitle,
       (SELECT ISNULL(MAX(x.Ascending), 0) + 1 FROM dbo.Authority_Link_Pages AS x WHERE x.LinkCategoryID = c.LinkCategoryID)
FROM (VALUES (N'/authority/ai-billing', N'AI Billing', N'Accounts'),
             (N'/authority/messages',   N'Messages',   N'Basic Option')) AS v (PageURL, PageTitle, Category)
CROSS APPLY (SELECT TOP (1) x.LinkCategoryID FROM dbo.Authority_Link_Category AS x
             WHERE LTRIM(RTRIM(x.Category)) = v.Category ORDER BY x.LinkCategoryID) AS c
WHERE NOT EXISTS (SELECT 1 FROM dbo.Authority_Link_Pages AS x WHERE LTRIM(RTRIM(x.PageURL)) = v.PageURL);
GO
