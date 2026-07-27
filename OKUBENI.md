# Kooperatif Aidat Takip Sistemi

Sunucu + veritabanı tabanlı web uygulaması. **.NET 10 (ASP.NET Core)** ile yazılmıştır, veriler **SQLite** veritabanında (`koop.db`) tutulur. Birden çok cihazdan aynı ağ üzerinden erişilebilir, şifreler güvenli biçimde (PBKDF2) saklanır.

## Başlatma

**Kolay yol:** `Basla.bat` dosyasına çift tıklayın. Sunucu başlar ve tarayıcı otomatik açılır.

**Elle:** Komut isteminde bu klasörde:
```
dotnet run -c Release
```
Sonra tarayıcıdan **http://localhost:5080** adresine gidin.

**İlk giriş (yönetici):** kullanıcı adı `admin`, şifre `admin` — girdikten sonra bu şifreyi mutlaka değiştirin (Üyeler sekmesi → admin satırı → Düzenle).

## Aynı ağdaki başka cihazlardan erişim
Sunucunun çalıştığı bilgisayarın yerel IP adresini bulun (`ipconfig`), diğer cihazlardan `http://SUNUCU-IP:5080` yazın. `appsettings.json` içindeki `"Urls"` değerini `http://0.0.0.0:5080` yaparsanız dış erişime açılır (Windows Güvenlik Duvarı'nda 5080 portuna izin vermeniz gerekebilir).

## Özellikler

**Üye sayfası** — kendi borç/ödeme/faiz hareketleri, tip ve açıklama kolonları, yürüyen bakiye; altta Toplam Borç / Toplam Ödeme / Toplam Faiz / Kalan Bakiye; kendi defterini Excel indirir.

**Yönetici paneli (4 sekme):**
1. **Üyeler** — kullanıcı adı/şifre/kod/e-posta ile üye oluştur-düzenle-sil; özet Excel indir; hatırlatma e-postası gönder.
2. **Borç / Ödeme Girişi** — üye seçip borç veya ödeme kaydı işleme, işlem geçmişi ve o üyenin Excel defteri.
3. **Toplu Borçlandırma** — tüm üyelere tek seferde belirtilen tarih/tutarda borç.
4. **Parametreler** — Aylık Faiz (%). Ödenmemiş bakiyeye her ay sonunda uygulanır (bileşik; içinde bulunulan ay hariç).

## E-posta hatırlatma ayarı
`appsettings.json` içindeki `Smtp` bölümünü doldurun (Gmail örneği):
```json
"Smtp": {
  "Host": "smtp.gmail.com",
  "Port": 587,
  "User": "adresiniz@gmail.com",
  "Password": "uygulama-sifresi",   // Gmail 'Uygulama Şifresi'
  "From": "adresiniz@gmail.com",
  "FromName": "Kooperatif Aidat Takip",
  "UseStartTls": true
}
```
Ayarladıktan sonra **Üyeler sekmesi → "Hatırlatma Gönder"** butonu ile bakiyesi olan ve e-postası kayıtlı üyelere hatırlatma yollanır.

**Otomatik aylık gönderim:** `appsettings.json` → `Reminders` bölümünde `"Enabled": true` yapın; `DayOfMonth` ve `Hour` ile ayın hangi günü/saati gönderileceğini belirleyin (sunucunun o anda çalışıyor olması gerekir).

## Güvenlik notu
Kullanmadan önce `appsettings.json` içindeki `Jwt:Secret` değerini uzun ve rastgele bir metinle **mutlaka değiştirin**. Bu anahtar oturum belirteçlerini imzalar.

## Yedekleme
Tüm veriler tek dosyadadır: **`koop.db`**. Bu dosyayı kopyalayarak yedek alabilirsiniz (sunucu kapalıyken).

## Teknik
- `Program.cs` — API uç noktaları ve sunucu kurulumu
- `Db.cs` — SQLite şeması ve erişim
- `Auth.cs` — şifre saklama (PBKDF2) ve oturum belirteci (HMAC)
- `Ledger.cs` — bakiye ve faiz hesabı
- `Excel.cs` — Excel (.xlsx) üretimi (ClosedXML)
- `Mailer.cs` / `ReminderService.cs` — e-posta ve otomatik hatırlatma (MailKit)
- `wwwroot/` — arayüz (index.html, app.js, style.css)
