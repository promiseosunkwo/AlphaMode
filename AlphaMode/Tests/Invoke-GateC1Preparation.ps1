param([string]$AuditDirectory = "$env:TEMP\AlphaMode-GateA")
$ErrorActionPreference = 'Stop'
$server = 'DESKTOP-A8BADGT\MSSQLSERVER02'
$source = 'AlphaModeDb'
$run = [DateTime]::UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'")
$clone = "AlphaModeGateC_$run"
$root = "$env:TEMP\AlphaMode-GateC1-$run"
$expected = '637F1EBC1C259465143E6A78EC0A7B97B4497E93DEE71214F78E752D3F3F5E8F'
$backup = "C:\Program Files\Microsoft SQL Server\MSSQL16.MSSQLSERVER02\MSSQL\Backup\AlphaModeDb_GateC_$run.bak"
function Invoke-LabSql([string]$database, [string[]]$Arguments) {
    & sqlcmd -S $server -d $database -E -C -b -t 60 @Arguments
    if ($LASTEXITCODE) { throw "SQL check failed in $database. Inspect $root." }
}
function Save-Baseline([string]$database,[string]$file) {
    Invoke-LabSql $database @('-h','-1','-W','-s','|','-v',"ExpectedDatabase=$database",'-i',"$AuditDirectory\HistoricalBaseline.readonly.sql",'-o',"$root\$file")
    if ((Get-FileHash "$root\$file").Hash -ne $expected) { throw "Unexpected historical baseline in $database." }
}
if ((Get-Service 'SQLAgent$MSSQLSERVER02').Status -ne 'Stopped') { throw 'SQL Agent is active.' }
if (Get-CimInstance Win32_Process | Where-Object {
    $_.Name -in 'AlphaMode.Web.exe','iisexpress.exe','w3wp.exe' -or
    ($_.Name -eq 'dotnet.exe' -and $_.CommandLine -match 'AlphaMode.Web.dll|dotnet\s+(run|watch)')
}) { throw 'Stop possible application writers before backup.' }

New-Item -ItemType Directory -Path $root | Out-Null
$backupSql = (Get-Content "$AuditDirectory\GateB-BackupAndVerify.PROPOSED.sql" -Raw).
    Replace('AlphaModeGateBVerify_','AlphaModeGateC_').Replace('AlphaModeDb_GateB_','AlphaModeDb_GateC_').
    Replace('<> 18','<> 19').Replace('20261209202820_AddKnockoutQualification','20261210145410_AddChampionshipPersistenceFoundation')
$restoreSql = (Get-Content "$AuditDirectory\GateB-RestoreClone.PROPOSED.sql" -Raw).
    Replace('AlphaModeGateBVerify_','AlphaModeGateC_').Replace('AlphaModeDb_GateB_','AlphaModeDb_GateC_').Replace('NO_INFOMSGS, ','')
$backupSql | Set-Content "$root\Backup.sql" -Encoding ASCII
$restoreSql | Set-Content "$root\Restore.sql" -Encoding ASCII

