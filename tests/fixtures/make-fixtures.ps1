# Generates the step-2 fixtures (CC0, hand-built PDF 1.4). Usage: pwsh/powershell make-fixtures.ps1
# Then validated with qpdf --check (see LICENSES.md).
param([string]$OutDir = $PSScriptRoot)
$ErrorActionPreference = 'Stop'
$latin1 = [Text.Encoding]::GetEncoding(28591)

function New-Pdf([string]$Path, [string[]]$Objects, [string]$Header = "%PDF-1.4`n", [string]$TrailerExtra = "") {
    # $Objects[i] is the body of object i+1; xref offsets are computed here.
    $sb = New-Object Text.StringBuilder
    [void]$sb.Append($Header)
    [void]$sb.Append("%" + [char]0xE2 + [char]0xE3 + [char]0xCF + [char]0xD3 + "`n")
    $offsets = @()
    for ($i = 0; $i -lt $Objects.Count; $i++) {
        $offsets += $sb.Length
        [void]$sb.Append("$($i + 1) 0 obj`n$($Objects[$i])`nendobj`n")
    }
    $xref = $sb.Length
    [void]$sb.Append("xref`n0 $($Objects.Count + 1)`n0000000000 65535 f `n")
    foreach ($o in $offsets) { [void]$sb.Append(('{0:D10} 00000 n ' -f $o) + "`n") }
    [void]$sb.Append("trailer`n<< /Size $($Objects.Count + 1) /Root 1 0 R$(if ($TrailerExtra) { " " + $TrailerExtra }) >>`nstartxref`n$xref`n%%EOF`n")
    [IO.File]::WriteAllBytes($Path, $latin1.GetBytes($sb.ToString()))
}

function Stream([string]$Content) { "<< /Length $($Content.Length) >>`nstream`n$Content`nendstream" }
function TextContent([string]$Text, [int]$Y = 700) { Stream "BT /F1 24 Tf 72 $Y Td ($Text) Tj ET" }
$font = '<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>'

# simple-text.pdf: 1 page, known text
New-Pdf "$OutDir/simple-text.pdf" @(
    '<< /Type /Catalog /Pages 2 0 R >>',
    '<< /Type /Pages /Kids [3 0 R] /Count 1 >>',
    '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>',
    (TextContent 'Hello VersoPDF fixture'),
    $font
)

# three-pages.pdf: markers "Page one/two/three"
$names = 'one', 'two', 'three'
$objs = @('<< /Type /Catalog /Pages 2 0 R >>', '<< /Type /Pages /Kids [3 0 R 5 0 R 7 0 R] /Count 3 >>')
for ($p = 0; $p -lt 3; $p++) {
    $objs += "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents $(4 + 2 * $p) 0 R /Resources << /Font << /F1 9 0 R >> >> >>"
    $objs += (TextContent "Page $($names[$p])")
}
$objs += $font
New-Pdf "$OutDir/three-pages.pdf" $objs

# javascript.pdf: OpenAction alert + calculation that would overwrite field "t" ("initial") if scripts ran
$js = 'app.alert("script-ran"); this.getField("t").value = "CHANGED";'
New-Pdf "$OutDir/javascript.pdf" @(
    '<< /Type /Catalog /Pages 2 0 R /OpenAction 6 0 R /AcroForm << /Fields [7 0 R] /DA (/Helv 12 Tf 0 g) /DR << /Font << /Helv 5 0 R >> >> >> >>',
    '<< /Type /Pages /Kids [3 0 R] /Count 1 >>',
    '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> /Annots [7 0 R] >>',
    (TextContent 'JavaScript fixture'),
    $font,
    "<< /S /JavaScript /JS ($js) >>",
    "<< /Type /Annot /Subtype /Widget /FT /Tx /T (t) /V (initial) /Rect [72 500 300 530] /F 4 /DA (/Helv 12 Tf 0 g) /P 3 0 R /AA << /C << /S /JavaScript /JS (event.value = `"CHANGED`";) >> /F << /S /JavaScript /JS (event.value = `"CHANGED`";) >> >> >>"
)

