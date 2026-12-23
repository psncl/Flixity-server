# Saves the app's secrets in Key Vault. Asks for each one without showing it.
# Leave one blank to keep the value already in the vault.
param(
    [Parameter(Mandatory)] [string] $Vault,
    [Parameter(Mandatory)] [string] $Server
)

$ErrorActionPreference = "Stop"

function Read-Secret([string] $Prompt) {
    $secure = Read-Host $Prompt -AsSecureString
    (New-Object System.Net.NetworkCredential("", $secure)).Password
}

# Passes the value in a temporary file: on the command line, cmd.exe (which runs az) would change
# characters such as % and &, and other programs could see it.
function Save-Secret([string] $Name, [string] $Value) {
    $file = [System.IO.Path]::GetTempFileName()
    try {
        [System.IO.File]::WriteAllText($file, $Value)   # UTF-8 with no BOM or trailing newline
        az keyvault secret set --vault-name $Vault --name $Name --file $file --encoding utf-8 --query name --output tsv
        if ($LASTEXITCODE -ne 0) { throw "Could not save $Name." }
    }
    finally {
        Remove-Item $file
    }
}

$password = Read-Secret "flixity_app password"
if ($password) {
    # The builder quotes passwords that contain ; or quotes.
    $builder = New-Object System.Data.Common.DbConnectionStringBuilder
    $builder.Add("Host", "$Server.postgres.database.azure.com")
    $builder.Add("Database", "flixity")
    $builder.Add("Username", "flixity_app")
    $builder.Add("Password", $password)
    $builder.Add("SSL Mode", "VerifyFull")
    Save-Secret "db-connection" $builder.ToString()
}

$openAiKey = Read-Secret "OpenAI API key"
if ($openAiKey) { Save-Secret "openai-api-key" $openAiKey }

$omdbKey = Read-Secret "OMDb API key"
if ($omdbKey) { Save-Secret "omdb-api-key" $omdbKey }
