# Generates C# and Pydantic types from contracts/*.schema.json.
#   -Check  Regenerate, then fail if any generated file changed (CI uses this to catch stale generated code).
param([switch]$Check)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$csharpOut = "services/api/HauntOps.Contracts/Generated/Contracts.g.cs"
$pythonOut = "services/ai-worker/hauntops_worker/contracts/generated"

# Hash file contents with normalized line endings, so a Git checkout that converts LF to CRLF is not reported as stale.
function Get-Fingerprint {
    $files = @(Get-Item $csharpOut -ErrorAction SilentlyContinue) +
             @(Get-ChildItem $pythonOut -Recurse -File -Filter *.py -ErrorAction SilentlyContinue)
    if ($files.Count -eq 0) { return "missing" }
    $sha = [System.Security.Cryptography.SHA256]::Create()
    ($files | Sort-Object FullName | ForEach-Object {
        $text = [System.IO.File]::ReadAllText($_.FullName) -replace "`r`n", "`n"
        $hash = [System.BitConverter]::ToString($sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($text)))
        "$($_.Name):$hash"
    }) -join ","
}
$before = Get-Fingerprint

dotnet run --project tools/contract-codegen -c Release -- contracts $csharpOut
if ($LASTEXITCODE -ne 0) { throw "C# generation failed." }

if (Test-Path $pythonOut) { Remove-Item -Recurse -Force $pythonOut }
# One Pydantic v2 module per schema, written into a package directory.
# Pinned to Python 3.12 because the generator does not support newer interpreters yet.
uvx --python 3.12 --from "datamodel-code-generator==0.28.5" datamodel-codegen `
    --input contracts --input-file-type jsonschema `
    --output $pythonOut --output-model-type pydantic_v2.BaseModel `
    --disable-timestamp --use-annotated --target-python-version 3.12 `
    --formatters black --use-standard-collections --use-union-operator
if ($LASTEXITCODE -ne 0) { throw "Python generation failed." }
Get-ChildItem $pythonOut -Recurse -File -Filter *.py | ForEach-Object {
    $text = [System.IO.File]::ReadAllText($_.FullName) -replace "`r`n", "`n"
    [System.IO.File]::WriteAllText($_.FullName, $text)
}

if ($Check) {
    if ($before -ne (Get-Fingerprint)) {
        Write-Error "Generated contract code is stale. Run scripts/generate-contracts.ps1 and commit the result."
        exit 1
    }
    Write-Host "Generated contract code is up to date."
}
