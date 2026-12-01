<#
.SYNOPSIS
  Runs a READ-ONLY SQL script against the database configured for the API in .NET user secrets
  (ConnectionStrings:Default, UserSecretsId gba-tradelicense-api) and writes each result set to CSV.

.DESCRIPTION
  Safety:
    - The connection string is read from the local user-secrets store and is never printed.
    - Scripts containing data- or schema-changing statements are refused before connecting.
    - Everything runs inside a transaction that is always rolled back.
    - ApplicationIntent=ReadOnly is requested.
  Use it to verify the target (server / database name) and to export definitions before any change.

.EXAMPLE
  .\Invoke-ReadOnlySql.ps1 -SqlFile ..\Renewal_Schema_Export_ReadOnly.sql -OutDir C:\temp\renewal-schema
#>
param(
    [Parameter(Mandatory = $true)] [string] $SqlFile,
    [Parameter(Mandatory = $true)] [string] $OutDir
)
$ErrorActionPreference = 'Stop'

$secrets = Join-Path $env:APPDATA 'Microsoft\UserSecrets\gba-tradelicense-api\secrets.json'
if (-not (Test-Path $secrets)) {
    throw "No user secrets found for gba-tradelicense-api ($secrets). Set ConnectionStrings:Default first."
}
$cs = (Get-Content -Raw $secrets | ConvertFrom-Json).'ConnectionStrings:Default'
if ([string]::IsNullOrWhiteSpace($cs)) { throw 'ConnectionStrings:Default is not set in user secrets.' }

$sql = Get-Content -Raw $SqlFile
# Strip comments and string literals before looking for write statements.
$code = [regex]::Replace($sql, "(?s)/\*.*?\*/|--[^\r\n]*|'(?:[^']|'')*'", ' ')
$forbidden = '\b(INSERT|UPDATE|DELETE|MERGE|TRUNCATE|DROP|ALTER|CREATE|EXEC|EXECUTE|GRANT|REVOKE|DENY|BACKUP|RESTORE|DBCC|SHUTDOWN|KILL)\b'
$hit = [regex]::Match($code, $forbidden, 'IgnoreCase')
if ($hit.Success) { throw "Refusing to run: the script contains '$($hit.Value)'. Only read-only SELECT scripts are allowed." }

$builder = New-Object System.Data.SqlClient.SqlConnectionStringBuilder($cs)
$builder['ApplicationIntent'] = 'ReadOnly'
$conn = New-Object System.Data.SqlClient.SqlConnection($builder.ConnectionString)
New-Item -ItemType Directory -Force $OutDir | Out-Null
try {
    $conn.Open()
    $tx = $conn.BeginTransaction()
    try {
        $cmd = $conn.CreateCommand()
        $cmd.Transaction = $tx
        $cmd.CommandText = $sql
        $cmd.CommandTimeout = 120
        $reader = $cmd.ExecuteReader()
        $set = 0
        # DataTable.Load reads one result set, moves to the next, and closes the reader after the last.
        while (-not $reader.IsClosed) {
            $set++
            $table = New-Object System.Data.DataTable
            $table.Load($reader)
            $file = Join-Path $OutDir ('{0:D2}.csv' -f $set)
            $table | Export-Csv -NoTypeInformation -Encoding UTF8 $file
            Write-Output ('result set {0}: {1} rows -> {2}' -f $set, $table.Rows.Count, $file)
        }
    }
    finally {
        $tx.Rollback()   # nothing is ever committed
    }
}
finally {
    $conn.Dispose()
}
