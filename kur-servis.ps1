# Bu betigi YONETICI olarak acilmis bir PowerShell penceresinde calistirin.
# (Baslat menusunde "PowerShell" yazip sag tik > "Yonetici olarak calistir")

$svcName = "KoopTakip"
# Turkce karakter iceren klasor yolunun servis kaydinda bozulmasini onlemek icin
# onceden dogrulanmis, ASCII-guvenli 8.3 kisa yol adini dogrudan kullaniyoruz.
$exePath = "C:\FABLE5~1\KOOPYE~1\publish\KOOPTA~1.EXE"

if (-not (([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltinRole]::Administrator))) {
    Write-Host "HATA: Bu betigi yonetici olarak calistirmalisiniz." -ForegroundColor Red
    exit 1
}

if (-not (Test-Path $exePath)) {
    Write-Host "HATA: Calistirilabilir dosya bulunamadi: $exePath" -ForegroundColor Red
    exit 1
}
Write-Host "Kullanilacak yol (dogrulandi): $exePath" -ForegroundColor Cyan

# Halihazirda elle calisan (arka planda baslatilmis) uygulama surecini durdur.
Get-Process -Name "KoopTakip" -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 1

$existing = Get-Service -Name $svcName -ErrorAction SilentlyContinue
if ($existing) {
    # Sil-ve-yeniden-olustur yerine MEVCUT servisi yerinde guncelliyoruz; boylece
    # "hizmet silinmek uzere imlendi" (1072) yaris durumuna hic girmiyoruz.
    Write-Host "Mevcut '$svcName' servisi bulundu, ayarlar guncelleniyor..."
    Stop-Service -Name $svcName -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 1
    sc.exe config $svcName binPath= $exePath start= auto DisplayName= "Koop Uye Takip" | Write-Host
}
else {
    Write-Host "Servis olusturuluyor (sc.exe ile)..."
    sc.exe create $svcName binPath= $exePath start= auto DisplayName= "Koop Uye Takip" | Write-Host
}
sc.exe description $svcName "Kooperatif aidat takip uygulamasi (ASP.NET Core)" | Out-Null

Write-Host "Kayitli binPath dogrulaniyor..."
sc.exe qc $svcName | Write-Host

# Cokerse: hemen yeniden baslat (1. hata), 5 sn sonra (2. hata), 10 sn sonra (sonraki hatalar). 1 gun sonra sayac sifirlanir.
sc.exe failure $svcName reset= 86400 actions= restart/1000/restart/5000/restart/10000 | Out-Null
sc.exe failureflag $svcName 1 | Out-Null

# Servisin baslamasi icin 5080 portu bos olmali.
Get-Process -Name "KoopTakip" -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 1

Write-Host "Servis baslatiliyor..."
Start-Service -Name $svcName -ErrorAction SilentlyContinue
Start-Sleep -Seconds 3

Get-Service -Name $svcName | Format-List Name, Status, StartType

$code = (Invoke-WebRequest -Uri "http://127.0.0.1:5080/" -UseBasicParsing -ErrorAction SilentlyContinue).StatusCode
Write-Host "HTTP durumu: $code"
if ($code -eq 200) {
    Write-Host "BASARILI: Servis calisiyor ve site erisilebilir." -ForegroundColor Green
} else {
    Write-Host "UYARI: Site 200 dondurmedi. Asagidaki komutla son hatayi kontrol edin:" -ForegroundColor Yellow
    Write-Host '  Get-WinEvent -LogName System -MaxEvents 5 | Where-Object {$_.Message -like "*KoopTakip*"} | Format-List TimeCreated,Message' -ForegroundColor Yellow
}
