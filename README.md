# Owlwatch Windows Desktop (.NET 8 WPF + WebView2)

Owlwatch'ın **Windows 10 / 11 (x64)** için yerel masaüstü uygulamasıdır (**ProjectTieneDiaga**, MIT Lisansı). Çerçevesiz OLED koyu arayüz (`WebView2`), Windows DPAPI şifreli TieneDiaga bulut eşleştirme (`X-Owl-Token`), Android uyumlu çift protokol Kapalı Devre LAN keşfi (`UDP 41891` + `UDP/HTTP 41890`), gerçek Win32 Bluetooth eşleşme listesi, sistem tepsisi ve doğrudan GitHub Releases SHA-256 doğrulamalı OTA güncelleyici içerir.

## Dağıtım Paketleri
- **`Owlwatch-Setup-x64.exe`** *(Önerilen Kurulum Sihirbazı — Inno Setup 6)*: Türkçe/İngilizce kurulum sihirbazı, Başlat Menüsü ve Masaüstü kısayolu, isteğe bağlı Windows başlangıcında otomatik çalıştırma, temiz kaldırma (Program Ekle/Kaldır).
- **`Owlwatch-Windows-x64.exe`** *(Taşınabilir / Portable)*: Kurulum gerektirmeyen tek dosya x64 çalıştırılabilir paket.
- **`SHA256SUMS.txt` & `release-manifest-windows.json`**: Her iki paket için SHA-256 doğrulama özetleri ve OTA manifest dosyası.

## Gereksinimler
- Windows 10/11 (x64)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (yalnızca yerel derleme için; yayınlanan paketler self-contained'dir)
- [Inno Setup 6](https://jrsoftware.org/isinfo.php) (yerel `Owlwatch-Setup-x64.exe` kurulum paketi derlemek için)
- Microsoft Edge WebView2 Runtime (Windows 11'de yerleşik)

## Yerel Test, Tek Dosya `.exe` ve Kurulum Sihirbazı Derleme

```powershell
dotnet test Owlwatch.Windows.sln -c Release

dotnet publish src/Owlwatch.Desktop/Owlwatch.Desktop.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:Version=1.3.0 -o publish

& "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" `
  /DMyAppVersion=1.3.0 /DPublishDir=..\publish /DOutputDirPath=..\artifacts `
  installer\Owlwatch.iss
```

## GitHub Actions ile Otomatik Sürüm Yayınlama
1. Depoyu GitHub'da `v1ENIAC/owlwatch-windows` olarak oluşturup kaynakları gönderin.
2. Etiket basın:
   ```powershell
   git tag v1.3.0
   git push origin v1.3.0
   ```
3. `.github/workflows/release-windows.yml` iş akışı `windows-latest` üzerinde xUnit testlerini çalıştırır, `Owlwatch-Setup-x64.exe`, `Owlwatch-Windows-x64.exe`, `SHA256SUMS.txt` ve `release-manifest-windows.json` dosyalarını üretip GitHub Release olarak yayınlar.
