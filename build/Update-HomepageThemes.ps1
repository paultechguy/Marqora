<#
.SYNOPSIS
    Rewrites the color theme swatches and the shared document colors on the project homepage.

.DESCRIPTION
    docs/index.html shows every color theme as a small card: the theme's heading color and five of
    its accents, once on a light page and once on a dark one. The cards are drawn from the shipped
    theme files in src/PaulTechGuy.MQ.Themes/Themes/, so the homepage shows the app's real colors
    and a new theme needs no artwork - but only if the cards are regenerated, which is what this is.

    It also writes the shared document colors, from Shared/text-colors.json, as CSS between the
    text-colors markers, so the colored words on the page are the colors the app draws.

    Only the blocks between those markers are written. Everything else on the page is
    hand-written and is never touched.

    The order is the app's: Default first, then by name, ignoring case - the same rule
    ThemeCatalog applies, so the homepage and the gallery agree.

.PARAMETER Check
    Report only, and exit non-zero if the homepage has fallen behind the theme files. The form a
    release gate would use.

.EXAMPLE
    pwsh ./build/Update-HomepageThemes.ps1
    pwsh ./build/Update-HomepageThemes.ps1 -Check
#>

[CmdletBinding()]
param(
    [switch]$Check
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent $PSScriptRoot
$themeDir = Join-Path $repo 'src/PaulTechGuy.MQ.Themes/Themes'
$page = Join-Path $repo 'docs/index.html'

$start = '<!-- theme-strip:start -->'
$end = '<!-- theme-strip:end -->'

# The two pages a card sits on: the neutral page every theme draws on, in each mode.
$lightPage = '#ffffff'
$darkPage = '#1f1f1f'

# Which slots become the card's five dots, in order.
$dots = 'link', 'callout-tip-bar', 'callout-important-bar', 'callout-warning-bar', 'syntax-keyword'

$themes = [System.Collections.Generic.List[object]]::new()

foreach ($file in Get-ChildItem -LiteralPath $themeDir -Filter '*.json') {
    $themes.Add((Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json))
}

# Default first, the rest by name with no regard to case: ThemeCatalog's own order.
$themes.Sort([Comparison[object]] {
    param($a, $b)

    if ($a.id -eq 'default') { return -1 }
    if ($b.id -eq 'default') { return 1 }

    [string]::Compare($a.name, $b.name, [StringComparison]::OrdinalIgnoreCase)
})

function Get-Half($palette, [string]$pageColor, [string]$label) {
    $swatches = ($dots | ForEach-Object { '<i class="sw" style="background:' + $palette.$_ + '"></i>' }) -join ''

    '<div class="theme-half" style="background:' + $pageColor + '" aria-label="' + $label + '">' +
    '<b class="aa" style="color:' + $palette.'heading-1' + '">Aa</b><span class="sws">' + $swatches + '</span></div>'
}

$cards = foreach ($theme in $themes) {
    $name = [System.Net.WebUtility]::HtmlEncode($theme.name)

    @(
        '        <div class="theme-card">'
        '          <div class="theme-pair">' +
        (Get-Half $theme.light $lightPage "$name, light") +
        (Get-Half $theme.dark $darkPage "$name, dark") +
        '</div>'
        '          <span class="theme-name">' + $name + '</span>'
        '        </div>'
    ) -join "`n"
}

$strip = "`n" + ($cards -join "`n") + "`n        "

# The shared document colors: the ones an author gives a phrase with <span class="mq-red"> or
# <span class="mq-bg-yellow">. The page uses them for its own colored words, so they are written
# from the same file the app reads, in both modes, as the app's stylesheet does: a background's
# text is the page's ink, and a text color written on the same span wins.
$shared = Get-Content -LiteralPath (Join-Path $repo 'src/PaulTechGuy.MQ.Themes/Shared/text-colors.json') -Raw | ConvertFrom-Json

function Get-Variables($palette, [string]$indent) {
    ($palette.PSObject.Properties | ForEach-Object { "$indent--mq-$($_.Name): $($_.Value);" }) -join "`n"
}

$fills = @($shared.light.PSObject.Properties.Name | Where-Object { $_ -like 'text-fill-*' })
$inks = @($shared.light.PSObject.Properties.Name | Where-Object { $_ -like 'text-color-*' })

$fillClasses = $fills | ForEach-Object { '.mq-bg-' + $_.Substring('text-fill-'.Length) }

$css = @(
    ''
    '  :root{'
    (Get-Variables $shared.light '    ')
    '  }'
    '  @media (prefers-color-scheme: dark){'
    '    :root:not([data-theme="light"]){'
    (Get-Variables $shared.dark '      ')
    '    }'
    '  }'
    '  :root[data-theme="dark"]{'
    (Get-Variables $shared.dark '    ')
    '  }'
    ($fills | ForEach-Object { "  .mq-bg-$($_.Substring('text-fill-'.Length)){ background-color: var(--mq-$_); }" })
    "  :is($($fillClasses -join ', ')){ color: var(--ink); border-radius: 3px; padding: 0 0.15em; }"
    ($inks | ForEach-Object { "  .mq-$($_.Substring('text-color-'.Length)){ color: var(--mq-$_); }" })
    '  '
) -join "`n"

$html = [System.IO.File]::ReadAllText($page)
$text = $html.Replace("`r`n", "`n")

# Puts $block between the two markers, and nothing else: the rest of the page is hand-written.
function Set-Block([string]$text, [string]$start, [string]$end, [string]$block) {
    $from = $text.IndexOf($start, [StringComparison]::Ordinal)
    $to = $text.IndexOf($end, [StringComparison]::Ordinal)

    if ($from -lt 0 -or $to -lt $from) {
        throw "docs/index.html has no '$start' ... '$end' block to write into."
    }

    $text.Substring(0, $from + $start.Length) + $block + $text.Substring($to)
}

$updated = Set-Block $text $start $end $strip
$updated = Set-Block $updated '/* text-colors:start */' '/* text-colors:end */' $css

if ($updated -ceq $text) {
    'The homepage swatches and shared colors match the theme files.'
    exit 0
}

if ($Check) {
    'The homepage has fallen behind the theme files. Run: pwsh ./build/Update-HomepageThemes.ps1'
    exit 1
}

# Back in the file's own line endings, so the rewrite does not turn into a whole-file diff.
if ($html.Contains("`r`n")) { $updated = $updated.Replace("`n", "`r`n") }

[System.IO.File]::WriteAllText($page, $updated, [System.Text.UTF8Encoding]::new($false))

"The homepage now shows $($themes.Count) themes: $(($themes | ForEach-Object { $_.name }) -join ', '), and the $($inks.Count) text colors and $($fills.Count) backgrounds."
