# D2: known vulnerabilities in what the package ships (pdf.js, qpdf, the bundled .NET runtime).
# Dot-sourced by build.ps1. Windows PowerShell 5.1 compatible. The decision functions take parsed data and never use the
# network; Invoke-DependencySecurityCheck fetches through -Get (default: Invoke-DependencyRequest), so tests pass recorded data.

# A dotted numeric version (1 to 4 parts, optional leading 'v') as an int array, or $null for anything else (pre-releases included).
function ConvertTo-DependencyVersion([string]$Text) {
    if ($null -eq $Text) { return $null }
    $t = $Text.Trim()
    if ($t -notmatch '^[vV]?(\d+(\.\d+){0,3})$') { return $null }
    $parts = @()
    foreach ($p in $Matches[1].Split('.')) {
        $n = 0
        if (-not [int]::TryParse($p, [ref]$n)) { return $null }
        $parts += $n
    }
    # The comma keeps a one-part version an array.
    return , $parts
}

# -1, 0 or 1; missing parts count as 0 (12.4 = 12.4.0).
function Compare-DependencyVersion([int[]]$A, [int[]]$B) {
    $n = [Math]::Max($A.Count, $B.Count)
    for ($i = 0; $i -lt $n; $i++) {
        $x = if ($i -lt $A.Count) { $A[$i] } else { 0 }
        $y = if ($i -lt $B.Count) { $B[$i] } else { 0 }
        if ($x -lt $y) { return -1 }
        if ($x -gt $y) { return 1 }
    }
    return 0
}

function Format-DependencyVersion([int[]]$V) { $V -join '.' }

# A GitHub advisory range (">= 12.4.0, < 12.4.3", "<= 4.1.392", "= 1.2.3", "1.2.3") as constraints {Op, Version}, or $null if not understood.
function Read-VulnerableRange([string]$Range) {
    if ([string]::IsNullOrWhiteSpace($Range)) { return $null }
    $constraints = @()
    foreach ($piece in $Range.Split(',')) {
        $p = $piece.Trim()
        if ($p -notmatch '^(<=|>=|<|>|=)?\s*(\S+)$') { return $null }
        $op = if ($Matches[1]) { $Matches[1] } else { '=' }
        $v = ConvertTo-DependencyVersion $Matches[2]
        if ($null -eq $v) { return $null }
        $constraints += [pscustomobject]@{ Op = $op; Version = $v }
    }
    return , $constraints
}

function Test-VersionConstraint([int[]]$Version, $Constraint) {
    $c = Compare-DependencyVersion $Version $Constraint.Version
    switch ($Constraint.Op) {
        '<' { return $c -lt 0 }
        '<=' { return $c -le 0 }
        '>' { return $c -gt 0 }
        '>=' { return $c -ge 0 }
        '=' { return $c -eq 0 }
    }
    return $false
}

# Patched versions ("12.4.3", "4.2.67, 5.0.375", ">= 6.2.108") as version arrays; empty for none; $null if not understood.
function Read-PatchedVersions([string]$Text) {
    $versions = @()
    if ([string]::IsNullOrWhiteSpace($Text)) { return , $versions }
    foreach ($piece in $Text.Split(',')) {
        $p = $piece.Trim()
        if ($p -notmatch '^(>=|=)?\s*(\S+)$') { return $null }
        $v = ConvertTo-DependencyVersion $Matches[2]
        if ($null -eq $v) { return $null }
        $versions += , $v
    }
    return , $versions
}

