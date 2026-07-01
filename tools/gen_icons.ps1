Add-Type -AssemblyName System.Drawing
$out = "assets\icons"
New-Item -ItemType Directory -Force -Path $out | Out-Null

function New-Bitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)
    return @($bmp, $g)
}
function RoundRectPath($x,$y,$w,$h,$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r*2
    $p.AddArc($x,$y,$d,$d,180,90)
    $p.AddArc($x+$w-$d,$y,$d,$d,270,90)
    $p.AddArc($x+$w-$d,$y+$h-$d,$d,$d,0,90)
    $p.AddArc($x,$y+$h-$d,$d,$d,90,90)
    $p.CloseFigure()
    return $p
}
function C([int]$r,[int]$g,[int]$b) { [System.Drawing.Color]::FromArgb(255,$r,$g,$b) }
function Fill-Bg($g,$size,$c1,$c2,$radius) {
    $rect = New-Object System.Drawing.RectangleF(0,0,$size,$size)
    $path = RoundRectPath 0 0 $size $size $radius
    $br = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rect,$c1,$c2,[System.Drawing.Drawing2D.LinearGradientMode]::ForwardDiagonal)
    $g.FillPath($br, $path)
    $br.Dispose(); $path.Dispose()
}
function Save($bmp,$name) {
    $path = Join-Path $out $name
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    "  $name"
}

$S = 256
$white = C 255 255 255

# 1) 蓝色渐变 + 时钟(经典)
$r = New-Bitmap $S; $bmp=$r[0]; $g=$r[1]
Fill-Bg $g $S (C 59 130 246) (C 37 99 235) ($S*0.24)
$pen = New-Object System.Drawing.Pen($white, ($S*0.05)); $pen.StartCap='Round'; $pen.EndCap='Round'
$cx=$S/2; $cy=$S/2; $rad=$S*0.28
$g.DrawEllipse($pen, $cx-$rad,$cy-$rad,$rad*2,$rad*2)
$g.DrawLine($pen,$cx,$cy,$cx,($cy-$rad*0.55))
$g.DrawLine($pen,$cx,$cy,($cx+$rad*0.6),($cy+$rad*0.15))
Save $bmp "01-clock-blue.png"; $g.Dispose(); $bmp.Dispose()

# 2) 青绿渐变 + 时钟
$r = New-Bitmap $S; $bmp=$r[0]; $g=$r[1]
Fill-Bg $g $S (C 16 185 129) (C 5 150 105) ($S*0.24)
$pen = New-Object System.Drawing.Pen($white, ($S*0.05)); $pen.StartCap='Round'; $pen.EndCap='Round'
$g.DrawEllipse($pen, $cx-$rad,$cy-$rad,$rad*2,$rad*2)
$g.DrawLine($pen,$cx,$cy,$cx,($cy-$rad*0.55))
$g.DrawLine($pen,$cx,$cy,($cx+$rad*0.6),($cy+$rad*0.15))
Save $bmp "02-clock-teal.png"; $g.Dispose(); $bmp.Dispose()

# 3) 靛蓝渐变 + 沙漏
$r = New-Bitmap $S; $bmp=$r[0]; $g=$r[1]
Fill-Bg $g $S (C 99 102 241) (C 67 56 202) ($S*0.24)
$pen = New-Object System.Drawing.Pen($white, ($S*0.055)); $pen.StartCap='Round'; $pen.EndCap='Round'; $pen.LineJoin='Round'
$hw=$S*0.20; $ht=$S*0.26
$g.DrawLine($pen, ($cx-$hw),($cy-$ht), ($cx+$hw),($cy-$ht))
$g.DrawLine($pen, ($cx-$hw),($cy+$ht), ($cx+$hw),($cy+$ht))
$g.DrawLine($pen, ($cx-$hw),($cy-$ht), ($cx+$hw),($cy+$ht))
$g.DrawLine($pen, ($cx+$hw),($cy-$ht), ($cx-$hw),($cy+$ht))
Save $bmp "03-hourglass-indigo.png"; $g.Dispose(); $bmp.Dispose()

