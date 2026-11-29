<#
.SYNOPSIS
    READ-ONLY. Lists the fee receipts the SIKKHALOY Hybrid desktop app took OFFLINE ("OFF-..." numbers) on this PC.

.DESCRIPTION
    The desktop app keeps its local data in ONE SQLite file:
        %LOCALAPPDATA%\SIKKHALOY\Hybrid\sikkhaloy.db      (one per Windows user)
    Offline fee collections leave two traces there:
      1. table ApiSnapshots, key  "api/sync/accounts/receipt?no=OFF-yyyyMMdd-HHmmssfff"
         = the printed offline money receipt (student, class, roll, lines, amount, account, collector).
         The app never deletes these, so they remain after the receipt was synced (or refused).
      2. table Outbox (EntityType 'ApiCall', Url 'api/sync/accounts/collect')
         = the payment still WAITING to be sent. The row is deleted as soon as the server answers
           (in app versions before the Sync-Conflicts update even when the server REFUSED it).
    (Also: students' fee snapshots "api/sync/accounts/students/bundle?id=..." list OFF- receipts until the
     student is opened online again; used only to find receipts whose receipt snapshot is missing.)

    The script never opens the real file for writing: it copies sikkhaloy.db (+ -wal) to %TEMP%, reads the copy,
    and deletes the copy at the end. Nothing needs to be installed: it uses Windows' own SQLite
    (C:\Windows\System32\winsqlite3.dll, Windows 10/11) or the app's own e_sqlite3.dll.

    Output: a table on screen + a CSV on the Desktop (opens in Excel; Bengali names kept):
        Offline_Receipts_<date>_<PC name>.csv

.PARAMETER Date
    Collection date (default: today). Example: -Date 2026-10-08
.PARAMETER All
    All offline receipts of every date.
.PARAMETER DbPath
    Use this sikkhaloy.db instead of searching for it.
.PARAMETER OutDir
    Folder for the CSV (default: the Desktop).
.PARAMETER NoPause
    Do not wait for Enter at the end.

.EXAMPLE
    Right-click the file > "Run with PowerShell"                      (today)
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File List_Offline_Receipts.ps1 -Date 2026-10-08
#>
[CmdletBinding()]
param(
    [datetime]$Date = (Get-Date).Date,
    [switch]$All,
    [string]$DbPath,
    [string]$OutDir,
    [switch]$NoPause
)

$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { }   # Bengali names on screen (the CSV is always UTF-8)
$inv = [Globalization.CultureInfo]::InvariantCulture

function Finish([int]$code) {
    if (-not $NoPause -and $Host.Name -eq 'ConsoleHost') { [void](Read-Host 'Press Enter to close') }
    exit $code
}

# ------------------------------------------------------------------------------------------------ find the database
function Find-Databases {
    $list = New-Object System.Collections.Generic.List[string]
    $mine = Join-Path $env:LOCALAPPDATA 'SIKKHALOY\Hybrid\sikkhaloy.db'
    if (Test-Path -LiteralPath $mine) { $list.Add($mine) }
    # other Windows users of this PC (only readable when run as administrator)
    $usersRoot = Split-Path -Parent $env:USERPROFILE
    foreach ($u in (Get-ChildItem -LiteralPath $usersRoot -Directory -ErrorAction SilentlyContinue)) {
        $p = Join-Path $u.FullName 'AppData\Local\SIKKHALOY\Hybrid\sikkhaloy.db'
        try { if ((Test-Path -LiteralPath $p) -and -not $list.Contains($p)) { $list.Add($p) } } catch { }
    }
    return $list.ToArray()
}

if ($DbPath) {
    if (-not (Test-Path -LiteralPath $DbPath)) { Write-Host "File not found: $DbPath" -ForegroundColor Red; Finish 1 }
    $dbFiles = @((Resolve-Path -LiteralPath $DbPath).Path)
} else {
    $dbFiles = @(Find-Databases | ForEach-Object { [string]$_ })
}
if ($dbFiles.Count -eq 0) {
    Write-Host 'No SIKKHALOY Hybrid data file (sikkhaloy.db) was found for this Windows user.' -ForegroundColor Red
    Write-Host 'Run this script as the same Windows user that uses the desktop app, or pass -DbPath <file>.'
    Finish 1
}