# One vulnerability entry of an advisory against a version: State Affected, NotAffected or Unknown (treated as affected).
# The range decides. A range with no upper bound is closed by a patched version inside it (GitHub's reviewed records write
# ">= 5.6.83, < 6.2.108" where the repository advisory says ">= 5.6.83", patched 6.2.108); with several, the highest one.
function Test-AdvisoryEntry([int[]]$Version, [string]$Range, [string]$Patched) {
    $constraints = Read-VulnerableRange $Range
    if ($null -eq $constraints) { return [pscustomobject]@{ State = 'Unknown'; Reason = "vulnerable range '$Range' not understood" } }
    foreach ($c in $constraints) {
        if (-not (Test-VersionConstraint $Version $c)) { return [pscustomobject]@{ State = 'NotAffected'; Reason = "outside '$Range'" } }
    }
    $upper = @($constraints | Where-Object { $_.Op -in '<', '<=', '=' })
    if ($upper.Count -gt 0) { return [pscustomobject]@{ State = 'Affected'; Reason = "within '$Range'" } }
    $patchedVersions = Read-PatchedVersions $Patched
    if ($null -eq $patchedVersions) { return [pscustomobject]@{ State = 'Unknown'; Reason = "open range '$Range' and patched versions '$Patched' not understood" } }
    $lower = @($constraints | Where-Object { $_.Op -in '>', '>=' })
    $inRange = @()
    foreach ($p in $patchedVersions) {
        $inside = $true
        foreach ($c in $lower) { if (-not (Test-VersionConstraint $p $c)) { $inside = $false } }
        if ($inside) { $inRange += , $p }
    }
    if ($inRange.Count -eq 0) { return [pscustomobject]@{ State = 'Affected'; Reason = "within open range '$Range', no patched version inside it" } }
    $highest = $inRange[0]
    foreach ($p in $inRange) { if ((Compare-DependencyVersion $p $highest) -gt 0) { $highest = $p } }
    if ((Compare-DependencyVersion $Version $highest) -ge 0) { return [pscustomobject]@{ State = 'NotAffected'; Reason = "at or after patched version $(Format-DependencyVersion $highest)" } }
    return [pscustomobject]@{ State = 'Affected'; Reason = "within open range '$Range', before patched version $(Format-DependencyVersion $highest)" }
}

# The advisories (GET /repos/{owner}/{repo}/security-advisories, parsed) that affect $Version, or cannot be evaluated.
# Withdrawn or unpublished advisories are skipped. Every vulnerability entry is evaluated, whatever its package name: the
# repository publishes one product. An advisory is Affected if one entry is, else Unknown if one entry is.
function Get-AdvisoryFindings([string]$Dependency, [string]$Version, $Advisories) {
    $v = ConvertTo-DependencyVersion $Version
    if ($null -eq $v) { throw "$Dependency version '$Version' is not a dotted numeric version" }
    $findings = @()
    foreach ($a in $Advisories) {
        if ($null -eq $a) { continue }
        if ($a.withdrawn_at) { continue }
        if ($a.state -and $a.state -ne 'published') { continue }
        $id = if ($a.ghsa_id) { $a.ghsa_id } else { '(advisory without id)' }
        if ($a.cve_id) { $id = "$id ($($a.cve_id))" }
        $states = @()
        $patched = @()
        $reasons = @()
        foreach ($entry in @($a.vulnerabilities)) {
            if ($null -eq $entry) { continue }
            $r = Test-AdvisoryEntry $v $entry.vulnerable_version_range $entry.patched_versions
            $states += $r.State
            if ($r.State -ne 'NotAffected') {
                $reasons += $r.Reason
                if ($entry.patched_versions) { $patched += $entry.patched_versions }
            }
        }
        if ($states.Count -eq 0) {
            $state = 'Unknown'
            $reasons = @('no affected versions listed')
        }
        elseif ($states -contains 'Affected') { $state = 'Affected' }
        elseif ($states -contains 'Unknown') { $state = 'Unknown' }
        else { continue }
        $findings += [pscustomobject]@{
            Dependency = $Dependency
            Version = $Version
            Id = $id
            Severity = $a.severity
            Summary = $a.summary
            State = $state
            Reason = ($reasons | Where-Object { $_ } | Select-Object -Unique) -join '; '
            FixedIn = if ($patched.Count -gt 0) { ($patched | Select-Object -Unique) -join ', ' } else { 'no patched version published' }
            Url = $a.html_url
        }
    }
    return , $findings
}