# 4) 橙色渐变 + 秒表
$r = New-Bitmap $S; $bmp=$r[0]; $g=$r[1]
Fill-Bg $g $S (C 249 115 22) (C 234 88 12) ($S*0.24)
$pen = New-Object System.Drawing.Pen($white, ($S*0.05)); $pen.StartCap='Round'; $pen.EndCap='Round'
$rad2=$S*0.26
$g.DrawEllipse($pen, $cx-$rad2,($cy+$S*0.02)-$rad2,$rad2*2,$rad2*2)
# 顶部按钮与柄
$g.DrawLine($pen,$cx,($cy+$S*0.02-$rad2-$S*0.04),$cx,($cy+$S*0.02-$rad2))
$g.DrawLine($pen,($cx-$S*0.06),($cy+$S*0.02-$rad2-$S*0.05),($cx+$S*0.06),($cy+$S*0.02-$rad2-$S*0.05))
# 指针
$g.DrawLine($pen,$cx,($cy+$S*0.02),$cx,($cy+$S*0.02-$rad2*0.55))
Save $bmp "04-stopwatch-orange.png"; $g.Dispose(); $bmp.Dispose()

# 5) 深色渐变 + 账本条形 + 时钟徽标
$r = New-Bitmap $S; $bmp=$r[0]; $g=$r[1]
Fill-Bg $g $S (C 30 41 59) (C 15 23 42) ($S*0.24)
$bar = New-Object System.Drawing.SolidBrush((C 96 165 250))
$bx=$S*0.24; $bw=$S*0.16
$g.FillPath($bar, (RoundRectPath $bx ($S*0.5) $bw ($S*0.26) ($bw*0.3)))
$g.FillPath((New-Object System.Drawing.SolidBrush((C 52 211 153))), (RoundRectPath ($bx+$S*0.2) ($S*0.38) $bw ($S*0.38) ($bw*0.3)))
$g.FillPath((New-Object System.Drawing.SolidBrush((C 251 191 36))), (RoundRectPath ($bx+$S*0.4) ($S*0.28) $bw ($S*0.48) ($bw*0.3)))
Save $bmp "05-bars-dark.png"; $g.Dispose(); $bmp.Dispose()

# 6) 蓝紫渐变 + 圆环进度 + 时钟
$r = New-Bitmap $S; $bmp=$r[0]; $g=$r[1]
Fill-Bg $g $S (C 129 140 248) (C 79 70 229) ($S*0.24)
$penBg = New-Object System.Drawing.Pen((C 255 255 255), ($S*0.05)); $penBg.StartCap='Round'; $penBg.EndCap='Round'
$ringBrush = New-Object System.Drawing.SolidBrush((C 255 255 255))
$penRing = New-Object System.Drawing.Pen((C 255 255 255), ($S*0.055)); $penRing.StartCap='Round'; $penRing.EndCap='Round'
$rr=$S*0.27
$penFaint = New-Object System.Drawing.Pen(([System.Drawing.Color]::FromArgb(90,255,255,255)), ($S*0.055)); $penFaint.StartCap='Round'; $penFaint.EndCap='Round'
$g.DrawArc($penFaint, $cx-$rr,$cy-$rr,$rr*2,$rr*2, 0, 360)
$g.DrawArc($penRing, $cx-$rr,$cy-$rr,$rr*2,$rr*2, -90, 260)
$penH = New-Object System.Drawing.Pen((C 255 255 255), ($S*0.045)); $penH.StartCap='Round'; $penH.EndCap='Round'
$g.DrawLine($penH,$cx,$cy,$cx,($cy-$rr*0.5))
$g.DrawLine($penH,$cx,$cy,($cx+$rr*0.55),$cy)
Save $bmp "06-ring-violet.png"; $g.Dispose(); $bmp.Dispose()

"done -> $out"
