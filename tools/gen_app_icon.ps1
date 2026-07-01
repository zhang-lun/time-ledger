Add-Type -AssemblyName System.Drawing
$root = Split-Path -Parent $PSScriptRoot
$out  = Join-Path $root "assets\icons"
New-Item -ItemType Directory -Force -Path $out | Out-Null

$SM = [System.Drawing.Drawing2D.SmoothingMode]
$LC = [System.Drawing.Drawing2D.LineCap]
$black = [System.Drawing.Color]::FromArgb(255,28,28,32)

function C([int]$a,[int]$r,[int]$g,[int]$b){ [System.Drawing.Color]::FromArgb($a,$r,$g,$b) }

function New-G([int]$S){
  $bmp = New-Object System.Drawing.Bitmap($S,$S)
  $g   = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = $SM::AntiAlias
  $g.Clear([System.Drawing.Color]::Transparent)
  ,@($bmp,$g)
}

# ============ Debug：橙色秒表 ============
function Draw-Stopwatch([int]$S){
  $r = New-G $S; $bmp=$r[0]; $g=$r[1]
  $cx=$S*0.5; $cy=$S*0.54; $R=$S*0.40; $stroke=$S*0.052
  $arcB = C 255 255 196 0

  # 顶部按钮 + 连接柄
  $btnW=$S*0.16; $btnH=$S*0.085; $btnX=$cx-$btnW/2; $btnY=$cy-$R-$S*0.085; $d=$btnH
  $bp=New-Object System.Drawing.Drawing2D.GraphicsPath
  $bp.AddArc($btnX,$btnY,$d,$d,180,90); $bp.AddArc($btnX+$btnW-$d,$btnY,$d,$d,270,90)
  $bp.AddArc($btnX+$btnW-$d,$btnY+$btnH-$d,$d,$d,0,90); $bp.AddArc($btnX,$btnY+$btnH-$d,$d,$d,90,90); $bp.CloseFigure()
  $stem=New-Object System.Drawing.SolidBrush($black)
  $g.FillRectangle($stem,[single]($cx-$S*0.028),[single]($btnY+$btnH*0.6),[single]($S*0.056),[single]($S*0.075))
  $g.FillPath((New-Object System.Drawing.SolidBrush((C 255 60 62 68))),$bp)

  # 阴影盘
  $g.FillEllipse((New-Object System.Drawing.SolidBrush((C 255 176 178 182))),[single]($cx-$R-$S*0.03),[single]($cy-$R+$S*0.03),[single]($R*2),[single]($R*2))
  # 白盘 + 黑圈
  $g.FillEllipse((New-Object System.Drawing.SolidBrush((C 255 255 255 255))),[single]($cx-$R),[single]($cy-$R),[single]($R*2),[single]($R*2))
  $g.DrawEllipse((New-Object System.Drawing.Pen($black,[single]$stroke)),[single]($cx-$R),[single]($cy-$R),[single]($R*2),[single]($R*2))

  # 彩色弧（深橙→琥珀）
  $segs=60; $startDeg=-70.0; $sweep=200.0; $arcW=$stroke*1.35
  for($i=0;$i -lt $segs;$i++){
    $t=$i/$segs
    $col=C 255 ([int](245+($arcB.R-245)*$t)) ([int](124+($arcB.G-124)*$t)) ([int](0+($arcB.B-0)*$t))
    $pen=New-Object System.Drawing.Pen($col,[single]$arcW); $pen.StartCap=$LC::Round; $pen.EndCap=$LC::Round
    $g.DrawArc($pen,[single]($cx-$R),[single]($cy-$R),[single]($R*2),[single]($R*2),[single]($startDeg+$sweep*$t),[single]($sweep/$segs+0.6))
  }
  # 刻度
  $tp=New-Object System.Drawing.Pen($black,[single]($S*0.02)); $tp.StartCap=$LC::Round; $tp.EndCap=$LC::Round
  for($k=0;$k -lt 12;$k++){
    $a=[Math]::PI*2*$k/12-[Math]::PI/2; $ro=$R*0.80; $ri=($k%3 -eq 0)?($R*0.62):($R*0.70)
    $g.DrawLine($tp,[single]($cx+[Math]::Cos($a)*$ri),[single]($cy+[Math]::Sin($a)*$ri),[single]($cx+[Math]::Cos($a)*$ro),[single]($cy+[Math]::Sin($a)*$ro))
  }
  # 指针
  $hp=New-Object System.Drawing.Pen($black,[single]($S*0.038)); $hp.StartCap=$LC::Round; $hp.EndCap=$LC::Round
  $g.DrawLine($hp,[single]$cx,[single]$cy,[single]$cx,[single]($cy-$R*0.50))
  $g.DrawLine($hp,[single]$cx,[single]$cy,[single]($cx+$R*0.44),[single]$cy)
  $g.FillEllipse($stem,[single]($cx-$S*0.022),[single]($cy-$S*0.022),[single]($S*0.044),[single]($S*0.044))
  $g.Dispose(); return $bmp
}

