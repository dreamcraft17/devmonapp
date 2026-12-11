# Device Monitor (v0.1, pilot)

Agent Windows dan macOS untuk memantau **kesehatan** laptop kantor. .NET 8 / C#.

| Komponen | Jenis | Fungsi |
|---|---|---|
| `DeviceMonitor.Agent` | Windows Service (LocalSystem) | Kumpulkan snapshot tiap 5 menit → `C:\ProgramData\DeviceMonitor`; opsional kirim ke server via HTTPS |
| `DeviceMonitor.Tray` | WinForms tray app (Windows) | Staff bisa lihat data apa saja yang terkumpul + kebijakan transparansi |
| `DeviceMonitor.Core` | Library | Model & path bersama |

## Yang dikumpulkan
Nama perangkat, merek/model, nomor seri, versi Windows, akun login, CPU, RAM, disk, baterai, jaringan aktif, perkiraan lokasi (dari IP publik, setingkat kota; matikan dengan `Agent:CollectLocation=false`), status Defender & BitLocker, uptime.

## Sengaja TIDAK dikumpulkan
Keystroke, screenshot, kamera/mic, riwayat browsing, isi file/email/chat, daftar aplikasi/jendela aktif. Jangan tambahkan tanpa keputusan kebijakan dan persetujuan tertulis staff.

## Build & pasang
```bash
./scripts/publish.sh            # hasil: dist/DeviceMonitor-Setup.exe (satu file, self-contained)
```
Bagikan `DeviceMonitor-Setup.exe` ke staff. Double-click -> setuju -> Pasang (minta hak Administrator).

Rollout massal / silent (CMD Administrator, atau GPO/Intune):
```
DeviceMonitor-Setup.exe /S /ServerUrl=https://host/api/snapshots /ApiKey=KEY /Interval=300
```
Log silent: `%TEMP%\DeviceMonitor-setup.log`. Hapus: Settings > Apps > Device Monitor, atau `DeviceMonitor-Setup.exe /uninstall` (tambah `/S` agar silent).

## macOS
```bash
./scripts/publish-mac.sh        # hasil: dist/DeviceMonitor-Mac.pkg (Apple Silicon + Intel, harus dibuild di Mac)
```
Staff: double-click `.pkg` -> baca informasi -> Install (minta password admin). Agent berjalan sebagai LaunchDaemon (`id.devicemonitor.agent`, root).
Staff bisa melihat data lewat aplikasi **Device Monitor Status** di /Applications, atau `/usr/local/devicemonitor/DeviceMonitor.Agent status`.
Data: `/Library/Application Support/DeviceMonitor`. Server/API key: buat `config.json` di folder itu (`{"Agent":{"ServerUrl":"https://...","ApiKey":"..."}}`) lalu `sudo launchctl kickstart -k system/id.devicemonitor.agent`.
Silent/MDM: `sudo installer -pkg DeviceMonitor-Mac.pkg -target /`. Hapus: `sudo /usr/local/devicemonitor/uninstall.sh`.
Pkg belum ditandatangani/notarize: Gatekeeper meminta klik kanan > Open saat pertama kali. Untuk menghilangkannya perlu Apple Developer ID.

## Kontrak ke server (v0.1)
`POST {ServerUrl}` · header `X-Api-Key` · body JSON = satu `DeviceSnapshot` (lihat `Core/Models.cs`, camelCase). 2xx = diterima; selain itu snapshot tetap di antrean (`outbox`, maks 500) dan dicoba lagi. Server belum dibuat (fase 2).

## Sebelum rollout ke staff
1. Beri tahu staff secara tertulis (apa yang dikumpulkan, tujuan, siapa yang bisa lihat, berapa lama disimpan). Teks di tray: `PolicyText` di `Tray/Program.cs`.
2. Konfirmasi dasar hukum & retensi (UU PDP) dengan HR/legal. Nomor seri, nama akun, dan MAC termasuk data pribadi/identifier.
3. Pilot di 3–5 laptop IT dulu.
# devmonapp
