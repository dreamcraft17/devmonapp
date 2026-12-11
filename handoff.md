# Handoff — Device Monitor

## Tujuan
Internal Device Monitor: server `/Users/nazwa/code/devmon-serv` (Vercel + Supabase, prod `https://devmonitor-five.vercel.app`) + agent/app di `/Users/nazwa/code/device-monitor` (.NET agent, Tray WinForms, Setup.exe, Swift Mac status/notifier/admin). User bahasa Indonesia santai, balas santai.

## Sudah selesai
- Fitur "lihat layar" selesai dibangun (belum teruji end-to-end):
  - Server: tabel `screen_sessions`, `api/screen.ts` (admin start/stop, sesi 5 mnt, topik acak `screen-<token>`), `/api/inbox` kini membawa `screen`. Commit `6f1adb0`, sudah push + deploy prod.
  - Dashboard: tombol "Lihat layar" (penampil via websocket Realtime), link "Buka di Google Maps" di detail, popup marker, riwayat lokasi.
  - Agent: `MessageRelay.ApplyScreen` tulis/hapus `screen.json`. Windows: `src/DeviceMonitor.Tray/ScreenShare.cs` (banner merah + tombol Hentikan, capture JPEG tiap 2,5 dtk). Mac: `ScreenShare` di `Notifier.swift` (perlu izin Screen Recording).
  - `PolicyText.cs` dan `scripts/mac/welcome.txt` diperbarui (menyebut lihat layar atas permintaan IT, banner, maks 5 mnt).
- Installer dibuild ulang 14:41: `dist/DeviceMonitor-Setup.exe`, `DeviceMonitor-Mac.pkg`, `DeviceMonitor-Admin.zip`.

## Keputusan penting
- Frame tidak lewat Vercel: perangkat → Supabase Realtime REST broadcast → browser admin. Topik acak per sesi, hanya admin & perangkat tahu. Tidak ada mode diam-diam: tanpa banner tidak ada capture.
- Staff boleh menekan "Hentikan" (diingat per sesi di memori Tray/Notifier).

## Status sekarang
- `device-monitor` BELUM di-commit (dist/* berisi API key, jangan di-commit). Windows (Tray, overlay, StatusForm) belum pernah dijalankan; Mac capture belum diuji (user di Mac).
- Build script: `/private/tmp/claude-501/s/590933692470/scratchpad/build-all.sh` (butuh `~/.dotnet` di PATH). Sesudah build hapus `dist/payload dist/setup dist/mac`; jangan `rm -rf dist`.

## Belum selesai / langkah berikutnya
1. Uji: install pkg Mac, beri izin Screen Recording, klik "Lihat layar" di dashboard, cek banner + frame. Cek ukuran frame < 250 KB (batas Realtime).
2. Uji di Windows: `C:\ProgramData\DeviceMonitor\screen.json` muncul saat sesi; banner tampil.
3. Debug overlay pesan Windows (dugaan: laptop masih install lama).
4. Commit device-monitor (tanpa dist/*), tambah `dist/*.exe|pkg|zip` ke `.gitignore`.

## Catatan
- Pengingat: rotate secret key Supabase (`sb_secret_…` pernah dipaste), reset password DB, ganti password admin lemah.
- Mac bare binary (LaunchAgent) untuk izin Screen Recording bisa rewel; kalau prompt tak muncul, tambahkan manual di System Settings.
- Commit harus diakhiri `Co-Authored-By: Claude Sonnet 5.5 <noreply@anthropic.com>`. Jangan pindah ke Opus tanpa konfirmasi.
