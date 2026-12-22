# Ephemeral GitHub-hosted runners only. Never bootstrap the user's workstation.
$ErrorActionPreference = 'Stop'
if ($env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or !$env:GITHUB_PATH) { throw 'Expected a GitHub-hosted runner' }
$source = 'https://github.com/jrsoftware/issrc/releases/download/is-6_7_4/innosetup-6.7.4.exe'
$expected = 'a549929319f9120716677c685535ca4671e4b937b5fdc87e2585f32d8eb30e8c'
$installer = Join-Path $env:RUNNER_TEMP 'innosetup-6.7.4.exe'
$folder = Join-Path $env:RUNNER_TEMP 'Kapsel-Inno'
Invoke-WebRequest -Uri $source -OutFile $installer
if ((Get-FileHash $installer -Algorithm SHA256).Hash -ne $expected) { throw 'Inno Setup SHA-256 mismatch' }
$sig = Get-AuthenticodeSignature $installer
if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch '^CN=Pyrsys B\.V\.,') { throw 'Unverified Inno Setup publisher' }
$argsList = '/CURRENTUSER','/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-','/NOICONS','/MERGETASKS="!desktopicon,!fileassoc,!addtopath"',('/DIR="' + $folder + '"')
$p = Start-Process $installer -ArgumentList $argsList -Wait -PassThru
if ($p.ExitCode -ne 0 -or !(Test-Path (Join-Path $folder 'ISCC.exe'))) { throw 'Inno Setup installation failed' }
$folder | Out-File -FilePath $env:GITHUB_PATH -Encoding utf8 -Append
