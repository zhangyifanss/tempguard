Add-Type -AssemblyName System.Drawing

$out = Join-Path $PSScriptRoot 'installer.ico'
$sizes = 256,128,64,48,32,24,16

function NewIconBitmap([int]$size) {
  $s = $size / 32.0
  $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  if ($size -le 24) { $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::None; $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::Half } else { $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias }
  $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
  $g.Clear([System.Drawing.Color]::Transparent)

  $pad = 2.0 * $s
  $rect = New-Object System.Drawing.RectangleF $pad, $pad, ($size - 2 * $pad), ($size - 2 * $pad)
  $rad = 9.0 * $s

  $path = New-Object System.Drawing.Drawing2D.GraphicsPath
  $d = $rad * 2
  $path.AddArc($rect.X, $rect.Y, $d, $d, 180, 90)
  $path.AddArc($rect.Right - $d, $rect.Y, $d, $d, 270, 90)
  $path.AddArc($rect.Right - $d, $rect.Bottom - $d, $d, $d, 0, 90)
  $path.AddArc($rect.X, $rect.Bottom - $d, $d, $d, 90, 90)
  $path.CloseFigure()

  $base = [System.Drawing.Color]::FromArgb(255, 74, 222, 128)
  $light = [System.Windows.Forms.ControlPaint]::Light($base, 0.34)
  $dark = [System.Windows.Forms.ControlPaint]::Dark($base, 0.30)
  $lg = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, $light, $dark, 90.0
  $g.FillPath($lg, $path)

  $hlRect = New-Object System.Drawing.RectangleF ($rect.X + 1 * $s), ($rect.Y + 1 * $s), ($rect.Width - 2 * $s), ($rect.Height * 0.52)
  $hlPath = New-Object System.Drawing.Drawing2D.GraphicsPath
  $hlPath.AddArc($hlRect.X, $hlRect.Y, ($rad * 2), ($rad * 2), 180, 90)
  $hlPath.AddArc($hlRect.Right - $rad * 2, $hlRect.Y, ($rad * 2), ($rad * 2), 270, 90)
  $hlPath.AddLine($hlRect.Right, $hlRect.Bottom, $hlRect.X, $hlRect.Bottom)
  $hlPath.CloseFigure()
  $hlBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $hlRect, ([System.Drawing.Color]::FromArgb(46, 255, 255, 255)), ([System.Drawing.Color]::FromArgb(0, 255, 255, 255)), 90.0
  $g.FillPath($hlBrush, $hlPath)

  $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(58, 255, 255, 255)), (1.0 * $s)
  $pen.Alignment = [System.Drawing.Drawing2D.PenAlignment]::Inset
  $g.DrawPath($pen, $path)

  $white = [System.Drawing.Color]::FromArgb(255, 255, 255)
  $tubeW = 2.3 * $s
  $cx = 16.0 * $s
  $top = 6.4 * $s
  $bulbD = 8.2 * $s
  $bulbCy = 19.2 * $s
  $bulbCx = 16.0 * $s

  $g.FillRectangle((New-Object System.Drawing.SolidBrush $white), ($cx - $tubeW / 2), $top, $tubeW, ($bulbCy - $top))
  $g.FillEllipse((New-Object System.Drawing.SolidBrush $white), ($bulbCx - $bulbD / 2), ($bulbCy - $bulbD / 2), $bulbD, $bulbD)

  $g.Dispose()
  return $bmp
}

function GetDibBytes([System.Drawing.Bitmap]$bmp) {
  $w = $bmp.Width
  $h = $bmp.Height
  $data = New-Object System.IO.MemoryStream
  $bw = New-Object System.IO.BinaryWriter $data

  # BITMAPINFOHEADER
  $bw.Write([UInt32]40)
  $bw.Write([Int32]$w)
  $bw.Write([Int32]($h * 2))
  $bw.Write([UInt16]1)
  $bw.Write([UInt16]32)
  $bw.Write([UInt32]0)
  $bw.Write([UInt32]($w * $h * 4))
  $bw.Write([Int32]0); $bw.Write([Int32]0)
  $bw.Write([UInt32]0); $bw.Write([UInt32]0)

  for ($y = $h - 1; $y -ge 0; $y--) {
    for ($x = 0; $x -lt $w; $x++) {
      $c = $bmp.GetPixel($x, $y)
      $bw.Write([byte]$c.B); $bw.Write([byte]$c.G); $bw.Write([byte]$c.R); $bw.Write([byte]$c.A)
    }
  }

  $maskRow = [math]::Floor(($w + 31) / 32) * 4
  $zeroRow = New-Object byte[] $maskRow
  for ($y = 0; $y -lt $h; $y++) { $bw.Write($zeroRow) }

  $bw.Flush()
  $bytes = $data.ToArray()
  $bw.Dispose(); $data.Dispose()
  return ,$bytes
}

$images = @()
foreach ($sz in $sizes) {
  $bmp = NewIconBitmap $sz
  $dib = GetDibBytes $bmp
  $images += ,@{ Size = $sz; Bytes = $dib; W = $bmp.Width; H = $bmp.Height }
  $bmp.Dispose()
}

$ms = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter $ms
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$images.Count)

$offset = 6 + 16 * $images.Count
foreach ($img in $images) {
  $dim = $img.Size
  if ($dim -ge 256) { $dim = 0 }
  $bw.Write([byte]$dim); $bw.Write([byte]$dim)
  $bw.Write([byte]0); $bw.Write([byte]0)
  $bw.Write([UInt16]1); $bw.Write([UInt16]32)
  $bw.Write([UInt32]$img.Bytes.Length)
  $bw.Write([UInt32]$offset)
  $offset += $img.Bytes.Length
}
foreach ($img in $images) { $bw.Write($img.Bytes) }
$bw.Flush()
[System.IO.File]::WriteAllBytes($out, $ms.ToArray())
$bw.Dispose(); $ms.Dispose()

Write-Output ("ico written: " + $out + " " + (Get-Item -LiteralPath $out).Length + " bytes, " + $images.Count + " sizes")