$connection = [System.Data.SqlClient.SqlConnection]::new("Server=$server;Database=$source;Integrated Security=true;TrustServerCertificate=true")
$connection.Open()
$transaction = $connection.BeginTransaction([System.Data.IsolationLevel]::Serializable)
$migrations = 'SET NOCOUNT ON; SELECT MigrationId,ProductVersion FROM dbo.__EFMigrationsHistory ORDER BY MigrationId;'
try {
    $command = $connection.CreateCommand()
    $command.Transaction = $transaction
    $command.CommandText = @"
SET LOCK_TIMEOUT 5000;
IF DB_NAME()<>N'$source' OR CONVERT(nvarchar(128),SERVERPROPERTY('ServerName'))<>N'$server' OR DATABASEPROPERTYEX(DB_NAME(),'Status')<>'ONLINE'
    THROW 51000,'Wrong database',1;
IF EXISTS(SELECT 1 FROM sys.dm_exec_requests WHERE database_id=DB_ID() AND session_id<>@@SPID) OR EXISTS
    (SELECT 1 FROM sys.dm_tran_database_transactions WHERE database_id=DB_ID() AND database_transaction_type=1 AND database_transaction_log_record_count>0)
    THROW 51000,'Unexpected source activity',1;
DECLARE @sql nvarchar(max)=N'', @rows bigint;
SELECT @sql=@sql+N'SELECT @rows=COUNT_BIG(*) FROM '+QUOTENAME(SCHEMA_NAME(schema_id))+N'.'+QUOTENAME(name)+N' WITH(TABLOCK,HOLDLOCK);'
FROM sys.tables WHERE is_ms_shipped=0 ORDER BY schema_id,name;
EXEC sp_executesql @sql,N'@rows bigint OUTPUT',@rows OUTPUT;
"@
    [void]$command.ExecuteNonQuery()
    Save-Baseline $source 'SourceFrozen.psv'
    Invoke-LabSql $source @('-h','-1','-W','-s','|','-Q',$migrations,'-o',"$root\SourceMigrations.psv")
    $known = @(Get-Content "$AuditDirectory\CompiledMigrations.txt" | Where-Object {$_ -match '^\d{14}_'})
    $found = @(Get-Content "$root\SourceMigrations.psv" | ForEach-Object {($_ -split '\|')[0]} | Where-Object {$_ -match '^\d{14}_'})
    if ($found.Count -ne 19 -or ($found -join '|') -ne ($known -join '|')) { throw 'Source migration sequence differs.' }
    Invoke-LabSql master @('-W','-s','|','-v',"RunId=$run",'-i',"$root\Backup.sql",'-o',"$root\Backup.log")
} finally {
    $transaction.Rollback()
    $connection.Dispose()
}
$lines = Get-Content "$root\Backup.log"
$header = [Array]::FindIndex([string[]]$lines,[Predicate[string]]{param($line) $line.StartsWith('BackupName|')})
$files = [Array]::FindIndex([string[]]$lines,[Predicate[string]]{param($line) $line.StartsWith('LogicalName|')})
if ($header -lt 0 -or $files -lt 0) { throw 'Missing backup metadata.' }
$columns = $lines[$header].Split('|')
$values = $lines[$header+2].Split('|')
foreach ($pair in @{ServerName=$server;DatabaseName=$source;HasBackupChecksums='1';IsCopyOnly='1'}.GetEnumerator()) {
    $index = [Array]::IndexOf($columns,$pair.Key)
    if ($index -lt 0 -or $values[$index] -ne $pair.Value) { throw 'Unexpected backup metadata.' }
}
if ($lines[$files+2].Split('|')[0] -ne $source -or $lines[$files+3].Split('|')[0] -ne ($source+'_log')) {
    throw 'Unexpected backup logical files.'
}
Invoke-LabSql master @('-v',"RunId=$run",'-i',"$root\Restore.sql",'-o',"$root\Restore.log")
if (!(Select-String -LiteralPath "$root\Restore.log" -SimpleMatch 'CHECKDB found 0 allocation errors and 0 consistency errors')) { throw 'Clone CHECKDB did not pass.' }
Save-Baseline $clone 'CloneBefore.psv'
Invoke-LabSql $clone @('-h','-1','-W','-s','|','-Q',$migrations,'-o',"$root\CloneMigrations.psv")
if ((Get-FileHash "$root\CloneMigrations.psv").Hash -ne (Get-FileHash "$root\SourceMigrations.psv").Hash) { throw 'Clone migration sequence differs.' }
[ordered]@{RunId=$run; Source=$source; Server=$server; Database=$clone; Backup=$backup; HistoricalSha256=$expected} |
    ConvertTo-Json | Set-Content "$root\RestoreManifest.json" -Encoding ASCII
Write-Output "$root\RestoreManifest.json"
