# DisplaySwitcher

Çoklu monitör kurulumlarında seçili monitörün **DDC/CI giriş kaynağını (DisplayPort ⇄ HDMI)** tek tıkla değiştiren ve aktif kaynağa göre **Windows ekran modunu (Extend / Duplicate)** otomatik senkronize eden hafif, penceresiz Windows aracı.

## Özellikler

- **DDC/CI Kaynak Geçişi (VCP `0x60`):** Monitörün fiziksel tuşlarına dokunmadan DisplayPort ve HDMI girişleri arasında geçiş yapar.
- **Sabit Monitör İndeksleme:** Windows `Extend` ve `Duplicate` modları arasında geçiş yaparken `DISPLAY1` / `DISPLAY2` sırasını değiştirebildiği için monitörleri donanım kimliğine (`DeviceID`) göre deterministik olarak sıralar; seçtiğiniz `MonitorIndex` her zaman aynı fiziksel monitörü hedefler.
- **Kesin Ekran Modu Senkronizasyonu:** Kaynak değişiminden sonra monitörün gerçek VCP `0x60` değerini doğrular ve `SetDisplayConfig` API'si ile hedef ekran topolojisini (`Duplicate`, `Extend`, `Internal`, `External`) kesin olarak uygular.
- **Penceresiz Çalışma (`WinExe`):** Konsol penceresi açmadan arka planda anında çalışır; görev çubuğuna, masaüstü kısayoluna veya klavye/fare makrosuna atanabilir.

## Yapılandırma (`appsettings.json`)

Uygulama çalıştığı klasördeki `appsettings.json` dosyasını okur (dosya yoksa varsayılan değerlerle otomatik oluşturur). Kişisel/makineye özel ayarlarınızı Git'e göndermeden tutmak isterseniz `appsettings.Local.json` oluşturabilirsiniz (`.gitignore` tarafından hariç tutulur ve öncelikli okunur).

```json
{
  "MonitorIndex": 0,
  "DpInputCode": 15,
  "HdmiInputCode": 17,
  "SyncDisplayModeWithInput": true,
  "HdmiDisplayMode": "Duplicate",
  "DpDisplayMode": "Extend",
  "ModeSwitchDelayMs": 300
}
```

| Parametre | Varsayılan | Açıklama |
| :--- | :---: | :--- |
| `MonitorIndex` | `0` | Kaynağı değiştirilecek fiziksel monitörün sıfır tabanlı indeksi (`0`, `1`, ...). |
| `DpInputCode` | `15` | DisplayPort VCP `0x60` kodu (`0x0F` = `15`, AOC Q27E4U ve standart VESA). |
| `HdmiInputCode` | `17` | HDMI-1 VCP `0x60` kodu (`0x11` = `17`, AOC Q27E4U ve standart VESA). |
| `SyncDisplayModeWithInput` | `true` | `true` ise aktif kaynağa göre aşağıdaki ekran modlarını zorlar; `false` ise yalnızca `Extend` ⇄ `Duplicate` toggle yapar. |
| `HdmiDisplayMode` | `"Duplicate"` | Monitör HDMI kaynağındayken uygulanacak Windows ekran modu (`Duplicate`, `Extend`, `Internal`, `External`). |
| `DpDisplayMode` | `"Extend"` | Monitör DisplayPort kaynağındayken uygulanacak Windows ekran modu (`Duplicate`, `Extend`, `Internal`, `External`). |
| `ModeSwitchDelayMs` | `300` | DDC/CI kaynak geçişinden sonra doğrulama ve ekran modu değişimi öncesi bekleme süresi (ms). |

### Komut Satırı Parametresi

Config dosyasını değiştirmeden belirli bir monitör indeksini hedeflemek için indeks numarasını argüman olarak verebilirsiniz:

```powershell
DisplaySwitcher.exe 0
DisplaySwitcher.exe 1
```

## Gereksinimler & Derleme

- Windows 10 / 11
- Monitör OSD menüsünde **DDC/CI = Yes / On** açık olmalıdır.
- .NET SDK (`net11.0` — farklı bir .NET sürümü kullanıyorsanız `DisplaySwitcher.csproj` içindeki `<TargetFramework>` değerini `net8.0` veya `net9.0` olarak değiştirebilirsiniz).

### Release Derleme (Publish)

```powershell
dotnet publish -c Release -r win-x64 --no-self-contained
```

Çıktı dosyaları `bin\Release\net11.0\win-x64\publish\` klasöründe oluşturulur (`bin/` ve `obj/` klasörleri `.gitignore` ile Git takibinden hariç tutulmuştur).
