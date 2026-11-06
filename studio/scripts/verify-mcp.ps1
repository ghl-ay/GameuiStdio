# Game UI Studio MCP 手动验证脚本
# 用法：
#   powershell -ExecutionPolicy Bypass -File studio\scripts\verify-mcp.ps1
#   powershell -ExecutionPolicy Bypass -File studio\scripts\verify-mcp.ps1 -BaseUrl http://192.168.1.10:8191 -Token <你的Token>
# 可选：-CreateProject 额外创建一个测试项目（默认只做只读检查）
param(
    [string]$BaseUrl = "http://127.0.0.1:8191",
    [string]$Token = "",
    [switch]$CreateProject
)

$ErrorActionPreference = "Stop"
$script:SessionId = $null
$failures = 0

function Invoke-Mcp([int]$Id, [string]$Method, [object]$Params) {
    $headers = @{ "Content-Type" = "application/json; charset=utf-8" }
    if ($script:SessionId) { $headers["Mcp-Session-Id"] = $script:SessionId }
    if ($Token) { $headers["Authorization"] = "Bearer $Token" }
    $body = @{ jsonrpc = "2.0"; id = $Id; method = $Method; params = $Params } | ConvertTo-Json -Depth 10
    $resp = Invoke-WebRequest -Uri "$BaseUrl/mcp" -Method Post -Headers $headers -Body $body -UseBasicParsing
    if ($resp.Headers["Mcp-Session-Id"]) { $script:SessionId = @($resp.Headers["Mcp-Session-Id"])[0] }
    return $resp.Content | ConvertFrom-Json
}

function Check([string]$Name, [bool]$Ok, [string]$Detail) {
    if ($Ok) { Write-Host "  [通过] $Name" -ForegroundColor Green }
    else { Write-Host "  [失败] $Name  $Detail" -ForegroundColor Red; $script:failures += 1 }
    if ($Detail -and -not $Ok) { }
}

Write-Host "== Game UI Studio MCP 手动验证 ==" -ForegroundColor Cyan
Write-Host "端点: $BaseUrl/mcp"

# 1. initialize
try {
    $init = Invoke-Mcp 1 "initialize" @{
        protocolVersion = "2025-06-18"; capabilities = @{}; clientInfo = @{ name = "manual-verify"; version = "0" }
    }
    Check "initialize 握手" ($null -ne $init.result.serverInfo) ($init | ConvertTo-Json -Depth 5)
    Write-Host "  协议版本: $($init.result.protocolVersion)  服务: $($init.result.serverInfo.name) $($init.result.serverInfo.version)"
    Write-Host "  会话: $($script:SessionId)"
} catch {
    Write-Host "  [失败] initialize 握手  $($_.Exception.Message)" -ForegroundColor Red
    Write-Host "请确认 GameUIStudioHost.exe 正在运行。" -ForegroundColor Yellow
    exit 1
}

# 2. tools/list
try {
    $list = Invoke-Mcp 2 "tools/list" @{}
    $tools = @($list.result.tools)
    Check "tools/list" ($tools.Count -ge 20) "实际 $($tools.Count) 个"
    Write-Host "  工具数: $($tools.Count)"
    Write-Host "  清单: $($tools.name -join ', ')"
} catch {
    Check "tools/list" $false $_.Exception.Message
}

# 3. studio_health
try {
    $health = Invoke-Mcp 3 "tools/call" @{ name = "studio_health"; arguments = @{} }
    $payload = $health.result.content[0].text | ConvertFrom-Json
    Check "studio_health 调用" ($null -ne $payload.ok) ($health.result | ConvertTo-Json -Depth 5)
    Write-Host "  ComfyUI 就绪: $($payload.ok)  $($payload.message)"
} catch {
    Check "studio_health 调用" $false $_.Exception.Message
}

# 4. studio_list_projects（取第一个项目）
$firstProjectId = $null
try {
    $projects = Invoke-Mcp 4 "tools/call" @{ name = "studio_list_projects"; arguments = @{} }
    $payload = $projects.result.content[0].text | ConvertFrom-Json
    $firstProjectId = $payload[0].id
    Check "studio_list_projects 调用" ($payload.Count -ge 1) "项目数 $($payload.Count)"
    Write-Host "  项目: $($payload[0].name) ($($payload[0].id))，共 $($payload.Count) 个"
} catch {
    Check "studio_list_projects 调用" $false $_.Exception.Message
}

# 5. 可选：建一个测试项目
if ($CreateProject) {
    try {
        $stamp = Get-Date -Format "MMdd-HHmmss"
        $created = Invoke-Mcp 5 "tools/call" @{ name = "studio_create_project"; arguments = @{ name = "手动验证 $stamp" } }
        $payload = $created.result.content[0].text | ConvertFrom-Json
        $firstProjectId = $payload.id
        Check "studio_create_project 调用" ($null -ne $payload.id) ""
        Write-Host "  已创建: $($payload.name) ($($payload.id)) —— 可在创作台删除"
    } catch {
        Check "studio_create_project 调用" $false $_.Exception.Message
    }
}

# 6. 任务列表（如有项目）
if ($firstProjectId) {
    try {
        $jobs = Invoke-Mcp 6 "tools/call" @{ name = "studio_list_jobs"; arguments = @{ projectId = $firstProjectId; limit = 5 } }
        $payload = $jobs.result.content[0].text | ConvertFrom-Json
        Check "studio_list_jobs 调用" ($null -ne $payload) ""
        Write-Host "  最近任务数: $($payload.Count)"
    } catch {
        Check "studio_list_jobs 调用" $false $_.Exception.Message
    }
}

Write-Host ""
if ($failures -eq 0) {
    Write-Host "结果：全部通过 [PASS]" -ForegroundColor Green
    exit 0
} else {
    Write-Host "结果：$failures 项失败 [FAIL]" -ForegroundColor Red
    exit 1
}
