# Owlwatch Windows Desktop (.NET 8 WPF + WebView2)

Owlwatch'ın **Windows 10 / 11 (x64)** için tek dosya (`.exe`) yerel masaüstü uygulamasıdır. Çerçevesiz OLED koyu arayüz (`WebView2`), Windows DPAPI şifreli TieneDiaga bulut eşleştirme (`X-Owl-Token`), Kapalı Devre LAN keşfi/yayını (`UDP/HTTP 41890`), gerçek Win32 Bluetooth eşleşme listesi, sistem tepsisi ve doğrudan GitHub Releases SHA-256 doğrulamalı OTA güncelleyici içerir.

## Gereksinimler
- Windows 10/11 (x64)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (yalnızca yerel derleme için; yayınlanan `.exe` self-contained'dir)
- Microsoft Edge WebView2 Runtime (Windows 11'de yerleşik)

## Yerel Test ve Tek Dosya `.exe` Derleme

```powershell
dotnet test Owlwatch.Windows.sln -c Release

dotnet publish src/Owlwatch.Desktop/Owlwatch.Desktop.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -o publish
```

## GitHub Actions ile Otomatik Sürüm Yayınlama
1. Depoyu GitHub'da `v1ENIAC/owlwatch-windows` olarak oluşturup kaynakları gönderin.
2. Etiket basın:
   ```powershell
   git tag v1.0.0
   git push origin v1.0.0
   ```
3. `.github/workflows/release-windows.yml` iş akışı `windows-latest` üzerinde xUnit testlerini çalıştırır, `Owlwatch-Windows-x64.exe`, `SHA256SUMS.txt` ve `release-manifest-windows.json` dosyalarını üretip GitHub Release olarak yayınlar.
