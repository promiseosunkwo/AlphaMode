param([Parameter(Mandatory)][string]$Manifest,
      [string]$AuditDirectory = "$env:TEMP\AlphaMode-GateA")
$ErrorActionPreference = 'Stop'
$run = Get-Content -LiteralPath $Manifest -Raw | ConvertFrom-Json
$root = Split-Path -Parent (Resolve-Path -LiteralPath $Manifest)
$server = 'DESKTOP-A8BADGT\MSSQLSERVER02'
if ($run.RunId -notmatch '^\d{8}T\d{6}Z$' -or $run.Database -cne "AlphaModeGateC_$($run.RunId)" -or
    $run.Server -cne $server -or $run.Source -cne 'AlphaModeDb') { throw 'Unexpected Gate C manifest.' }
$actual = Get-Content -LiteralPath "$root\Provisioned.json" -Raw | ConvertFrom-Json
if ($actual.RunId -ne $run.RunId -or $actual.Database -ne $run.Database -or $actual.Players.Count -ne 40 -or
    $actual.Status -ne 'Draft' -or $actual.ResultsEnabled) { throw 'Unexpected provisioning manifest.' }
foreach ($id in @($actual.GameId,$actual.TournamentId,$actual.AdminId) + @($actual.Players | ForEach-Object { $_.Id; $_.ProfileId })) {
    if ($id -notmatch '^[0-9a-fA-F-]{36}$') { throw 'Malformed entity identifier.' }
}
$keys = ($actual.Players | ForEach-Object { "N'$($_.Id)'" }) -join ','
$profiles = ($actual.Players | ForEach-Object { "N'$($_.ProfileId)'" }) -join ','
@"
SET NOCOUNT ON;
SET LOCK_TIMEOUT 5000;
IF DB_NAME() <> N'$($run.Database)' OR CONVERT(nvarchar(128),SERVERPROPERTY('ServerName'))<>N'$server' THROW 51000,'Wrong verification target',1;
DECLARE @t sysname,@q nvarchar(max),@cols nvarchar(max),@order nvarchar(max),@join nvarchar(max),@sql nvarchar(max),
    @sourceHash varbinary(32),@cloneHash varbinary(32),@sourceCount bigint,@cloneCount bigint,@added bigint,@expected bigint;
