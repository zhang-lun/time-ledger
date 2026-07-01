Add-Type -AssemblyName System.Drawing
$out = "assets\icons"
New-Item -ItemType Directory -Force -Path $out | Out-Null
$D = [System.Drawing.Drawing2D.SmoothingMode]
function C([int]$a,[int]$r,[int]$g,[int]$b){ [System.Drawing.Color]::FromArgb($a,$r,$g,$b) }
function RR($x,$y,$w,$h,$r){ $p=New-Object System.Drawing.Drawing2D.GraphicsPath; $d=$r*2
 $p.AddArc($x,$y,$d,$d,180,90);$p.AddArc($x+$w-$d,$y,$d,$d,270,90);$p.AddArc($x+$w-$d,$y+$h-$d,$d,$d,0,90);$p.AddArc($x,$y+$h-$d,$d,$d,90,90);$p.CloseFigure();$p }
function New-G([int]$S){ $b=New-Object System.Drawing.Bitmap($S,$S); $g=[System.Drawing.Graphics]::FromImage($b); $g.SmoothingMode=$D::AntiAlias; $g.Clear([System.Drawing.Color]::Transparent); @($b,$g) }

# 多色竖向渐变背景
function Bg($g,$S,$cols,$radius){
  $rect=New-Object System.Drawing.RectangleF(0,0,$S,$S)
  $path=RR 0 0 $S $S $radius
  $br=New-Object System.Drawing.Drawing2D.LinearGradientBrush($rect,$cols[0],$cols[-1],90)
  $cb=New-Object System.Drawing.Drawing2D.ColorBlend($cols.Count)
  $cb.Colors=$cols
  $pos=@(); for($i=0;$i -lt $cols.Count;$i++){ $pos+=[single]($i/($cols.Count-1)) }
  $cb.Positions=$pos
  $br.InterpolationColors=$cb
  $g.FillPath($br,$path)
  return $path
}
# 顶部玻璃高光
function Gloss($g,$S,$path){
  $g.SetClip($path)
  $grect=New-Object System.Drawing.RectangleF(0,0,$S,$S*0.52)
  $gb=New-Object System.Drawing.Drawing2D.LinearGradientBrush($grect,(C 110 255 255 255),(C 0 255 255 255),90)
  $g.FillRectangle($gb,$grect)
  # 左上角径向亮点
  $rp=New-Object System.Drawing.Drawing2D.GraphicsPath; $rp.AddEllipse(-$S*0.2,-$S*0.3,$S*0.9,$S*0.8)
  $pgb=New-Object System.Drawing.Drawing2D.PathGradientBrush($rp)
  $pgb.CenterColor=(C 80 255 255 255); $pgb.SurroundColors=@((C 0 255 255 255))
  $g.FillPath($pgb,$rp)
  $g.ResetClip()
}
# 内描边(浅色 rim)
function Rim($g,$S,$radius){
  $p=RR ($S*0.02) ($S*0.02) ($S*0.96) ($S*0.96) ($radius*0.96)
  $pen=New-Object System.Drawing.Pen((C 60 255 255 255),($S*0.012)); $g.DrawPath($pen,$p)
}
function Clock($g,$S,$cx,$cy,$rad,$stroke){
  # 阴影
  $sp=New-Object System.Drawing.Pen((C 70 0 0 0),$stroke); $sp.StartCap='Round';$sp.EndCap='Round'
  $off=$S*0.014
  $g.DrawEllipse($sp,$cx-$rad,$cy-$rad+$off,$rad*2,$rad*2)
  $wp=New-Object System.Drawing.Pen((C 255 255 255 255),$stroke); $wp.StartCap='Round';$wp.EndCap='Round'
  $g.DrawEllipse($wp,$cx-$rad,$cy-$rad,$rad*2,$rad*2)
  $g.DrawLine($wp,$cx,$cy,$cx,($cy-$rad*0.55))
  $g.DrawLine($wp,$cx,$cy,($cx+$rad*0.6),($cy+$rad*0.15))
  $dot=New-Object System.Drawing.SolidBrush((C 255 255 255 255)); $d=$S*0.03; $g.FillEllipse($dot,$cx-$d/2,$cy-$d/2,$d,$d)
}
function Save($b,$n){ $b.Save((Join-Path $out $n),[System.Drawing.Imaging.ImageFormat]::Png); "  $n" }

$S=256; $cx=$S/2; $cy=$S/2; $rad=$S*0.28; $stroke=$S*0.05; $radius=$S*0.235

# v2-1 蓝→靛→紫,玻璃时钟
$r=New-G $S;$b=$r[0];$g=$r[1]
$p=Bg $g $S @((C 255 96 165 250),(C 255 59 130 246),(C 255 79 70 229)) $radius; Gloss $g $S $p; Rim $g $S $radius
Clock $g $S $cx $cy $rad $stroke; Save $b "v2-1-blueviolet.png"; $g.Dispose();$b.Dispose()

# v2-2 青→绿,玻璃时钟
$r=New-G $S;$b=$r[0];$g=$r[1]
$p=Bg $g $S @((C 255 45 212 191),(C 255 16 185 129),(C 255 5 122 85)) $radius; Gloss $g $S $p; Rim $g $S $radius
Clock $g $S $cx $cy $rad $stroke; Save $b "v2-2-teal.png"; $g.Dispose();$b.Dispose()

