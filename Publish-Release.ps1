param(
    [Parameter(Mandatory)][ValidatePattern('^v[0-9]+\.[0-9]+\.[0-9]+$')][string]$Tag,
    [Parameter(Mandatory)][string]$Commit,
    [Parameter(Mandatory)][string]$Apk,
    [Parameter(Mandatory)][string]$Zip,
    [Parameter(Mandatory)][string]$Notes
)
$ErrorActionPreference = 'Stop'
function Invoke-ReleaseGit {
    & git @args
    if ($LASTEXITCODE -ne 0) { throw "Git failed: $($args[0])" }
}
$remote = Invoke-ReleaseGit remote get-url origin
if ($remote -cne 'git@github.com:qSerj/HomeKeeper.git') { throw 'Check SSH origin' }
$ssh = Invoke-ReleaseGit config --local --get core.sshCommand
$sha = Invoke-ReleaseGit rev-parse --verify "$Commit^{commit}"
Invoke-ReleaseGit merge-base --is-ancestor $sha origin/main
if (Invoke-ReleaseGit ls-remote origin "refs/tags/$Tag" "refs/heads/publish/$Tag") {
    throw 'Tag or upload branch already exists'
}
$dir = Join-Path $PSScriptRoot "bin/upload-$Tag-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path "$dir/.github/workflows" | Out-Null
Copy-Item -LiteralPath $Apk -Destination "$dir/HomeKeeper.apk"
Copy-Item -LiteralPath $Zip -Destination "$dir/HomeKeeper-win-x64.zip"
Copy-Item -LiteralPath $Notes -Destination "$dir/notes.md"
Push-Location $dir
try {
    $files = 'HomeKeeper.apk','HomeKeeper-win-x64.zip','notes.md'
    foreach ($file in $files) {
        $size = (Get-Item $file).Length
        if (!$size -or $size -ge 100MB) { throw "Check file size: $file" }
        "$((Get-FileHash $file).Hash.ToLowerInvariant())  $file" | Add-Content SHA256SUMS -Encoding ascii
    }
    @'
name: Publish HomeKeeper
on:
  push:
    branches: ['publish/__TAG__']
permissions:
  contents: write
jobs:
  release:
    if: github.actor == 'qSerj'
    runs-on: ubuntu-latest
    env:
      GH_TOKEN: ${{ github.token }}
      GH_REPO: ${{ github.repository }}
    steps:
      - uses: actions/checkout@v6
        with:
          persist-credentials: false
      - name: Publish and verify both downloads
        shell: bash
        run: |
          set -euo pipefail
          while read -r part; do
            cat "$part" >> "${part%.part*}"
          done < parts.txt
          sha256sum --check SHA256SUMS
          gh release create __TAG__ HomeKeeper.apk HomeKeeper-win-x64.zip --target __SHA__ --latest --notes-file notes.md --title 'HomeKeeper __TAG__ - Windows & Android'
          gh api "repos/$GH_REPO/releases/latest" > release.json
          jq -e '.tag_name == "__TAG__"' release.json
          for file in HomeKeeper.apk HomeKeeper-win-x64.zip; do
            digest="sha256:$(sha256sum "$file" | cut -d' ' -f1)"
            jq -e --arg file "$file" --arg digest "$digest" '.assets[] | select(.name == $file and .state == "uploaded" and .digest == $digest) | .name' release.json
          done
          gh api --method DELETE "repos/$GH_REPO/git/refs/heads/publish/__TAG__"
'@.Replace('__TAG__',$Tag).Replace('__SHA__',$sha) | Set-Content .github/workflows/release.yml -Encoding ascii
    Invoke-ReleaseGit init -q
    Invoke-ReleaseGit config core.sshCommand $ssh
    Invoke-ReleaseGit config core.autocrlf false
    Invoke-ReleaseGit config user.name qSerj
    Invoke-ReleaseGit config user.email qSerj@users.noreply.github.com
    function Send-ReleaseCommit {
        for ($attempt=1; $attempt -le 3; $attempt++) {
            git push $remote "HEAD:refs/heads/publish/$Tag"
            if ($LASTEXITCODE -eq 0) { return }
            Start-Sleep -Seconds 5
        }
        throw 'SSH upload failed'
    }
    foreach ($file in 'HomeKeeper.apk','HomeKeeper-win-x64.zip') {
        $stream = [IO.File]::OpenRead((Resolve-Path $file).Path)
        try {
            $i = 0
            while ($stream.Position -lt $stream.Length) {
                $part = "$file.part$i"
                $bytes = [byte[]]::new([Math]::Min([long]24MB, $stream.Length - $stream.Position))
                if ($stream.Read($bytes,0,$bytes.Length) -ne $bytes.Length) { throw 'Short read' }
                [IO.File]::WriteAllBytes("$dir/$part",$bytes)
                [IO.File]::AppendAllText("$dir/parts.txt","$part`n")
                Invoke-ReleaseGit add -f -- $part
                Invoke-ReleaseGit commit -qm "Upload $part"
                Send-ReleaseCommit
                $i++
            }
        } finally { $stream.Dispose() }
    }
    Invoke-ReleaseGit add -f -- parts.txt notes.md SHA256SUMS .github/workflows/release.yml
    Invoke-ReleaseGit commit -qm "Publish $Tag"
    Send-ReleaseCommit
} finally {
    Pop-Location
}