# ------------------------------------------------------------------------------------------------ SQLite (no install)
function Find-SqliteDll {
    $sys = Join-Path $env:WINDIR 'System32\winsqlite3.dll'
    if ([Environment]::Is64BitProcess -and (Test-Path -LiteralPath $sys)) { return @{ Path = $sys; Conv = 'StdCall' } }
    if (-not [Environment]::Is64BitProcess) {
        $wow = Join-Path $env:WINDIR 'SysWOW64\winsqlite3.dll'
        if (Test-Path -LiteralPath $wow) { return @{ Path = $wow; Conv = 'StdCall' } }
        if (Test-Path -LiteralPath $sys) { return @{ Path = $sys; Conv = 'StdCall' } }
    }
    # fall back to the app's own engine (runtimes\win-x64\native\e_sqlite3.dll next to SikkhaloyHybrid.exe)
    $arch = if ([Environment]::Is64BitProcess) { 'win-x64' } else { 'win-x86' }
    $dirs = New-Object System.Collections.Generic.List[string]
    foreach ($p in (Get-Process -Name 'SikkhaloyHybrid' -ErrorAction SilentlyContinue)) {
        try { if ($p.Path) { $dirs.Add((Split-Path -Parent $p.Path)) } } catch { }
    }
    foreach ($root in @($env:LOCALAPPDATA, (Join-Path $env:LOCALAPPDATA 'Programs'), $env:ProgramFiles, ${env:ProgramFiles(x86)})) {
        if (-not $root -or -not (Test-Path -LiteralPath $root)) { continue }
        foreach ($d in (Get-ChildItem -LiteralPath $root -Directory -ErrorAction SilentlyContinue |
                        Where-Object { $_.Name -match 'sikkhaloy' })) {
            foreach ($exe in (Get-ChildItem -LiteralPath $d.FullName -Recurse -Filter 'SikkhaloyHybrid.exe' -ErrorAction SilentlyContinue)) {
                $dirs.Add($exe.DirectoryName)
            }
        }
    }
    foreach ($d in $dirs) {
        foreach ($c in @((Join-Path $d "runtimes\$arch\native\e_sqlite3.dll"), (Join-Path $d 'e_sqlite3.dll'))) {
            if (Test-Path -LiteralPath $c) { return @{ Path = $c; Conv = 'Cdecl' } }
        }
    }
    return $null
}

$dll = Find-SqliteDll
if (-not $dll) {
    Write-Host 'No SQLite engine found (winsqlite3.dll is missing and the app folder was not found).' -ForegroundColor Red
    Write-Host 'Start the SIKKHALOY desktop app once and run this script again (it then finds the app folder).'
    Finish 1
}

