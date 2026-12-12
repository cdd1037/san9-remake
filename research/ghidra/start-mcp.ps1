# Run in the foreground. Ctrl+C releases the project lock.
[CmdletBinding()]
param(
    [string]$GhidraPath = $(if ($env:GHIDRA_INSTALL_DIR) { $env:GHIDRA_INSTALL_DIR } else { 'C:\home\app\ghidra_12.2_PUBLIC' }),
    [string]$JavaPath = $env:JAVA_HOME
)

$ErrorActionPreference = 'Stop'
$port = 19009
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$config = Join-Path $root '.codex/config.toml'
$project = Join-Path $root 'research/analysis/ghidra/San9.gpr'
$scripts = Join-Path $root 'local/generated/research/ghidra/.venv/Scripts'
$python = Join-Path $scripts 'python.exe'
$server = Join-Path $scripts 'mecha_ghidra.exe'
foreach ($file in @($project, $python, $server, (Join-Path $JavaPath 'bin/java.exe'), (Join-Path $GhidraPath 'ghidraRun.bat'))) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) {
        throw "Missing file: $file"
    }
}

# Keep the project-specific bearer token in ignored local config only.
$token = @'
import secrets
import sys
import tomllib
from pathlib import Path

path = Path(sys.argv[1])
path.parent.mkdir(exist_ok=True)
config = tomllib.loads(path.read_text(encoding="utf-8-sig")) if path.exists() else {}
server = config.get("mcp_servers", {}).get("mecha_ghidra")
url = f"http://127.0.0.1:{sys.argv[2]}/mcp"
if server is None:
    token = secrets.token_hex(32)
    with path.open("a", encoding="utf-8", newline="\n") as stream:
        stream.write(f'\n[mcp_servers.mecha_ghidra]\nurl = "{url}"\n')
        stream.write(f'http_headers = {{ Authorization = "Bearer {token}" }}\n')
        stream.write("startup_timeout_sec = 30\ntool_timeout_sec = 90\n")
else:
    scheme, _, token = server.get("http_headers", {}).get("Authorization", "").partition(" ")
    if server.get("url") != url or scheme.lower() != "bearer" or not token.strip():
        sys.exit("Check [mcp_servers.mecha_ghidra] in .codex/config.toml.")
print(token.strip())
'@ | & $python - $config $port
if ($LASTEXITCODE -ne 0 -or -not $token) {
    throw 'Cannot load the local Mecha Ghidra configuration.'
}

$previousJava = $env:JAVA_HOME
$previousToken = $env:SAN9_MECHA_MCP_TOKEN
try {
    $env:JAVA_HOME = $JavaPath
    $env:SAN9_MECHA_MCP_TOKEN = $token
    & $server --backend headless --ghidra-path $GhidraPath --project-location $project --open /San9PK.exe `
        --transport http --host 127.0.0.1 --port $port --path /mcp --auth-token-env SAN9_MECHA_MCP_TOKEN
    if ($LASTEXITCODE -ne 0) {
        throw "Mecha Ghidra exited with code $LASTEXITCODE."
    }
} finally {
    $env:JAVA_HOME = $previousJava
    $env:SAN9_MECHA_MCP_TOKEN = $previousToken
}
