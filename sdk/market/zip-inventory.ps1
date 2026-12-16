param([Parameter(Mandatory)][string]$Path)
$ErrorActionPreference = 'Stop'
$zip = [IO.Compression.ZipFile]::OpenRead($Path)
try {
    $files = @{}
    foreach ($entry in $zip.Entries) {
        $stream = $entry.Open()
        try {
            $files.Add($entry.FullName, [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)).ToLowerInvariant())
        } finally { $stream.Dispose() }
    }
    ConvertTo-Json -InputObject $files -Compress
} finally { $zip.Dispose() }