$typeName = 'SkLite' + ([Math]::Abs($dll.Path.ToLowerInvariant().GetHashCode()))
if (-not ($typeName -as [type])) {
    $dllLiteral = $dll.Path.Replace('\', '\\')
    Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class $typeName
{
    const string L = "$dllLiteral";
    const CallingConvention C = CallingConvention.$($dll.Conv);
    [DllImport(L, CallingConvention = C)] static extern int sqlite3_open_v2(byte[] file, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(L, CallingConvention = C)] static extern int sqlite3_close(IntPtr db);
    [DllImport(L, CallingConvention = C, CharSet = CharSet.Unicode)] static extern int sqlite3_prepare16_v2(IntPtr db, string sql, int nBytes, out IntPtr stmt, IntPtr tail);
    [DllImport(L, CallingConvention = C)] static extern int sqlite3_step(IntPtr stmt);
    [DllImport(L, CallingConvention = C)] static extern int sqlite3_finalize(IntPtr stmt);
    [DllImport(L, CallingConvention = C)] static extern int sqlite3_column_count(IntPtr stmt);
    [DllImport(L, CallingConvention = C)] static extern int sqlite3_column_type(IntPtr stmt, int i);
    [DllImport(L, CallingConvention = C)] static extern IntPtr sqlite3_column_text16(IntPtr stmt, int i);
    [DllImport(L, CallingConvention = C)] static extern IntPtr sqlite3_column_name16(IntPtr stmt, int i);
    [DllImport(L, CallingConvention = C)] static extern IntPtr sqlite3_errmsg16(IntPtr db);

    public static IntPtr Open(string path)
    {
        IntPtr db;
        // 0x2 = READWRITE: only on the TEMP COPY (lets SQLite fold a -wal file into the copy); the real file is never opened
        var rc = sqlite3_open_v2(Encoding.UTF8.GetBytes(path + "\0"), out db, 0x2, IntPtr.Zero);
        if (rc != 0) throw new Exception("SQLite open failed (" + rc + ")");
        return db;
    }
    public static void Close(IntPtr db) { if (db != IntPtr.Zero) sqlite3_close(db); }
    public static List<Dictionary<string, string>> Query(IntPtr db, string sql)
    {
        IntPtr st;
        if (sqlite3_prepare16_v2(db, sql, -1, out st, IntPtr.Zero) != 0)
            throw new Exception("SQLite: " + Marshal.PtrToStringUni(sqlite3_errmsg16(db)));
        var rows = new List<Dictionary<string, string>>();
        try
        {
            int n = sqlite3_column_count(st);
            while (true)
            {
                int rc = sqlite3_step(st);
                if (rc == 101) break;            // SQLITE_DONE
                if (rc != 100) throw new Exception("SQLite step: " + Marshal.PtrToStringUni(sqlite3_errmsg16(db)));
                var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < n; i++)
                {
                    var name = Marshal.PtrToStringUni(sqlite3_column_name16(st, i));
                    row[name] = sqlite3_column_type(st, i) == 5 ? null : Marshal.PtrToStringUni(sqlite3_column_text16(st, i));
                }
                rows.Add(row);
            }
        }
        finally { sqlite3_finalize(st); }
        return rows;
    }
}
"@
}
$Lite = $typeName -as [type]

