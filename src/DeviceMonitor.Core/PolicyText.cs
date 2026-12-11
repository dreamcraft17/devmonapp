namespace DeviceMonitor.Core;

public static class PolicyText
{
    public static string Body => OperatingSystem.IsMacOS() ? Mac : Windows;

    private const string Windows =
@"Aplikasi ini memantau KESEHATAN perangkat kantor milik perusahaan.

Yang dikumpulkan:
• Nama perangkat, merek/model, nomor seri, versi Windows
• Nama akun Windows yang sedang login
• Pemakaian CPU, RAM, ruang disk, kondisi baterai, lama menyala
• Adaptor jaringan aktif (nama & alamat MAC)
• Perkiraan lokasi perangkat (dari alamat IP publik, setingkat kota; bukan GPS) untuk pengamanan aset perusahaan
• Status keamanan: Windows Defender, BitLocker

Yang TIDAK dikumpulkan:
• Ketikan keyboard, kamera/mikrofon, rekaman/arsip layar
• Riwayat browsing, isi file, email, atau chat
• Daftar aplikasi/jendela yang sedang dibuka

Yang HANYA terjadi bila tim IT meminta (dan selalu terlihat oleh Anda):
• Tim IT dapat melihat layar Anda secara langsung (live) untuk membantu masalah atau pemeriksaan. Selama itu muncul banner merah ""IT sedang melihat layar Anda"" di bagian atas layar; Anda bisa menekan ""Hentikan"" kapan saja. Sesi berhenti otomatis maksimal 5 menit dan gambar tidak disimpan.

Data tersimpan di C:\ProgramData\DeviceMonitor dan dapat Anda lihat lewat menu ""Lihat status perangkat"".
Pertanyaan: hubungi tim IT.";

    private const string Mac =
@"Aplikasi ini memantau KESEHATAN perangkat kantor milik perusahaan.

Yang dikumpulkan:
• Nama perangkat, model, nomor seri, versi macOS
• Nama akun macOS yang sedang login
• Pemakaian CPU, RAM, ruang disk, kondisi baterai, lama menyala
• Adaptor jaringan aktif (nama & alamat MAC)
• Perkiraan lokasi perangkat (dari alamat IP publik, setingkat kota; bukan GPS) untuk pengamanan aset perusahaan
• Status keamanan: FileVault, Firewall, SIP, Gatekeeper

Yang TIDAK dikumpulkan:
• Ketikan keyboard, kamera/mikrofon, rekaman/arsip layar
• Riwayat browsing, isi file, email, atau chat
• Daftar aplikasi/jendela yang sedang dibuka

Yang HANYA terjadi bila tim IT meminta (dan selalu terlihat oleh Anda):
• Tim IT dapat melihat layar Anda secara langsung (live) untuk membantu masalah atau pemeriksaan. Selama itu muncul banner merah ""IT sedang melihat layar Anda"" di bagian atas layar; Anda bisa menekan ""Hentikan"" kapan saja. Sesi berhenti otomatis maksimal 5 menit dan gambar tidak disimpan.

Data tersimpan di /Library/Application Support/DeviceMonitor dan dapat Anda lihat kapan saja lewat aplikasi ""Device Monitor Status"" di folder Applications.
Pertanyaan: hubungi tim IT.";
}
