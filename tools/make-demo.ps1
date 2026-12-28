# Creates a pretend PC with example files for "LocalBackup.exe --demo <folder>".
param([Parameter(Mandatory)][string]$Path, [switch]$English)
$ErrorActionPreference = 'Stop'
if (Test-Path $Path) { throw "$Path already exists." }
$files = @{
    'PC\Desktop\Einkaufsliste.txt' = 1; 'PC\Desktop\Screenshot.png' = 420
    'PC\Dokumente\Lebenslauf.docx' = 84; 'PC\Dokumente\Haushaltsplan.xlsx' = 61; 'PC\Dokumente\Notizen.txt' = 2; 'PC\Dokumente\Steuer 2025.pdf' = 910
    'PC\Dokumente\Verträge\Mietvertrag.pdf' = 640; 'PC\Dokumente\Verträge\Versicherung.pdf' = 380
    'PC\Bilder\Familie.jpg' = 2800; 'PC\Bilder\Sommerurlaub\IMG_2041.jpg' = 3100; 'PC\Bilder\Sommerurlaub\IMG_2042.jpg' = 2950; 'PC\Bilder\Sommerurlaub\Strand\IMG_2050.jpg' = 3300
    'PC\Videos\Hochzeit.mp4' = 90000; 'PC\Videos\Urlaub 2025.mp4' = 52000; 'PC\Musik\Lieblingslieder\Song 1.mp3' = 5200; 'PC\Musik\Lieblingslieder\Song 2.mp3' = 4700
    'PC\Downloads\Anleitung.pdf' = 1200; 'PC\Studio\Blog\index.php' = 9; 'PC\AppData\Roaming\intern.dat' = 5
    'PC\Projekte\Angebot.docx' = 45; 'PC\Projekte\Website\index.html' = 12
}
# Only names people see in screenshots; the pretend Windows folders keep their names.
$names = [ordered]@{ 'Einkaufsliste' = 'Shopping list'; 'Lebenslauf' = 'Resume'; 'Haushaltsplan' = 'Household budget'; 'Notizen' = 'Notes'; 'Steuer' = 'Taxes'; 'Verträge' = 'Contracts'; 'Mietvertrag' = 'Lease'; 'Versicherung' = 'Insurance'
    'Familie' = 'Family'; 'Sommerurlaub' = 'Summer vacation'; 'Strand' = 'Beach'; 'Hochzeit' = 'Wedding'; 'Urlaub' = 'Vacation'; 'Lieblingslieder' = 'Favorites'; 'Projekte' = 'Projects'; 'Angebot' = 'Quote'; 'Anleitung' = 'Manual' }
function Translate($s) { if ($English) { foreach ($n in $names.GetEnumerator()) { $s = $s.Replace($n.Key, $n.Value) } }; $s }
$rnd = New-Object Random 1
foreach ($f in $files.GetEnumerator()) {
    $p = Join-Path $Path (Translate $f.Key)
    New-Item -ItemType Directory -Force (Split-Path $p) | Out-Null
    $s = [IO.File]::Create($p); $s.SetLength($f.Value * 1KB + $rnd.Next(900)); $s.Close()
    (Get-Item $p).LastWriteTime = (Get-Date).AddDays(-$rnd.Next(20, 400))
}
$drives = if ($English) { 'D Data drive', 'E Backup drive', 'F Transfer' } else { 'D Datenplatte', 'E Backup-Platte', 'F Transfer' }
$drives | ForEach-Object { New-Item -ItemType Directory -Force (Join-Path $Path "Laufwerke\$_") | Out-Null }
# Devices in the network. The password is "demo", the user does not matter.
'FRITZ!Box\FRITZ.NAS', 'DXP2800\Backup', "DXP2800\$(if ($English) { 'Family' } else { 'Familie' })" | ForEach-Object { New-Item -ItemType Directory -Force (Join-Path $Path "Netz\$_") | Out-Null }
