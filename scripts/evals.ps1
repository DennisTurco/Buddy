# Runs the prompt cases on the local model (Ollama, free), skipping the ones for Claude, and says what changed since
# the last run. Before a release, or after editing a prompt: .\scripts\evals.ps1 [-Filter people/] [-All]
param([string]$Filter = '', [switch]$All)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
try {
    Invoke-RestMethod -Uri 'http://localhost:11434/api/tags' -TimeoutSec 3 | Out-Null
} catch {
    Write-Host 'Ollama non risponde su localhost:11434: avvialo (ollama serve) e riprova.'
    exit 1
}

$arguments = @('run', '--project', (Join-Path $root 'tests\Buddy.Evals'), '--')
if (-not $All) { $arguments += '--local-only' }
if ($Filter) { $arguments += @('--filter', $Filter) }
dotnet @arguments
exit $LASTEXITCODE