function Format-AdvisoryFinding($Finding) {
    $what = if ($Finding.State -eq 'Unknown') { 'cannot be evaluated, treated as affecting this version' } else { 'affects this version' }
    "$($Finding.Dependency) $($Finding.Version): $($Finding.Id) $what ($($Finding.Reason)); fixed in: $($Finding.FixedIn). $($Finding.Severity): $($Finding.Summary) $($Finding.Url)"
}

# A message on the latest release (GET /repos/{owner}/{repo}/releases/latest, parsed); never a failure: security comes from the advisories.
function Get-LatestReleaseMessage([string]$Dependency, [string]$Version, $Release) {
    $tag = $Release.tag_name
    $latest = ConvertTo-DependencyVersion $tag
    $have = ConvertTo-DependencyVersion $Version
    if ($null -eq $latest -or $null -eq $have) { return "$Dependency ${Version}: latest release '$tag' cannot be compared." }
    $c = Compare-DependencyVersion $have $latest
    if ($c -lt 0) { return "$Dependency ${Version}: a newer release exists ($tag)." }
    if ($c -gt 0) { return "$Dependency ${Version}: newer than the latest release ($tag)." }
    return "$Dependency ${Version} is the latest release."
}

# The bundled .NET runtime against Microsoft's release metadata (releases.json of its channel, parsed).
# Failures: a newer stable release marked security, or a channel out of support. A newer release without security fixes is a message.
function Get-DotnetFindings([string]$Bundled, $Metadata) {
    $failures = @()
    $messages = @()
    $have = ConvertTo-DependencyVersion (($Bundled -split '[-+]')[0])
    if ($null -eq $have) { throw ".NET runtime version '$Bundled' is not a dotted numeric version" }
    $latest = ConvertTo-DependencyVersion (([string]$Metadata.'latest-runtime' -split '[-+]')[0])
    if ($null -eq $latest -or $null -eq $Metadata.releases) { throw ".NET release metadata without latest-runtime or releases" }
    if ($Metadata.'support-phase' -eq 'eol') { $failures += ".NET runtime ${Bundled}: the .NET $($Metadata.'channel-version') channel is out of support (no more security fixes)." }
    $security = @()
    foreach ($r in $Metadata.releases) {
        if ($null -eq $r.runtime -or -not $r.runtime.version -or $r.runtime.version -match '-') { continue }
        $rv = ConvertTo-DependencyVersion $r.runtime.version
        if ($null -eq $rv) { continue }
        if ((Compare-DependencyVersion $rv $have) -gt 0 -and $r.security -eq $true) { $security += $r }
    }
    foreach ($r in $security | Sort-Object { $_.'release-date' }) {
        $cves = @($r.'cve-list' | Where-Object { $_ } | ForEach-Object { $_.'cve-id' })
        $list = if ($cves.Count -gt 0) { $cves -join ', ' } else { 'no CVE listed' }
        $failures += ".NET runtime ${Bundled}: security release $($r.runtime.version) ($($r.'release-date')) fixes $list. Update the .NET SDK to $($Metadata.'latest-sdk') (runtime $($Metadata.'latest-runtime')), then package again."
    }
    if ($security.Count -eq 0) {
        if ((Compare-DependencyVersion $have $latest) -lt 0) { $messages += ".NET runtime ${Bundled}: a newer runtime exists ($($Metadata.'latest-runtime')), with no security release since $Bundled." }
        else { $messages += ".NET runtime $Bundled is the latest .NET $($Metadata.'channel-version') runtime." }
    }
    [pscustomobject]@{ Failures = $failures; Messages = $messages }
}

# owner/repo from a github.com release URL (deps.json), or $null.
function Get-GitHubRepository([string]$Url) {
    if ($Url -match '^https://github\.com/([A-Za-z0-9_.-]+)/([A-Za-z0-9_.-]+)/') { return "$($Matches[1])/$($Matches[2])" }
    return $null
}