# v2-3 落日 橙→粉→紫,秒表
$r=New-G $S;$b=$r[0];$g=$r[1]
$p=Bg $g $S @((C 255 251 146 60),(C 255 244 63 94),(C 255 147 51 234)) $radius; Gloss $g $S $p; Rim $g $S $radius
$sw=$S*0.26; $ccy=$cy+$S*0.03
$sp=New-Object System.Drawing.Pen((C 70 0 0 0),$stroke);$sp.StartCap='Round';$sp.EndCap='Round'
$g.DrawEllipse($sp,$cx-$sw,$ccy-$sw+$S*0.014,$sw*2,$sw*2)
$wp=New-Object System.Drawing.Pen((C 255 255 255 255),$stroke);$wp.StartCap='Round';$wp.EndCap='Round'
$g.DrawEllipse($wp,$cx-$sw,$ccy-$sw,$sw*2,$sw*2)
$g.DrawLine($wp,$cx,($ccy-$sw-$S*0.05),$cx,($ccy-$sw))
$g.DrawLine($wp,($cx-$S*0.06),($ccy-$sw-$S*0.06),($cx+$S*0.06),($ccy-$sw-$S*0.06))
$g.DrawLine($wp,$cx,$ccy,$cx,($ccy-$sw*0.55))
Save $b "v2-3-sunset-stopwatch.png"; $g.Dispose();$b.Dispose()

# v2-4 深色霓虹 环形+时钟
$r=New-G $S;$b=$r[0];$g=$r[1]
$p=Bg $g $S @((C 255 30 41 59),(C 255 15 23 42),(C 255 2 6 23)) $radius; Rim $g $S $radius
$rr=$S*0.28
$glow=New-Object System.Drawing.Pen((C 90 56 189 248),($S*0.10));$glow.StartCap='Round';$glow.EndCap='Round'
$g.DrawArc($glow,$cx-$rr,$cy-$rr,$rr*2,$rr*2,-90,300)
$ring=New-Object System.Drawing.Pen((C 255 56 189 248),($S*0.05));$ring.StartCap='Round';$ring.EndCap='Round'
$g.DrawArc($ring,$cx-$rr,$cy-$rr,$rr*2,$rr*2,-90,300)
$hp=New-Object System.Drawing.Pen((C 255 226 232 240),($S*0.042));$hp.StartCap='Round';$hp.EndCap='Round'
$g.DrawLine($hp,$cx,$cy,$cx,($cy-$rr*0.5)); $g.DrawLine($hp,$cx,$cy,($cx+$rr*0.5),$cy)
Save $b "v2-4-neon-dark.png"; $g.Dispose();$b.Dispose()

# v2-5 靛蓝 玻璃沙漏
$r=New-G $S;$b=$r[0];$g=$r[1]
$p=Bg $g $S @((C 255 129 140 248),(C 255 99 102 241),(C 255 67 56 202)) $radius; Gloss $g $S $p; Rim $g $S $radius
$hw=$S*0.19;$ht=$S*0.24
$sp=New-Object System.Drawing.Pen((C 70 0 0 0),($S*0.055));$sp.StartCap='Round';$sp.EndCap='Round';$sp.LineJoin='Round'
$wp=New-Object System.Drawing.Pen((C 255 255 255 255),($S*0.055));$wp.StartCap='Round';$wp.EndCap='Round';$wp.LineJoin='Round'
foreach($pen in @($sp,$wp)){ $o= if($pen -eq $sp){$S*0.014}else{0}
 $g.DrawLine($pen,($cx-$hw),($cy-$ht+$o),($cx+$hw),($cy-$ht+$o))
 $g.DrawLine($pen,($cx-$hw),($cy+$ht+$o),($cx+$hw),($cy+$ht+$o))
 $g.DrawLine($pen,($cx-$hw),($cy-$ht+$o),($cx+$hw),($cy+$ht+$o))
 $g.DrawLine($pen,($cx+$hw),($cy-$ht+$o),($cx-$hw),($cy+$ht+$o)) }
Save $b "v2-5-hourglass.png"; $g.Dispose();$b.Dispose()

# v2-6 品红→紫 玻璃时钟 + 刻度点
$r=New-G $S;$b=$r[0];$g=$r[1]
$p=Bg $g $S @((C 255 236 72 153),(C 255 168 85 247),(C 255 99 102 241)) $radius; Gloss $g $S $p; Rim $g $S $radius
# 刻度点
$tick=New-Object System.Drawing.SolidBrush((C 130 255 255 255)); $tr=$S*0.315
for($i=0;$i -lt 12;$i++){ $a=$i*30*[Math]::PI/180; $tx=$cx+[Math]::Sin($a)*$tr; $ty=$cy-[Math]::Cos($a)*$tr; $td=$S*0.016; $g.FillEllipse($tick,$tx-$td,$ty-$td,$td*2,$td*2) }
Clock $g $S $cx $cy $rad $stroke; Save $b "v2-6-magenta-ticks.png"; $g.Dispose();$b.Dispose()

"done"