# ------------------------------------------------------------------------------------------------ helpers
function Copy-Shared([string]$src, [string]$dst) {
    # the app may have the file open: read it with full sharing, never lock or change it
    $in = [IO.File]::Open($src, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
    try {
        $out = [IO.File]::Create($dst)
        try { $in.CopyTo($out) } finally { $out.Dispose() }
    } finally { $in.Dispose() }
}

function To-Local($v) {
    # JSON dates come as text "2026-10-08T14:07:12.123+06:00" (or already a DateTime)
    if ($null -eq $v -or "$v" -eq '') { return $null }
    if ($v -is [datetime]) { return $v }
    $dto = [DateTimeOffset]::MinValue
    if ([DateTimeOffset]::TryParse("$v", $inv, [Globalization.DateTimeStyles]::AssumeLocal, [ref]$dto)) { return $dto.LocalDateTime }
    return $null
}

function Utc-ToLocal($text) {
    # EF Core stores DateTime as "yyyy-MM-dd HH:mm:ss.fffffff" (Outbox.CreatedUtc is UTC)
    if (-not $text) { return $null }
    $d = [datetime]::MinValue
    if ([datetime]::TryParse($text, $inv, [Globalization.DateTimeStyles]::AssumeUniversal -bor [Globalization.DateTimeStyles]::AdjustToUniversal, [ref]$d)) {
        return [DateTime]::SpecifyKind($d, [DateTimeKind]::Utc).ToLocalTime()
    }
    return $null
}

function Off-Time([string]$no) {
    # OFF-yyyyMMdd-HHmmssfff = local time the receipt was made
    if ($no -match '^OFF-(\d{8}-\d{9})') {
        $d = [datetime]::MinValue
        if ([datetime]::TryParseExact($Matches[1], 'yyyyMMdd-HHmmssfff', $inv, [Globalization.DateTimeStyles]::None, [ref]$d)) { return $d }
    }
    return $null
}

function Prop($o, [string]$name) {
    if ($null -eq $o) { return $null }
    $p = $o.PSObject.Properties[$name]
    if ($p) { return $p.Value }
    return $null
}

function In-Range($when) {
    if ($All) { return $true }
    if ($null -eq $when) { return $false }
    return $when.Date -eq $Date.Date
}

function Money($v) { if ($null -eq $v) { return [decimal]0 } return [decimal]$v }

# ------------------------------------------------------------------------------------------------ read every DB found
$results = New-Object System.Collections.Generic.List[object]
$notes = New-Object System.Collections.Generic.List[string]
$datePrefix = 'OFF-' + $Date.ToString('yyyyMMdd', $inv)

foreach ($db in $dbFiles) {
    # ...\Users\<name>\AppData\Local\SIKKHALOY\Hybrid\sikkhaloy.db -> <name>
    $owner = if ($db -match '\\Users\\([^\\]+)\\AppData\\') { $Matches[1] } else { '' }
    $tmpDir = Join-Path $env:TEMP ('sk_offline_' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $tmpDir | Out-Null
    $copy = Join-Path $tmpDir 'sikkhaloy.db'
    $h = [IntPtr]::Zero
    try {
        Copy-Shared $db $copy
        if (Test-Path -LiteralPath "$db-wal") { Copy-Shared "$db-wal" "$copy-wal" }
        $h = $Lite::Open($copy)

        # who used the app on this PC (newest first)
        $sessions = $Lite::Query($h, "SELECT UserName, DisplayName, SchoolID, SchoolName, RegistrationID, CachedUtc FROM Sessions ORDER BY CachedUtc DESC")

        # 1) offline receipt snapshots (kept for ever)
        $like = if ($All) { 'api/sync/accounts/receipt?no=OFF-%' } else { "api/sync/accounts/receipt?no=$datePrefix%" }
        $receiptRows = $Lite::Query($h, "SELECT CacheKey, PayloadJson FROM ApiSnapshots WHERE CacheKey LIKE '$like'")

        # 2) payments still waiting in the queue
        $hasStatus = @($Lite::Query($h, "SELECT name FROM pragma_table_info('Outbox') WHERE name = 'Status'")).Count -gt 0
        $statusCol = if ($hasStatus) { ', Status, ConflictCode' } else { '' }
        $queueRows = $Lite::Query($h, "SELECT OutboxId, PayloadJson, CreatedUtc, AttemptCount, LastError$statusCol FROM Outbox WHERE EntityType = 'ApiCall' ORDER BY OutboxId")
        $queued = New-Object System.Collections.Generic.List[object]
        foreach ($q in $queueRows) {
            try { $call = $q['PayloadJson'] | ConvertFrom-Json } catch { continue }
            if ((Prop $call 'Url') -ne 'api/sync/accounts/collect') { continue }
            try { $body = (Prop $call 'BodyJson') | ConvertFrom-Json } catch { continue }
            $items = @(Prop $body 'Items')
            $queued.Add([pscustomobject]@{
                OutboxId  = $q['OutboxId']
                Created   = Utc-ToLocal $q['CreatedUtc']
                Tries     = $q['AttemptCount']
                Error     = $q['LastError']
                Conflict  = ($hasStatus -and $q['Status'] -eq '2')
                Code      = if ($hasStatus) { $q['ConflictCode'] } else { $null }
                OffRef    = Prop $body 'OfflineRef'
                StudentID = [int](Prop $body 'StudentID')
                Student   = Prop $body 'StudentCode'
                AccountID = Prop $body 'AccountID'
                Orders    = (($items | ForEach-Object { [int](Prop $_ 'PayOrderID') } | Sort-Object) -join ',')
                Amount    = [decimal](($items | ForEach-Object { Money (Prop $_ 'PaidAmount') } | Measure-Object -Sum).Sum)
                Matched   = $false
            })
        }

        # 3) students' fee snapshots that still list OFF- receipts (only for receipts with no receipt snapshot)
        $bundleLike = if ($All) { '%"OFF-%' } else { "%`"$datePrefix%" }
        $bundleRows = $Lite::Query($h, "SELECT CacheKey, PayloadJson FROM ApiSnapshots WHERE CacheKey LIKE 'api/sync/accounts/students/bundle?id=%' AND PayloadJson LIKE '$bundleLike'")

        $seen = @{}
        foreach ($r in $receiptRows) {
            try { $rec = $r['PayloadJson'] | ConvertFrom-Json } catch { continue }
            $no = Prop $rec 'ReceiptNo'
            if (-not $no) { $no = $r['CacheKey'].Substring($r['CacheKey'].IndexOf('no=') + 3) }
            $when = Off-Time $no
            if (-not $when) { $when = To-Local (Prop $rec 'CollectionDate') }
            if (-not (In-Range $when)) { continue }
            $seen[$no] = $true
            $stu = Prop $rec 'Student'
            $lines = @(Prop $rec 'Lines')
            $orders = (($lines | ForEach-Object { [int](Prop $_ 'PayOrderID') } | Sort-Object) -join ',')
            $amount = Money (Prop $rec 'TotalAmount')
            $sid = [int](Prop $stu 'StudentID')

            # still in the queue?  new app: same OFF- no.; old app: same student + pay orders + amount, made within 2 min
            $q = $queued | Where-Object { -not $_.Matched -and $_.OffRef -and $_.OffRef -eq $no } | Select-Object -First 1
            if (-not $q) {
                $q = $queued | Where-Object {
                    -not $_.Matched -and -not $_.OffRef -and $_.StudentID -eq $sid -and $_.Orders -eq $orders -and $_.Amount -eq $amount -and
                    $_.Created -and [Math]::Abs(($_.Created - $when).TotalSeconds) -le 120 } | Select-Object -First 1
            }
            if ($q) { $q.Matched = $true }
            $state = if (-not $q) { 'NOT in queue: was sent to the server (accepted OR refused - check on the server)' }
                     elseif ($q.Conflict) { "REFUSED by server, kept as conflict ($($q.Code)): $($q.Error)" }
                     elseif ($q.Error) { "STILL IN QUEUE (not saved on server yet), tries $($q.Tries), last error: $($q.Error)" }
                     else { "STILL IN QUEUE (not saved on server yet), tries $($q.Tries)" }

            $results.Add([pscustomobject]@{
                OffNo         = $no
                CollectedAt   = if ($when) { $when.ToString('yyyy-MM-dd HH:mm:ss', $inv) } else { '' }
                StudentID     = Prop $stu 'ID'
                ServerStudentID = $sid
                StudentName   = Prop $stu 'Name'
                Class         = Prop $stu 'ClassName'
                Roll          = Prop $stu 'RollNo'
                PayOrderLines = (($lines | ForEach-Object {
                    $bit = @((Prop $_ 'Role'), (Prop $_ 'PayFor'), (Prop $_ 'YearName')) | Where-Object { $_ }
                    ($bit -join ' ') + ': ' + (Money (Prop $_ 'PaidAmount')).ToString('0.##', $inv) }) -join ' | ')
                PayOrderIDs   = $orders
                Amount        = $amount
                Account       = Prop $rec 'AccountName'
                Collector     = Prop $rec 'ReceivedBy'
                QueueState    = $state
                Source        = 'receipt snapshot'
                WindowsUser   = $owner
            })
        }

        foreach ($b in $bundleRows) {
            try { $bundle = $b['PayloadJson'] | ConvertFrom-Json } catch { continue }
            $stu = Prop $bundle 'Student'
            foreach ($rc in @(Prop $bundle 'Receipts')) {
                $no = Prop $rc 'ReceiptNo'
                if (-not $no -or -not $no.StartsWith('OFF-') -or $seen.ContainsKey($no)) { continue }
                $when = Off-Time $no
                if (-not $when -or -not (In-Range $when)) { continue }
                $seen[$no] = $true
                $sid = [int](Prop $stu 'StudentID')
                $amount = Money (Prop $rc 'TotalAmount')
                $q = $queued | Where-Object { -not $_.Matched -and (($_.OffRef -eq $no) -or (-not $_.OffRef -and $_.StudentID -eq $sid -and $_.Amount -eq $amount -and
                         $_.Created -and [Math]::Abs(($_.Created - $when).TotalSeconds) -le 120)) } | Select-Object -First 1
                if ($q) { $q.Matched = $true }
                $results.Add([pscustomobject]@{
                    OffNo = $no; CollectedAt = $when.ToString('yyyy-MM-dd HH:mm:ss', $inv)
                    StudentID = Prop $stu 'ID'; ServerStudentID = $sid; StudentName = Prop $stu 'Name'
                    Class = Prop $stu 'ClassName'; Roll = Prop $stu 'RollNo'
                    PayOrderLines = '(lines not kept in this copy)'; PayOrderIDs = if ($q) { $q.Orders } else { '' }
                    Amount = $amount; Account = ''; Collector = Prop $rc 'ReceivedBy'
                    QueueState = if ($q) { "STILL IN QUEUE, tries $($q.Tries) $($q.Error)" } else { 'NOT in queue: was sent to the server (accepted OR refused - check on the server)' }
                    Source = 'student fee snapshot'; WindowsUser = $owner
                })
            }
        }

        # queued payments with no receipt copy at all
        foreach ($q in $queued) {
            if ($q.Matched) { continue }
            $when = if ($q.OffRef) { Off-Time $q.OffRef } else { $q.Created }
            if (-not (In-Range $when)) { continue }
            $results.Add([pscustomobject]@{
                OffNo = if ($q.OffRef) { $q.OffRef } else { "(queue #$($q.OutboxId))" }
                CollectedAt = if ($when) { $when.ToString('yyyy-MM-dd HH:mm:ss', $inv) } else { '' }
                StudentID = $q.Student; ServerStudentID = $q.StudentID; StudentName = ''; Class = ''; Roll = ''
                PayOrderLines = ''; PayOrderIDs = $q.Orders; Amount = $q.Amount; Account = "AccountID $($q.AccountID)"; Collector = ''
                QueueState = if ($q.Conflict) { "REFUSED by server, kept as conflict ($($q.Code)): $($q.Error)" } else { "STILL IN QUEUE, tries $($q.Tries) $($q.Error)" }
                Source = 'queue only'; WindowsUser = $owner
            })
        }

        $users = ($sessions | Select-Object -First 5 | ForEach-Object {
            $n = if ($_['DisplayName']) { $_['DisplayName'] } else { $_['UserName'] }
            "$n ($($_['UserName']), school $($_['SchoolID']))" }) -join '; '
        $notes.Add("Data file: $db")
        $notes.Add("  last logins on this PC: $users")
        $notes.Add("  waiting in queue now (payments): $($queued.Count)")
    }
    catch {
        $notes.Add("Could not read ${db}: $($_.Exception.Message)")
    }
    finally {
        if ($h -ne [IntPtr]::Zero) { $Lite::Close($h) }
        Remove-Item -LiteralPath $tmpDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# ------------------------------------------------------------------------------------------------ output
$label = if ($All) { 'all-dates' } else { $Date.ToString('yyyy-MM-dd', $inv) }
$sorted = @($results | Sort-Object CollectedAt, OffNo)
Write-Host ''
Write-Host "SIKKHALOY Hybrid - offline (OFF-) receipts on $env:COMPUTERNAME, date: $label" -ForegroundColor Cyan
foreach ($n in $notes) { Write-Host $n }
Write-Host ''
if ($sorted.Count -eq 0) {
    Write-Host 'No offline receipts found for this date on this PC.' -ForegroundColor Yellow
} else {
    $sorted | Format-Table -AutoSize -Wrap OffNo, CollectedAt, StudentID, Roll, Amount, Collector, PayOrderIDs, QueueState | Out-String -Width 220 | Write-Host
    $total = ($sorted | Measure-Object -Property Amount -Sum).Sum
    $waiting = @($sorted | Where-Object { $_.QueueState -like 'STILL*' -or $_.QueueState -like 'REFUSED*' }).Count
    Write-Host ("Receipts: {0}   Total: {1}   Still waiting / refused on this PC: {2}" -f $sorted.Count, ([decimal]$total).ToString('0.##', $inv), $waiting) -ForegroundColor Cyan
}

$desktop = if ($OutDir) { $OutDir } else { [Environment]::GetFolderPath('Desktop') }
if (-not $desktop -or -not (Test-Path -LiteralPath $desktop)) { $desktop = $env:USERPROFILE }
$csv = Join-Path $desktop ("Offline_Receipts_{0}_{1}.csv" -f $label, $env:COMPUTERNAME)
$sorted | Select-Object OffNo, CollectedAt, StudentID, ServerStudentID, StudentName, Class, Roll, PayOrderLines, PayOrderIDs, Amount,
    Account, Collector, QueueState, Source, WindowsUser |
    Export-Csv -LiteralPath $csv -NoTypeInformation -Encoding UTF8
Write-Host "CSV saved: $csv" -ForegroundColor Green
Write-Host 'Nothing was changed on this PC (the data file was only copied to TEMP, read, and the copy deleted).'
Finish 0
