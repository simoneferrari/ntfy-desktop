# Generates the bundled notification sound/icon library (deterministic, no deps).
Add-Type -AssemblyName System.Drawing

$sounds = @{
  chime = @(880.0, 1174.7); ping = @(1318.5); bell = @(659.3, 987.8); alert = @(440.0, 554.4, 659.3)
}
foreach ($name in $sounds.Keys) {
  $rate = 44100; $amp = 0.28; $bytes = New-Object System.Collections.Generic.List[byte]
  $dataLen = 0
  foreach ($freq in $sounds[$name]) {
    $n = [int]($rate * 0.16)
    for ($i = 0; $i -lt $n; $i++) {
      $t = $i / $rate
      $env = [Math]::Sin([Math]::PI * $i / $n)          # attack+decay
      $v = [int16]([Math]::Sin(2 * [Math]::PI * $freq * $t) * $env * $amp * 32767)
      $bytes.Add([byte]($v -band 0xFF)); $bytes.Add([byte](($v -shr 8) -band 0xFF))
      $dataLen += 2
    }
  }
  $ms = New-Object System.IO.MemoryStream
  $w = New-Object System.IO.BinaryWriter($ms)
  $w.Write([Text.Encoding]::ASCII.GetBytes("RIFF")); $w.Write([int](36 + $dataLen)); $w.Write([Text.Encoding]::ASCII.GetBytes("WAVE"))
  $w.Write([Text.Encoding]::ASCII.GetBytes("fmt ")); $w.Write([int]16); $w.Write([int16]1); $w.Write([int16]1)
  $w.Write([int]$rate); $w.Write([int]($rate * 2)); $w.Write([int16]2); $w.Write([int16]16)
  $w.Write([Text.Encoding]::ASCII.GetBytes("data")); $w.Write([int]$dataLen)
  $bytes.ToArray() | ForEach-Object { $w.Write($_) }
  $w.Flush(); [IO.File]::WriteAllBytes("$PSScriptRoot\sounds\$name.wav", $ms.ToArray())
  $w.Dispose(); $ms.Dispose()
}

$glyphs = @{
  bell     = [char]::ConvertFromUtf32(0x1F514)
  envelope = [char]::ConvertFromUtf32(0x2709)
  chat     = [char]::ConvertFromUtf32(0x1F4AC)
  alert    = [char]::ConvertFromUtf32(0x26A0)
}
foreach ($name in $glyphs.Keys) {
  $bmp = New-Object System.Drawing.Bitmap 64, 64
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'
  $font = New-Object System.Drawing.Font 'Segoe UI Emoji', 34
  $brush = [System.Drawing.Brushes]::White
  $fmt = New-Object System.Drawing.StringFormat
  $fmt.Alignment = 'Center'; $fmt.LineAlignment = 'Center'
  $g.DrawString($glyphs[$name], $font, $brush, (New-Object System.Drawing.RectangleF 0,0,64,64), $fmt)
  $bmp.Save("$PSScriptRoot\icons\topic-$name.png", [System.Drawing.Imaging.ImageFormat]::Png)
  $g.Dispose(); $bmp.Dispose()
}
