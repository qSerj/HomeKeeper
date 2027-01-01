$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $changes = git status --porcelain -- .
    if ($LASTEXITCODE -ne 0 -or $changes) { throw 'Commit Android changes first.' }
    $sha = git rev-parse HEAD
    if ($LASTEXITCODE -ne 0) { throw 'Cannot read HEAD.' }
    $remote = git ls-remote origin refs/heads/main
    if ($LASTEXITCODE -ne 0 -or !$remote -or ($remote -split '\s+')[0] -ne $sha) {
        throw 'Push HEAD to origin/main first.'
    }
    $apk = Get-Item 'app/build/outputs/apk/debug/app-debug.apk'
    $inputs = @(Get-ChildItem app/src/main,gradle -Recurse -File) +
        @(Get-Item app/build.gradle.kts,settings.gradle.kts,gradle.properties)
    if ($inputs | Where-Object LastWriteTimeUtc -gt $apk.LastWriteTimeUtc) {
        throw 'APK is older than Android inputs. Rebuild assembleDebug.'
    }
    $tag = 'android-' + $sha.Substring(0,12)
    $temp = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString()))
    try {
        $asset = Join-Path $temp.FullName 'HomeKeeper.apk'
        Copy-Item $apk.FullName $asset
        $hash = (Get-FileHash $asset -Algorithm SHA256).Hash
        gh release create $tag $asset --repo qSerj/HomeKeeper --target $sha --latest --title "HomeKeeper Android ($tag)" --notes "Debug APK. SHA-256: $hash"
        if ($LASTEXITCODE -ne 0) { throw 'GitHub release failed.' }
    } finally {
        Remove-Item -LiteralPath $asset -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $temp.FullName
    }
} finally {
    Pop-Location
}