# malformed-garbage.pdf: starts with %PDF- but has no PDF structure (pdf.js must fail with InvalidPDFException)
[IO.File]::WriteAllBytes("$OutDir/malformed-garbage.pdf", $latin1.GetBytes("%PDF-1.4`nthis is not a pdf structure`nno objects, no xref, no trailer`n"))

# not-a-pdf.pdf: no %PDF- signature (host must refuse it)
[IO.File]::WriteAllBytes("$OutDir/not-a-pdf.pdf", $latin1.GetBytes("Just a text file with a .pdf extension.`n"))

function FormXObject([string]$Content) { "<< /Type /XObject /Subtype /Form /BBox [0 0 20 20] /Length $($Content.Length) >>`nstream`n$Content`nendstream" }

# links.pdf: three link annotations (https, javascript:, file:) with known rectangles; pdf.js only makes the https one clickable
$uri = { param($rect, $target) "<< /Type /Annot /Subtype /Link /Rect [$rect] /Border [0 0 0] /A << /S /URI /URI ($target) >> >>" }
New-Pdf "$OutDir/links.pdf" @(
    '<< /Type /Catalog /Pages 2 0 R >>',
    '<< /Type /Pages /Kids [3 0 R] /Count 1 >>',
    '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> /Annots [6 0 R 7 0 R 8 0 R] >>',
    (Stream 'BT /F1 18 Tf 72 700 Td (https link) Tj 0 -60 Td (javascript link) Tj 0 -60 Td (file link) Tj ET'),
    $font,
    (& $uri '72 695 300 720' 'https://example.com/'),
    (& $uri '72 635 300 660' 'javascript:alert(1)'),
    (& $uri '72 575 300 600' 'file:///C:/Windows/win.ini')
)

# form.pdf: AcroForm with text field "name" and checkbox "agree" (no JavaScript, no NeedAppearances)
New-Pdf "$OutDir/form.pdf" @(
    '<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [6 0 R 7 0 R] /DA (/Helv 12 Tf 0 g) /DR << /Font << /Helv 5 0 R >> >> >> >>',
    '<< /Type /Pages /Kids [3 0 R] /Count 1 >>',
    '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> /Annots [6 0 R 7 0 R] >>',
    (TextContent 'Form fixture'),
    $font,
    '<< /Type /Annot /Subtype /Widget /FT /Tx /T (name) /Rect [72 600 300 630] /F 4 /DA (/Helv 12 Tf 0 g) /P 3 0 R /MK << /BC [0] >> >>',
    '<< /Type /Annot /Subtype /Widget /FT /Btn /T (agree) /V /Off /AS /Off /Rect [72 540 92 560] /F 4 /P 3 0 R /MK << /BC [0] /CA (4) >> /AP << /N << /Yes 8 0 R /Off 9 0 R >> >> >>',
    (FormXObject "q 0 0 1 rg 4 4 12 12 re f Q"),
    (FormXObject "q Q")
)

# annotated.pdf: FreeText + Stamp with appearance streams, and a Square without one (qpdf cannot flatten that one)
function AP([string]$Bbox, [string]$Content) { "<< /Type /XObject /Subtype /Form /BBox [$Bbox] /Resources << /Font << /Helv 5 0 R >> >> /Length $($Content.Length) >>`nstream`n$Content`nendstream" }
New-Pdf "$OutDir/annotated.pdf" @(
    '<< /Type /Catalog /Pages 2 0 R >>', '<< /Type /Pages /Kids [3 0 R] /Count 1 >>',
    '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> /Annots [6 0 R 7 0 R 8 0 R] >>',
    (TextContent 'Annotated fixture'), $font,
    '<< /Type /Annot /Subtype /FreeText /F 4 /Rect [72 600 272 630] /Contents (FLATTENED TEXT) /DA (/Helv 14 Tf 0 g) /AP << /N 9 0 R >> >>',
    '<< /Type /Annot /Subtype /Stamp /F 4 /Rect [72 500 172 540] /AP << /N 10 0 R >> >>',
    '<< /Type /Annot /Subtype /Square /F 4 /Rect [72 400 172 440] /C [1 0 0] >>',
    (AP '0 0 200 30' 'BT /Helv 14 Tf 2 10 Td (FLATTENED TEXT) Tj ET'), (AP '0 0 100 40' '0 g 0 0 100 40 re f')
)