# The next page of a GitHub list, from its Link header, or $null.
function Get-NextLink([string]$Link) {
    if (-not $Link) { return $null }
    foreach ($part in $Link.Split(',')) {
        if ($part -match '<([^>]+)>\s*;\s*rel="next"') { return $Matches[1] }
    }
    return $null
}


# One HTTP GET: {Content, Link}. $TimeoutSec bounds the whole request, body included (HttpClient buffers the content
# within its Timeout; Invoke-WebRequest -TimeoutSec does not bound reading the body). Any failure throws.
function Invoke-DependencyRequest([string]$Uri, [int]$TimeoutSec = 10) {
    Add-Type -AssemblyName System.Net.Http
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    $client = New-Object System.Net.Http.HttpClient
    try {
        $client.Timeout = [TimeSpan]::FromSeconds($TimeoutSec)
        # GitHub refuses requests without a User-Agent.
        $client.DefaultRequestHeaders.UserAgent.ParseAdd('VersoPDF-build')
        $client.DefaultRequestHeaders.Accept.ParseAdd('application/vnd.github+json')
        $client.DefaultRequestHeaders.Add('X-GitHub-Api-Version', '2022-11-28')
        try {
            $response = $client.GetAsync($Uri).GetAwaiter().GetResult()
            $content = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        }
        catch {
            # PowerShell wraps .NET exceptions; HttpClient reports its timeout as a cancellation.
            $e = $_.Exception
            $timedOut = $false
            while ($e.InnerException) {
                if ($e -is [System.Threading.Tasks.TaskCanceledException]) { $timedOut = $true }
                $e = $e.InnerException
            }
            if ($timedOut -or $e -is [System.Threading.Tasks.TaskCanceledException]) { throw "GET $Uri failed: no complete answer within $TimeoutSec s" }
            throw "GET $Uri failed: $($e.Message)"
        }
        try {
            if (-not $response.IsSuccessStatusCode) {
                # GitHub explains a refusal (rate limit) in the body; keep its first line.
                $detail = if ($content) { ': ' + ($content -split "`n")[0].Trim() } else { '' }
                throw "GET $Uri failed: HTTP $([int]$response.StatusCode) $($response.ReasonPhrase)$detail"
            }
            $link = ''
            $values = $null
            if ($response.Headers.TryGetValues('Link', [ref]$values)) { $link = ($values -join ',') }
            [pscustomobject]@{ Content = $content; Link = $link }
        }
        finally { $response.Dispose() }
    }
    finally { $client.Dispose() }
}

# Every published advisory of a repository (cursor pages followed, at most 10), each page a JSON array.
# Pages are added to $Into as they are read, so that a later failure does not lose them (D2).
function Get-RepositoryAdvisories([string]$Repository, [scriptblock]$Get, [System.Collections.ArrayList]$Into) {
    # Not an if expression: the pipeline would unroll an empty list to $null.
    $all = $Into
    if ($null -eq $all) { $all = New-Object System.Collections.ArrayList }
    $uri = "https://api.github.com/repos/$Repository/security-advisories?state=published&per_page=100"
    for ($page = 0; $uri; $page++) {
        if ($page -ge 10) { throw "more than 10 pages of advisories for $Repository" }
        $r = & $Get $uri
        $text = ([string]$r.Content).Trim()
        # An empty body or "null" parses to $null: zero advisories read is never zero advisories published.
        if (-not ($text.StartsWith('[') -and $text.EndsWith(']'))) {
            $start = if ($text.Length -gt 80) { $text.Substring(0, 80) } else { $text }
            throw "answer is not a JSON array: '$start'"
        }
        $parsed = $text | ConvertFrom-Json
        # PS 5.1 emits a JSON array as one object; foreach enumerates it.
        foreach ($a in $parsed) { [void]$all.Add($a) }
        $uri = Get-NextLink $r.Link
    }
    return , $all.ToArray()
}

