<# : batch portion
@echo off
chcp 65001 >nul
powershell -NoProfile -ExecutionPolicy Bypass -STA -Command "$f='%~f0'; iex ((Get-Content -LiteralPath $f -Encoding UTF8) -join [char]10)"
exit /b
#>
# ---------------------------------------------------------------------------
# BPSR 종합툴 설치
#  1. 스텔라 런처 설정(%APPDATA%\stellar-launcher\settings.json)에서 연결된 게임 목록을 읽는다
#  2. 설치할 게임을 고른다 (여러 개 가능)
#  3. GitHub 최신 Release 의 Stellar.Toolkit.dll 을 받아 각 게임의 stellar\plugins\toolkit\ 에 넣는다
#     (받기 실패하면 이 파일 옆의 Stellar.Toolkit.dll 을 쓴다)
# ---------------------------------------------------------------------------
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
[System.Windows.Forms.Application]::EnableVisualStyles()
$Title = 'BPSR 종합툴 설치'
$Repo = 'Atriel1999/bpsr_comprehensive-tool'
function Msg([string]$t, [string]$icon = 'Information') {
    [void][System.Windows.Forms.MessageBox]::Show($t, $Title, [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::$icon)
}

# 1) 스텔라 런처 확인
$settings = Join-Path $env:APPDATA 'stellar-launcher\settings.json'
if (-not (Test-Path -LiteralPath $settings)) {
    Msg "스텔라 런처가 설치되어 있지 않아요.`n`n먼저 스텔라 런처를 설치하고 게임을 연결한 뒤 다시 실행해 주세요." 'Warning'
    return
}
try { $cfg = Get-Content -LiteralPath $settings -Raw -Encoding UTF8 | ConvertFrom-Json }
catch { Msg "스텔라 런처 설정을 읽지 못했어요.`n$($_.Exception.Message)" 'Error'; return }

$clients = @()
foreach ($c in @($cfg.clients)) {
    $d = [string]$c.gameMiniDir
    if ([string]::IsNullOrWhiteSpace($d)) { continue }
    $d = $d.TrimEnd('\')
    if (-not (Test-Path -LiteralPath $d)) { continue }
    $hasStellar = Test-Path -LiteralPath (Join-Path $d 'stellar')
    $clients += [pscustomobject]@{ Name = [string]$c.name; Dir = $d; Stellar = $hasStellar }
}
if ($clients.Count -eq 0) {
    Msg "스텔라 런처에 연결된 게임을 찾지 못했어요.`n`n스텔라 런처에서 게임을 먼저 연결해 주세요." 'Warning'
    return
}

# 2) 설치할 게임 고르기
$form = New-Object System.Windows.Forms.Form
$form.Text = $Title; $form.StartPosition = 'CenterScreen'; $form.FormBorderStyle = 'FixedDialog'
$form.MaximizeBox = $false; $form.MinimizeBox = $false
$form.ClientSize = New-Object System.Drawing.Size(640, 300)
$form.Font = New-Object System.Drawing.Font('Malgun Gothic', 9)
$lbl = New-Object System.Windows.Forms.Label
$lbl.Text = "스텔라 런처에 연결된 게임이에요. 종합툴을 설치할 게임을 골라 주세요 (여러 개 가능)."
$lbl.Location = New-Object System.Drawing.Point(14, 14); $lbl.Size = New-Object System.Drawing.Size(612, 20)
$list = New-Object System.Windows.Forms.CheckedListBox
$list.Location = New-Object System.Drawing.Point(14, 42); $list.Size = New-Object System.Drawing.Size(612, 190)
$list.CheckOnClick = $true; $list.HorizontalScrollbar = $true
foreach ($c in $clients) {
    $tag = if ($c.Stellar) { '' } else { '   (스텔라 미설치 게임)' }
    [void]$list.Items.Add("$($c.Name)   —   $($c.Dir)$tag", [bool]$c.Stellar)
}
$ok = New-Object System.Windows.Forms.Button
$ok.Text = '설치'; $ok.Location = New-Object System.Drawing.Point(430, 250); $ok.Size = New-Object System.Drawing.Size(95, 32)
$ok.DialogResult = [System.Windows.Forms.DialogResult]::OK
$cancel = New-Object System.Windows.Forms.Button
$cancel.Text = '취소'; $cancel.Location = New-Object System.Drawing.Point(531, 250); $cancel.Size = New-Object System.Drawing.Size(95, 32)
$cancel.DialogResult = [System.Windows.Forms.DialogResult]::Cancel
$form.Controls.AddRange(@($lbl, $list, $ok, $cancel))
$form.AcceptButton = $ok; $form.CancelButton = $cancel
if ($form.ShowDialog() -ne [System.Windows.Forms.DialogResult]::OK) { return }
$chosen = @()
foreach ($i in $list.CheckedIndices) { $chosen += $clients[$i] }
if ($chosen.Count -eq 0) { Msg '선택한 게임이 없어요.' 'Warning'; return }

# 3) 최신 종합툴 받기 (실패하면 옆의 파일)
$dll = $null; $ver = ''
try {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $rel = Invoke-RestMethod -UseBasicParsing -Uri "https://api.github.com/repos/$Repo/releases/latest" -Headers @{ 'User-Agent' = 'BPSR-Toolkit-Installer' }
    $asset = @($rel.assets) | Where-Object { $_.name -eq 'Stellar.Toolkit.dll' } | Select-Object -First 1
    if ($asset) {
        $tmp = Join-Path $env:TEMP 'Stellar.Toolkit.dll'
        Invoke-WebRequest -UseBasicParsing -Uri $asset.browser_download_url -OutFile $tmp -Headers @{ 'User-Agent' = 'BPSR-Toolkit-Installer' }
        $dll = $tmp; $ver = [string]$rel.tag_name
    }
} catch { }
if (-not $dll) {
    $local = Join-Path (Split-Path -Parent $f) 'Stellar.Toolkit.dll'
    if (Test-Path -LiteralPath $local) { $dll = $local; $ver = '(옆의 파일)' }
}
if (-not $dll) {
    Msg "종합툴 파일을 받지 못했어요.`n인터넷 연결을 확인하거나, Releases 에서 Stellar.Toolkit.dll 을 받아 이 설치 파일 옆에 두고 다시 실행해 주세요." 'Error'
    return
}

# 4) 설치
$lines = @()
foreach ($c in $chosen) {
    $to = Join-Path $c.Dir 'stellar\plugins\toolkit'
    try {
        if (-not $c.Stellar) { throw '이 게임에는 스텔라가 설치되어 있지 않아요 (스텔라 런처에서 모드 켜기)' }
        New-Item -ItemType Directory -Force -Path $to | Out-Null
        Copy-Item -LiteralPath $dll -Destination (Join-Path $to 'Stellar.Toolkit.dll') -Force
        $lines += "✔ $($c.Name)"
    } catch {
        $m = $_.Exception.Message
        if ($m -match 'being used|사용 중|another process') { $m = '게임이 켜져 있어요. 게임을 끄고 다시 설치해 주세요' }
        $lines += "✘ $($c.Name): $m"
    }
}
Msg ("종합툴 $ver 설치 결과`n`n" + ($lines -join "`n") + "`n`n게임을 켜고 런처에서 '종합툴'을 여세요.")