# ============ Release：蓝青色时钟 ============
function Draw-Clock([int]$S){
  $r = New-G $S; $bmp=$r[0]; $g=$r[1]
  $cx=$S*0.5; $cy=$S*0.5; $Ro=$S*0.40; $band=$S*0.05; $Ri=$Ro-$band
  $ring=$S*0.03   # 黑色描边粗细

  # 外侧彩色圆盘（青绿→天蓝 水平渐变）
  $rect=New-Object System.Drawing.RectangleF([single]($cx-$Ro),[single]($cy-$Ro),[single]($Ro*2),[single]($Ro*2))
  $grad=New-Object System.Drawing.Drawing2D.LinearGradientBrush($rect,(C 255 94 234 212),(C 255 56 189 248),0)
  $g.FillEllipse($grad,$rect)
  # 内部白盘
  $g.FillEllipse((New-Object System.Drawing.SolidBrush((C 255 255 255 255))),[single]($cx-$Ri),[single]($cy-$Ri),[single]($Ri*2),[single]($Ri*2))
  # 内外黑圈
  $pen=New-Object System.Drawing.Pen($black,[single]$ring)
  $g.DrawEllipse($pen,[single]($cx-$Ro),[single]($cy-$Ro),[single]($Ro*2),[single]($Ro*2))
  $g.DrawEllipse($pen,[single]($cx-$Ri),[single]($cy-$Ri),[single]($Ri*2),[single]($Ri*2))

  # 刻度：12 个粗刻度，跨越色带并向外伸出
  $tp=New-Object System.Drawing.Pen($black,[single]($S*0.03)); $tp.StartCap=$LC::Round; $tp.EndCap=$LC::Round
  for($k=0;$k -lt 12;$k++){
    $a=[Math]::PI*2*$k/12-[Math]::PI/2
    $r1=$Ri+$band*0.15; $r2=$Ro+$S*0.055
    $g.DrawLine($tp,[single]($cx+[Math]::Cos($a)*$r1),[single]($cy+[Math]::Sin($a)*$r1),[single]($cx+[Math]::Cos($a)*$r2),[single]($cy+[Math]::Sin($a)*$r2))
  }
  # 次刻度（每两大刻度间一个短刻度）
  $tp2=New-Object System.Drawing.Pen($black,[single]($S*0.022)); $tp2.StartCap=$LC::Round; $tp2.EndCap=$LC::Round
  for($k=0;$k -lt 12;$k++){
    $a=[Math]::PI*2*($k+0.5)/12-[Math]::PI/2
    $r1=$Ro-$band*0.1; $r2=$Ro+$S*0.03
    $g.DrawLine($tp2,[single]($cx+[Math]::Cos($a)*$r1),[single]($cy+[Math]::Sin($a)*$r1),[single]($cx+[Math]::Cos($a)*$r2),[single]($cy+[Math]::Sin($a)*$r2))
  }

  # 指针：时针朝上，分针指向约 4 点
  $hp=New-Object System.Drawing.Pen($black,[single]($S*0.045)); $hp.StartCap=$LC::Round; $hp.EndCap=$LC::Round
  $g.DrawLine($hp,[single]$cx,[single]$cy,[single]$cx,[single]($cy-$Ri*0.62))
  $am=[Math]::PI*2*(4/12)-[Math]::PI/2
  $g.DrawLine($hp,[single]$cx,[single]$cy,[single]($cx+[Math]::Cos($am)*$Ri*0.72),[single]($cy+[Math]::Sin($am)*$Ri*0.72))
  $g.FillEllipse((New-Object System.Drawing.SolidBrush($black)),[single]($cx-$S*0.02),[single]($cy-$S*0.02),[single]($S*0.04),[single]($S*0.04))
  $g.Dispose(); return $bmp
}

# ============ 打包 .ico ============
function Save-Ico([string]$style,[string]$path){
  $sizes=@(16,32,48,64,128,256); $pngs=@()
  foreach($sz in $sizes){
    $bmp = if($style -eq 'clock'){ Draw-Clock $sz } else { Draw-Stopwatch $sz }
    $m=New-Object System.IO.MemoryStream
    $bmp.Save($m,[System.Drawing.Imaging.ImageFormat]::Png); $pngs+=,($m.ToArray()); $bmp.Dispose(); $m.Dispose()
  }
  $fs=New-Object System.IO.FileStream($path,[System.IO.FileMode]::Create); $bw=New-Object System.IO.BinaryWriter($fs)
  $bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
  $offset=6+16*$sizes.Count
  for($i=0;$i -lt $sizes.Count;$i++){
    $sz=$sizes[$i]; $len=$pngs[$i].Length
    $bw.Write([Byte]($(if($sz -ge 256){0}else{$sz}))); $bw.Write([Byte]($(if($sz -ge 256){0}else{$sz})))
    $bw.Write([Byte]0); $bw.Write([Byte]0); $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$len); $bw.Write([UInt32]$offset); $offset+=$len
  }
  foreach($p in $pngs){ $bw.Write($p) }
  $bw.Flush(); $bw.Close(); $fs.Close()
}

Save-Ico 'clock'     (Join-Path $out "app-debug.ico")
Save-Ico 'stopwatch' (Join-Path $out "app-release.ico")
(Draw-Clock 256).Save((Join-Path $out "preview-debug.png"),[System.Drawing.Imaging.ImageFormat]::Png)
(Draw-Stopwatch 256).Save((Join-Path $out "preview-release.png"),[System.Drawing.Imaging.ImageFormat]::Png)

Write-Host "done -> $out"
Get-ChildItem $out -Filter "app-*.ico" | Select-Object Name,Length
