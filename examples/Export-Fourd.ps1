#Requires -Version 7.4
<#
.SYNOPSIS
Writes the result of a query on a 4D database to a CSV file.

.EXAMPLE
./Export-Fourd.ps1 -Package ./Fourd.Data.0.1.0.nupkg -ConnectionString 'Host=localhost;Username=Designer' -Query 'SELECT * FROM Customers' -Path customers.csv
#>
param(
	# Fourd.Data as downloaded
	[Parameter(Mandatory)][string]$Package,
	[Parameter(Mandatory)][string]$ConnectionString,
	[Parameter(Mandatory)][string]$Query,
	# Values for the question marks in the query
	[object[]]$Values = @(),
	# The CSV file to write
	[Parameter(Mandatory)][string]$Path
)
$ErrorActionPreference = 'Stop'

# The native library is found if it is in the same folder as the assembly.
$os = if ($IsWindows) { 'win' } elseif ($IsMacOS) { 'osx' } else { 'linux' }
$arch = [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString().ToLowerInvariant()
$folder = Join-Path ([IO.Path]::GetTempPath()) "$((Get-Item $Package).BaseName)-$((Get-FileHash $Package).Hash.Substring(0, 16))"
if (-not (Test-Path "$folder/Fourd.Data.dll")) {
	New-Item -ItemType Directory -Force $folder | Out-Null
	$zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path $Package))
	try {
		foreach ($entry in $zip.Entries) {
			if ($entry.FullName -like "runtimes/$os-$arch/native/*" -or $entry.FullName -eq 'lib/net8.0/Fourd.Data.dll') {
				[IO.Compression.ZipFileExtensions]::ExtractToFile($entry, "$folder/$($entry.Name)", $true)
			}
		}
	}
	finally {
		$zip.Dispose()
	}
}
Add-Type -Path "$folder/Fourd.Data.dll"

$connection = [Fourd.Data.FourdConnection]::new($ConnectionString)
try {
	$connection.Open()
	$command = $connection.CreateCommand()
	$command.CommandText = $Query
	foreach ($value in $Values) {
		$null = $command.Parameters.AddWithValue('', $value)
	}
	$reader = $command.ExecuteReader()
	$names = @(0..($reader.FieldCount - 1) | ForEach-Object { $reader.GetName($_) })
	& {
		while ($reader.Read()) {
			$row = [ordered]@{}
			for ($i = 0; $i -lt $names.Count; $i++) {
				$row[$names[$i]] = $reader.GetValue($i)
			}
			[pscustomobject]$row
		}
	} | Export-Csv -Path $Path -Encoding utf8
	$reader.Close()
}
finally {
	$connection.Dispose()
}