# Dependencies: objects {Name, Version, Url} from deps.json (GitHub releases). Dotnet: the bundled runtime version, or $null.
# Returns {Failures, Messages, Unavailable}: Unavailable lists the checks that could not be done (network, API, data).
# A shipped version that cannot be parsed throws: that is a defect of the build, not of the network.
function Invoke-DependencySecurityCheck($Dependencies, [string]$Dotnet, [scriptblock]$Get = { param($u) Invoke-DependencyRequest $u }) {
    foreach ($d in $Dependencies) {
        if ($null -eq (ConvertTo-DependencyVersion $d.Version)) { throw "$($d.Name) version '$($d.Version)' is not a dotted numeric version" }
    }
    if ($Dotnet -and $null -eq (ConvertTo-DependencyVersion (($Dotnet -split '[-+]')[0]))) { throw ".NET runtime version '$Dotnet' is not a dotted numeric version" }
    $failures = @()
    $messages = @()
    $unavailable = @()
    foreach ($d in $Dependencies) {
        $repo = Get-GitHubRepository $d.Url
        if (-not $repo) {
            $unavailable += "$($d.Name) $($d.Version): no GitHub repository in its URL ($($d.Url))"
            continue
        }
        $read = New-Object System.Collections.ArrayList
        $error1 = $null
        try { $null = Get-RepositoryAdvisories $repo $Get $read }
        catch { $error1 = $_.Exception.Message }
        # What was read is evaluated even when a later page failed.
        $findings = Get-AdvisoryFindings $d.Name $d.Version $read.ToArray()
        foreach ($f in $findings) { $failures += Format-AdvisoryFinding $f }
        if ($error1) {
            $unavailable += "$($d.Name) $($d.Version): advisories of $repo not available ($error1)"
            continue
        }
        $messages += "$($d.Name) $($d.Version): $($read.Count) published advisories in $repo checked."
        # Informational only: security comes from the advisories.
        try {
            $release = (& $Get "https://api.github.com/repos/$repo/releases/latest").Content | ConvertFrom-Json
            $messages += Get-LatestReleaseMessage $d.Name $d.Version $release
        }
        catch { $messages += "$($d.Name) $($d.Version): latest release of $repo not available ($($_.Exception.Message))." }
    }
    if ($Dotnet) {
        try {
            $major = (ConvertTo-DependencyVersion (($Dotnet -split '[-+]')[0]))[0]
            $meta = (& $Get "https://builds.dotnet.microsoft.com/dotnet/release-metadata/$major.0/releases.json").Content | ConvertFrom-Json
            $r = Get-DotnetFindings $Dotnet $meta
            $failures += $r.Failures
            $messages += $r.Messages
        }
        catch { $unavailable += ".NET runtime ${Dotnet}: release metadata not available ($($_.Exception.Message))" }
    }
    [pscustomobject]@{ Failures = $failures; Messages = $messages; Unavailable = $unavailable }
}

# Prints the result; throws on a known vulnerability, and on a check not done unless $AllowUnchecked (then a warning).
function Assert-DependencySecurity($Result, [switch]$AllowUnchecked) {
    foreach ($m in $Result.Messages) { Write-Host "Security check: $m" }
    $unchecked = ''
    if ($Result.Unavailable.Count -gt 0) { $unchecked = "Security check not done for:`n - " + ($Result.Unavailable -join "`n - ") }
    if ($Result.Failures.Count -gt 0) {
        $text = "Known vulnerabilities in what the package ships:`n - " + ($Result.Failures -join "`n - ")
        if ($unchecked) { $text = "$text`n$unchecked" }
        throw $text
    }
    if ($unchecked) {
        if (-not $AllowUnchecked) { throw "$unchecked`nRetry with network access, or pass -AllowUncheckedDependencies to package without this check." }
        Write-Warning "$unchecked`nPackaging anyway (-AllowUncheckedDependencies): these were NOT checked for known vulnerabilities."
        return
    }
    Write-Host 'Security check: no known vulnerability in the shipped pdf.js, qpdf and .NET runtime.'
}