# outlines.pdf: document asks for the outline sidebar and two-column layout (must not leak into saved preferences)
New-Pdf "$OutDir/outlines.pdf" @(
    '<< /Type /Catalog /Pages 2 0 R /PageMode /UseOutlines /PageLayout /TwoColumnLeft /Outlines 6 0 R >>', '<< /Type /Pages /Kids [3 0 R] /Count 1 >>',
    '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>',
    (TextContent 'Outline fixture'), $font,
    '<< /Type /Outlines /First 7 0 R /Last 7 0 R /Count 1 >>', '<< /Title (Chapter) /Parent 6 0 R /Dest [3 0 R /Fit] >>'
)

# signature-source.pdf: a 600 x 200 pt page; `mutool draw -r 72` renders it as a true 600 x 200 px PNG (signature image for E-F7)
New-Pdf "$OutDir/signature-source.pdf" @(
    '<< /Type /Catalog /Pages 2 0 R >>', '<< /Type /Pages /Kids [3 0 R] /Count 1 >>',
    '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 200] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>',
    (TextContent 'Signed' 80), $font
)

# signed-fake.pdf: AcroForm signature field whose /V has /ByteRange and /Contents (a fake signature, never valid): the cleaner must keep saves incremental
$zeros = '0' * 64
New-Pdf "$OutDir/signed-fake.pdf" @(
    '<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [6 0 R] /SigFlags 3 >> >>',
    '<< /Type /Pages /Kids [3 0 R] /Count 1 >>',
    '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> /Annots [6 0 R] >>',
    (TextContent 'Signed fixture'),
    $font,
    '<< /Type /Annot /Subtype /Widget /FT /Sig /T (Signature1) /Rect [0 0 0 0] /F 132 /P 3 0 R /V 7 0 R >>',
    "<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /adbe.pkcs7.detached /ByteRange [0 0 0 0] /Contents <$zeros> /M (D:20261122000000Z) >>"
)

# ---- F19-F21: page-organisation fixtures, hand-built to the structure of a real-world document ----
function FormXObjectText([string]$Bbox, [string]$Content) {
    "<< /Type /XObject /Subtype /Form /BBox [$Bbox] /Resources << /Font << /Helv 8 0 R >> >> /Length $($Content.Length) >>`nstream`n$Content`nendstream"
}

