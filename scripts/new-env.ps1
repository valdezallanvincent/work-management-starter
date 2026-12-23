# Creates the files with local secrets: .env for Docker Compose and secrets.env for Kubernetes.
# Every value is random. A file that already exists is left alone.
# Works in Windows PowerShell 5.1 and later on Windows. Elsewhere, use scripts/new-env.sh.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

function New-RandomText {
    $bytes = New-Object byte[] 48
    $random = [Security.Cryptography.RandomNumberGenerator]::Create()
    $random.GetBytes($bytes)
    $random.Dispose()
    ([Convert]::ToBase64String($bytes) -replace '[^A-Za-z0-9]').Substring(0, 24)
}

# ES256 private key: PKCS#8, base64 on one line.
function New-PrivateKey {
    $settings = New-Object Security.Cryptography.CngKeyCreationParameters
    $settings.ExportPolicy = [Security.Cryptography.CngExportPolicies]::AllowPlaintextExport
    # Without a name, Windows keeps the key in memory only. A plain $null would arrive as an empty name.
    $key = [Security.Cryptography.CngKey]::Create([Security.Cryptography.CngAlgorithm]::ECDsaP256, [NullString]::Value, $settings)
    try {
        [Convert]::ToBase64String($key.Export([Security.Cryptography.CngKeyBlobFormat]::Pkcs8PrivateBlob))
    }
    finally {
        $key.Dispose()
    }
}

# SQL Server wants upper case, lower case, digits and a symbol.
$sqlPassword = "Sql-$(New-RandomText)-7"
$demoPassword = "Demo-$(New-RandomText)"
$privateKey = New-PrivateKey

function New-SecretsFile($Template, $Target, $KeySetting, $PasswordSetting) {
    $path = Join-Path $root $Target
    if (Test-Path $path) {
        Write-Host "$Target already exists and was not changed."
        return
    }
    $values = @{ MSSQL_SA_PASSWORD = $sqlPassword; $KeySetting = $privateKey; $PasswordSetting = $demoPassword }
    $lines = foreach ($line in [IO.File]::ReadAllLines((Join-Path $root $Template))) {
        $name = $line.Split('=')[0]
        if ($values.ContainsKey($name)) { "$name=$($values[$name])" } else { $line }
    }
    # Not Set-Content: Windows PowerShell would add a byte order mark or Windows line endings, which end up in the values.
    [IO.File]::WriteAllText($path, ($lines -join "`n") + "`n")
    Write-Host "Created $Target. The password of the demo accounts is on the line $PasswordSetting."
}

New-SecretsFile '.env.example' '.env' 'JWT_PRIVATE_KEY' 'SEED_DEFAULT_PASSWORD'
New-SecretsFile 'k8s/overlays/local/secrets.env.example' 'k8s/overlays/local/secrets.env' 'Jwt__PrivateKey' 'Seed__DefaultPassword'