DECLARE @tables table(Name sysname PRIMARY KEY, Added int NOT NULL);
INSERT @tables VALUES
(N'AspNetRoles',0),(N'AspNetUserRoles',41),(N'AspNetUsers',41),(N'AspNetUserClaims',0),
(N'AspNetRoleClaims',0),(N'AspNetUserLogins',0),(N'AspNetUserTokens',0),
(N'AuditLogs',0),(N'FootballRatingHistories',0),(N'Games',1),(N'Matches',0),(N'MatchScores',0),
(N'Notifications',0),(N'Payments',0),(N'Players',40),(N'PrizeDistributions',0),(N'PrizePools',0),
(N'QualificationAssignments',0),(N'QualificationExclusions',0),(N'QualificationRounds',0),(N'Rankings',0),
(N'TournamentRegistrations',0),(N'Tournaments',1),(N'TournamentStageParticipants',0),(N'TournamentStages',2),
(N'TournamentStandings',0),(N'ChampionshipRounds',0),(N'ChampionshipBracketNodes',0),(N'ChampionshipExclusions',0);
DECLARE history CURSOR LOCAL FAST_FORWARD FOR SELECT Name,Added FROM @tables ORDER BY Name;
OPEN history;
FETCH NEXT FROM history INTO @t,@expected;
WHILE @@FETCH_STATUS=0
BEGIN
    SET @q=N'dbo.'+QUOTENAME(@t);
    SELECT @cols=STRING_AGG(CONVERT(nvarchar(max),N'c.'+QUOTENAME(name)),N',') WITHIN GROUP(ORDER BY column_id)
        FROM sys.columns WHERE object_id=OBJECT_ID(@q,'U');
    SELECT @order=STRING_AGG(CONVERT(nvarchar(max),N'c.'+QUOTENAME(c.name)),N',') WITHIN GROUP(ORDER BY ic.key_ordinal),
           @join=STRING_AGG(CONVERT(nvarchar(max),N'c.'+QUOTENAME(c.name)+N'=b.'+QUOTENAME(c.name)),N' AND ') WITHIN GROUP(ORDER BY ic.key_ordinal)
        FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id
        JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
        WHERE i.object_id=OBJECT_ID(@q,'U') AND i.is_primary_key=1 AND ic.key_ordinal>0;
    IF @cols IS NULL OR @order IS NULL THROW 51001,'Missing historical table or primary key',1;
    SET @sql=N'SELECT @sh=HASHBYTES(''SHA2_256'',COALESCE((SELECT '+@cols+N' FROM AlphaModeDb.'+@q+
        N' c ORDER BY '+@order+N' FOR JSON PATH, INCLUDE_NULL_VALUES),N''[]'')), @sn=(SELECT COUNT_BIG(*) FROM AlphaModeDb.'+@q+
        N'); SELECT @ch=HASHBYTES(''SHA2_256'',COALESCE((SELECT '+@cols+N' FROM '+@q+N' c WHERE EXISTS(SELECT 1 FROM AlphaModeDb.'+
        @q+N' b WHERE '+@join+N') ORDER BY '+@order+N' FOR JSON PATH, INCLUDE_NULL_VALUES),N''[]'')), @cn=(SELECT COUNT_BIG(*) FROM '+
        @q+N' c WHERE EXISTS(SELECT 1 FROM AlphaModeDb.'+@q+N' b WHERE '+@join+N')), @an=(SELECT COUNT_BIG(*) FROM '+@q+N');';
    EXEC sp_executesql @sql,N'@sh varbinary(32) OUTPUT,@ch varbinary(32) OUTPUT,@sn bigint OUTPUT,@cn bigint OUTPUT,@an bigint OUTPUT',
        @sourceHash OUTPUT,@cloneHash OUTPUT,@sourceCount OUTPUT,@cloneCount OUTPUT,@added OUTPUT;
    SELECT @t AS TableName,@sourceCount AS Historical,@cloneCount AS Preserved,@added-@cloneCount AS Added,CONVERT(char(64),@cloneHash,2) AS SHA256;
    IF @sourceHash<>@cloneHash OR @sourceCount<>@cloneCount OR @added-@cloneCount<>@expected
        THROW 51002,'Historical mismatch or unexpected generated rows',1;
    FETCH NEXT FROM history INTO @t,@expected;
END;
CLOSE history;
DEALLOCATE history;
IF (SELECT COUNT(*) FROM dbo.AspNetUsers WHERE Id IN ($keys,N'$($actual.AdminId)'))<>41 OR
   (SELECT COUNT(*) FROM dbo.Players WHERE Id IN ($profiles) AND UserId IN ($keys) AND IsActive=1)<>40 OR
   NOT EXISTS(SELECT 1 FROM dbo.Games WHERE Id='$($actual.GameId)' AND IsActive=1) OR
   NOT EXISTS(SELECT 1 FROM dbo.Tournaments WHERE Id='$($actual.TournamentId)' AND GameId='$($actual.GameId)' AND Status=0 AND EntryMode=1 AND EntryFee=0)
    THROW 51003,'Generated records do not match the manifest',1;
"@ | Set-Content "$root\VerifyHistory.sql" -Encoding ASCII
& sqlcmd -S $server -d AlphaModeDb -E -C -b -h -1 -W -s '|' -v ExpectedDatabase=AlphaModeDb -i "$AuditDirectory\HistoricalBaseline.readonly.sql" -o "$root\SourceAfter.psv"
if ($LASTEXITCODE -or (Get-FileHash "$root\SourceAfter.psv").Hash -ne $run.HistoricalSha256) { throw 'Source historical checksum changed.' }
& sqlcmd -S $server -d $run.Database -E -C -b -h -1 -W -s '|' -i "$root\VerifyHistory.sql" -o "$root\HistoricalPreservation.psv"
if ($LASTEXITCODE) { throw "Historical reconciliation failed. Inspect $root\HistoricalPreservation.psv." }
Write-Output "$root\HistoricalPreservation.psv"