# Variant: plain (no markup annotation) | rich (note + popup + free text on page 3) | flattenable (free text + stamp, both with an
# appearance, page 3) | hidden-highlight (plain + one hidden Highlight without appearance on page 3).
function New-PagesDoc([string]$Path, [string]$Variant) {
    $texts = 'Page one MARKER-P1', 'Page two MARKER-P2', 'Page three MARKER-P3', 'Page four MARKER-P4', 'Page five MARKER-P5'
    $o = @{}
    $o[1] = '<< /Type /Catalog /Pages 2 0 R /Lang (en-US) /MarkInfo << /Marked false >> /PageMode /UseNone /PageLayout /SinglePage /ViewerPreferences << /DisplayDocTitle true >> /Metadata 15 0 R /OCProperties << /OCGs [14 0 R] /D << /OFF [14 0 R] /Order [14 0 R] >> >> /Outlines 17 0 R /Names << /Dests 29 0 R >> /PageLabels << /Nums [0 << /S /r >> 2 << /S /D /P (A-) >>] >> /AcroForm << /Fields [23 0 R 24 0 R] /DA (/Helv 12 Tf 0 g) /DR << /Font << /Helv 8 0 R >> >> >> >>'
    $o[2] = '<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R 6 0 R 7 0 R] /Count 5 >>'
    $res = '/Resources << /Font << /F1 8 0 R >> /Properties << /MC0 14 0 R >> >>'
    $annots = @{ 1 = '21 0 R 22 0 R'; 2 = '23 0 R'; 3 = ''; 4 = '24 0 R'; 5 = '25 0 R' }
    $extra = @{}
    switch ($Variant) {
        'rich' {
            $annots[3] = '30 0 R 31 0 R 32 0 R'
            $extra[30] = '<< /Type /Annot /Subtype /Text /F 28 /Rect [300 600 320 620] /Contents (STICKY-NOTE) /Popup 31 0 R /Open false >>'
            $extra[31] = '<< /Type /Annot /Subtype /Popup /Rect [330 600 480 700] /Parent 30 0 R >>'
            $extra[32] = '<< /Type /Annot /Subtype /FreeText /F 4 /Rect [72 400 272 430] /Contents (EXISTING-NOTE) /DA (/Helv 14 Tf 0 g) /AP << /N 33 0 R >> >>'
            $extra[33] = (FormXObjectText '0 0 200 30' 'BT /Helv 14 Tf 2 10 Td (EXISTING-NOTE) Tj ET')
        }
        'flattenable' {
            $annots[3] = '30 0 R 32 0 R'
            $extra[30] = '<< /Type /Annot /Subtype /FreeText /F 4 /Rect [72 400 272 430] /Contents (EXISTING-NOTE) /DA (/Helv 14 Tf 0 g) /AP << /N 31 0 R >> >>'
            $extra[31] = (FormXObjectText '0 0 200 30' 'BT /Helv 14 Tf 2 10 Td (EXISTING-NOTE) Tj ET')
            $extra[32] = '<< /Type /Annot /Subtype /Stamp /F 4 /Rect [72 300 172 340] /AP << /N 33 0 R >> >>'
            $extra[33] = (FormXObjectText '0 0 100 40' '0 g 0 0 100 40 re f')
        }
        'hidden-highlight' {
            $annots[3] = '30 0 R'
            $extra[30] = '<< /Type /Annot /Subtype /Highlight /F 2 /Rect [72 690 300 715] /QuadPoints [72 715 300 715 72 690 300 690] /C [1 1 0] >>'
        }
    }
    for ($p = 1; $p -le 5; $p++) {
        $a = ''
        if ($annots[$p]) { $a = " /Annots [$($annots[$p])]" }
        $rot = ''
        if ($p -eq 2) { $rot = ' /Rotate 90' }
        $o[2 + $p] = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792]$rot /Contents $(8 + $p) 0 R $res$a >>"
    }
    $o[8] = $font
    for ($p = 1; $p -le 5; $p++) {
        $c = "BT /F1 24 Tf 72 700 Td ($($texts[$p - 1])) Tj ET"
        if ($p -eq 1) { $c += "`n/OC /MC0 BDC BT /F1 24 Tf 72 640 Td (SECRET LAYER) Tj ET EMC" }
        $o[8 + $p] = Stream $c
    }
    $o[14] = '<< /Type /OCG /Name (Hidden layer) >>'
    $xmp = '<?xpacket begin="" id="W5M0MpCehiHzreSzNTczkc9d"?><x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"><rdf:Description rdf:about="" xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title>Pages fixture</dc:title></rdf:Description></rdf:RDF></x:xmpmeta><?xpacket end="w"?>'
    $o[15] = "<< /Type /Metadata /Subtype /XML /Length $($xmp.Length) >>`nstream`n$xmp`nendstream"
    $o[16] = '<< /Title (Pages fixture) /Author (VersoPDF tests) /Creator (make-fixtures.ps1) /Producer (handmade) >>'
    $o[17] = '<< /Type /Outlines /First 18 0 R /Last 20 0 R /Count 3 >>'
    $o[18] = '<< /Title (Chapter 1) /Parent 17 0 R /Next 19 0 R /Dest [3 0 R /Fit] >>'
    $o[19] = '<< /Title (Chapter 3 named) /Parent 17 0 R /Prev 18 0 R /Next 20 0 R /Dest (ch3) >>'
    $o[20] = '<< /Title (Chapter 5 action) /Parent 17 0 R /Prev 19 0 R /A << /S /GoTo /D [7 0 R /Fit] >> >>'
    $o[21] = '<< /Type /Annot /Subtype /Link /Rect [72 690 300 720] /Border [0 0 0] /Dest (ch4) >>'
    $o[22] = '<< /Type /Annot /Subtype /Link /Rect [72 600 300 630] /Border [0 0 0] /Dest [7 0 R /Fit] >>'
    $o[23] = '<< /Type /Annot /Subtype /Widget /FT /Tx /T (name) /V (Alice) /Rect [72 600 300 630] /F 4 /DA (/Helv 12 Tf 0 g) /P 4 0 R /MK << /BC [0] >> /AP << /N 26 0 R >> >>'
    $o[24] = '<< /Type /Annot /Subtype /Widget /FT /Btn /T (agree) /V /Yes /AS /Yes /Rect [72 540 92 560] /F 4 /P 6 0 R /MK << /BC [0] /CA (4) >> /AP << /N << /Yes 27 0 R /Off 28 0 R >> >> >>'
    $o[25] = '<< /Type /Annot /Subtype /Link /Rect [72 690 300 720] /Border [0 0 0] /Dest [3 0 R /Fit] >>'
    $o[26] = (FormXObjectText '0 0 228 30' '/Tx BMC q BT /Helv 12 Tf 0 g 2 10 Td (Alice) Tj ET Q EMC')
    $o[27] = (FormXObject 'q 0 0 1 rg 4 4 12 12 re f Q')
    $o[28] = (FormXObject 'q Q')
    $o[29] = '<< /Names [(ch3) [5 0 R /Fit] (ch4) [6 0 R /Fit]] >>'
    foreach ($k in $extra.Keys) { $o[$k] = $extra[$k] }
    $count = ($o.Keys | Measure-Object -Maximum).Maximum
    $objs = @(for ($i = 1; $i -le $count; $i++) { $o[$i] })
    $id = '<00112233445566778899aabbccddeeff>'
    New-Pdf $Path $objs -TrailerExtra "/Info 16 0 R /ID [$id $id]"
}

