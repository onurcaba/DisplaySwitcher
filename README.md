# DisplaySwitcher

Çoklu monitör kurulumlarında hem **Bluetooth klavye bağlantı durumuna göre otomatik KVM geçişi** yapan hem de istenirse **tek tıkla DDC/CI giriş kaynağını (DisplayPort ⇄ HDMI) ve Windows ekran modunu (Extend / Duplicate)** değiştiren hafif Windows aracı.

## Çalışma Modları

### 1. Bluetooth Dinleme Modu (`"BluetoothMode": 1`)
Uygulama **Sistem Tepsisi (System Tray)** üzerinde arka planda sürekli çalışır ve eşleşmiş Bluetooth klavyenizi (hem modern **BLE** hem **Classic Bluetooth**) gerçek zamanlı dinler:
- **Bluetooth Klavye Bağlandığında:** Önce Windows ekran modu **`Extend`** yapılır, ardından `MonitorIndex` numaralı monitör **DisplayPort** (`15`) kaynağına geçirilir.
- **Bluetooth Klavye Bağlantısı Koptuğunda:** `MonitorIndex` numaralı monitör **HDMI** (`17`) kaynağına geçirilir, ardından Windows ekran modu **`Duplicate`** yapılır.
- **Sistem Tepsisi Sağ Tık Menüsü:**
  - **Hedef Monitör Seçimi:** Bağlı fiziksel monitörleri (`Index 0`, `Index 1`) o anki kaynak durumuyla (`Şu an: DP` / `HDMI`) listeler ve tek tıkla hedef monitörü değiştirip `appsettings.json`'a kaydeder.
  - **İzlenen Bluetooth Cihazı:** Otomatik klavye algılamayı kullanabilir veya eşleşmiş belirli bir Bluetooth cihazını seçebilirsiniz.
  - Manuel olarak `DisplayPort + Extend` veya `HDMI + Duplicate` modlarını tetikleyebilirsiniz.
  - **Ayarları Aç** ile `appsettings.json` dosyasını düzenleyebilirsiniz (kaydettiğiniz an yeniden başlatmaya gerek kalmadan ayarlar otomatik yüklenir).

### 2. Klasik Tek Seferlik Mod (`"BluetoothMode": 0`)
Sistem tepsisine yerleşmez; çalıştırıldığı an `MonitorIndex` numaralı monitörün kaynağını `DisplayPort ⇄ HDMI` arasında değiştirir, aktif kaynağa karşılık gelen ekran modunu uygular ve hemen kapanır.

## Yapılandırma (`appsettings.json`)

```json
{
  "BluetoothMode": 1,
  "BluetoothDeviceName": "",
  "MonitorIndex": 0,
  "DpInputCode": 15,
  "HdmiInputCode": 17,
  "SyncDisplayModeWithInput": true,
  "HdmiDisplayMode": "Duplicate",
  "DpDisplayMode": "Extend",
  "ModeSwitchDelayMs": 400,
  "BluetoothPollIntervalMs": 1500,
  "BluetoothDisconnectDelayMs": 1500
}
```

| Parametre | Varsayılan | Açıklama |
| :--- | :---: | :--- |
| `BluetoothMode` | `1` | `1` (`true`): Sistem tepsisinde Bluetooth dinleme modu. `0` (`false`): Tek seferlik geçiş yapıp kapanan klasik mod. |
| `BluetoothDeviceName` | `""` | Boş bırakılırsa tüm eşleşmiş Bluetooth klavyeleri otomatik izler. Belirli bir cihaz için adını yazabilir veya tepsi menüsünden seçebilirsiniz. |
| `MonitorIndex` | `0` | Kaynağı değiştirilecek fiziksel monitör indeksi (`0`, `1`, ...). Hem Bluetooth modunda hem klasik modda bu indeks kullanılır. |
| `DpInputCode` | `15` | DisplayPort VCP `0x60` kodu (`0x0F` = `15`). |
| `HdmiInputCode` | `17` | HDMI-1 VCP `0x60` kodu (`0x11` = `17`). |
| `SyncDisplayModeWithInput` | `true` | `true` ise aktif kaynağa göre ekran modunu zorlar; `false` ise klasik modda yalnızca ekran modunu toggle eder. |
| `HdmiDisplayMode` | `"Duplicate"` | HDMI kaynağındayken uygulanacak Windows ekran modu (`Duplicate`, `Extend`, `Internal`, `External`). |
| `DpDisplayMode` | `"Extend"` | DisplayPort kaynağındayken uygulanacak Windows ekran modu (`Duplicate`, `Extend`, `Internal`, `External`). |
| `ModeSwitchDelayMs` | `400` | DDC/CI kaynak geçişi ile topoloji değişimi arasındaki bekleme süresi (ms). |
| `BluetoothPollIntervalMs` | `1500` | Donanım bildirimlerine (`WM_DEVICECHANGE`) ek olarak bağlantı durumunu doğrulama periyodu (ms). |
| `BluetoothDisconnectDelayMs` | `1500` | Anlık sinyal dalgalanmalarında yanlış geçişi önlemek için kopma doğrulama bekleme süresi (ms). |

## Derleme ve Yayınlama (Publish)

```powershell
dotnet publish -c Release -r win-x64 --no-self-contained
```

Çıktı dosyaları `bin\Release\net11.0-windows\win-x64\publish\` klasöründe oluşturulur.