New-PagesDoc "$OutDir/pages-plain.pdf" 'plain'
New-PagesDoc "$OutDir/pages-rich.pdf" 'rich'
New-PagesDoc "$OutDir/pages-rich-flattenable.pdf" 'flattenable'
New-PagesDoc "$OutDir/pages-hidden-highlight.pdf" 'hidden-highlight'

# pages-other.pdf: 2 pages (MARKER-O1/O2), text fields name = Zed and other = O-VALUE, one outline entry; inserted into the pages fixtures
New-Pdf "$OutDir/pages-other.pdf" @(
    '<< /Type /Catalog /Pages 2 0 R /Outlines 12 0 R /AcroForm << /Fields [10 0 R 11 0 R] /DA (/Helv 12 Tf 0 g) /DR << /Font << /Helv 8 0 R >> >> >> >>',
    '<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>',
    '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 5 0 R /Resources << /Font << /F1 8 0 R >> >> /Annots [10 0 R 11 0 R] >>',
    '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 6 0 R /Resources << /Font << /F1 8 0 R >> >> >>',
    (TextContent 'Other alpha MARKER-O1'),
    (TextContent 'Other beta MARKER-O2'),
    '<< /Title (Other fixture) >>',
    $font,
    (FormXObjectText '0 0 228 30' '/Tx BMC q BT /Helv 12 Tf 0 g 2 10 Td (Zed) Tj ET Q EMC'),
    '<< /Type /Annot /Subtype /Widget /FT /Tx /T (name) /V (Zed) /Rect [72 600 300 630] /F 4 /DA (/Helv 12 Tf 0 g) /P 3 0 R /MK << /BC [0] >> /AP << /N 9 0 R >> >>',
    '<< /Type /Annot /Subtype /Widget /FT /Tx /T (other) /V (O-VALUE) /Rect [72 540 300 570] /F 4 /DA (/Helv 12 Tf 0 g) /P 3 0 R /MK << /BC [0] >> >>',
    '<< /Type /Outlines /First 13 0 R /Last 13 0 R /Count 1 >>',
    '<< /Title (Other chapter) /Parent 12 0 R /Dest [4 0 R /Fit] >>'
) -TrailerExtra '/Info 7 0 R'
