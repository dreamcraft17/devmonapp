// Device Monitor Status (macOS) — tampilan status untuk staff. SwiftUI, tanpa dependensi.
// Membaca latest.json yang ditulis agent. Hanya-baca: tidak mengubah apa pun di perangkat.
import SwiftUI
import AppKit
import CoreWLAN
import CoreLocation

// MARK: - Design tokens (grid 8pt, warna dari logo: ungu #6B2FD9)
enum T {
    static let brand = Color(red: 0.42, green: 0.18, blue: 0.85)
    static let ok = Color(nsColor: NSColor(name: nil) { $0.isDark ? NSColor(red: 0.30, green: 0.80, blue: 0.50, alpha: 1) : NSColor(red: 0.07, green: 0.50, blue: 0.27, alpha: 1) })
    static let warn = Color(nsColor: NSColor(name: nil) { $0.isDark ? NSColor(red: 1.0, green: 0.70, blue: 0.25, alpha: 1) : NSColor(red: 0.70, green: 0.38, blue: 0.0, alpha: 1) })
    static let bad = Color(nsColor: NSColor(name: nil) { $0.isDark ? NSColor(red: 1.0, green: 0.45, blue: 0.45, alpha: 1) : NSColor(red: 0.75, green: 0.12, blue: 0.12, alpha: 1) })
    static let card = Color(nsColor: .controlBackgroundColor)
    static let bg = Color(nsColor: .windowBackgroundColor)
    static let line = Color(nsColor: .separatorColor)
    static let r: CGFloat = 12
}
extension NSAppearance { var isDark: Bool { bestMatch(from: [.darkAqua, .aqua]) == .darkAqua } }

// MARK: - Model
struct ServerStatus: Decodable {
    let configured: Bool
    let ok: Bool
    let error: String?
    let lastSuccessUtc: String?
    let checkedUtc: String?
}

struct Snapshot: Decodable {
    struct Mem: Decodable { let totalMb: Int64; let freeMb: Int64 }
    struct Disk: Decodable { let name: String; let totalGb: Int64; let freeGb: Int64 }
    struct Batt: Decodable { let chargePercent: Int?; let onAcPower: Bool? }
    struct Net: Decodable { let name: String?; let type: String? }
    struct Loc: Decodable { let publicIp: String?; let city: String?; let region: String?; let country: String? }
    struct Sec: Decodable { let diskEncryptionOn: Bool?; let firewallEnabled: Bool?; let sipEnabled: Bool?; let gatekeeperEnabled: Bool? }
    let machineName: String?, loggedInUser: String?, model: String?, serialNumber: String?, osDescription: String?
    let agentVersion: String?, collectedAt: String?
    let uptimeSeconds: Int64?, cpuPercent: Double?
    let location: Loc?, memory: Mem?, disks: [Disk]?, battery: Batt?, network: [Net]?, security: Sec?
}

final class Store: ObservableObject {
    @Published var snap: Snapshot?
    @Published var error: String?
    @Published var ssid: String?
    @Published var server: ServerStatus?
    private var timer: Timer?
    let loc = Loc()

    static var dataDir: String {
        ProcessInfo.processInfo.environment["DEVICEMONITOR_DATA_DIR"] ?? "/Library/Application Support/DeviceMonitor"
    }
    init() {
        load(); loc.onChange = { [weak self] in self?.refreshSSID() }; loc.start(); refreshSSID()
        timer = Timer.scheduledTimer(withTimeInterval: 15, repeats: true) { [weak self] _ in self?.load(); self?.refreshSSID() }
    }
    func load() {
        let sUrl = URL(fileURLWithPath: Store.dataDir).appendingPathComponent("server-status.json")
        server = (try? Data(contentsOf: sUrl)).flatMap { try? JSONDecoder().decode(ServerStatus.self, from: $0) }
        let url = URL(fileURLWithPath: Store.dataDir).appendingPathComponent("latest.json")
        guard let data = try? Data(contentsOf: url) else { snap = nil; error = "missing"; return }
        do { snap = try JSONDecoder().decode(Snapshot.self, from: data); error = nil }
        catch let e { _ = e; snap = nil; self.error = "unreadable" }
    }
    func refreshSSID() { ssid = CWWiFiClient.shared().interface()?.ssid() }
}

final class Loc: NSObject, CLLocationManagerDelegate {
    // Nama Wi-Fi dilindungi macOS: perlu izin Lokasi dari pengguna (hanya dibaca lokal, tidak dikirim ke mana pun)
    let mgr = CLLocationManager(); var onChange: () -> Void = {}
    override init() { super.init(); mgr.delegate = self }
    func start() { if mgr.authorizationStatus == .notDetermined { mgr.requestWhenInUseAuthorization() } }
    func locationManagerDidChangeAuthorization(_ m: CLLocationManager) { onChange() }
}

// MARK: - Helpers
func serverText(_ st: ServerStatus?) -> String {
    guard let st else { return "Menunggu pengiriman pertama…" }
    if !st.configured { return "Belum diatur (data hanya di laptop ini)" }
    if st.ok { return "Terhubung · terkirim " + fmtDate(st.lastSuccessUtc).text }
    let last = st.lastSuccessUtc == nil ? "" : " · terakhir terkirim " + fmtDate(st.lastSuccessUtc).text
    return "Tidak tersambung: " + (st.error ?? "gagal") + last
}

func fmtDate(_ s: String?) -> (text: String, stale: Bool) {
    guard let s else { return ("-", false) }
    let f = ISO8601DateFormatter(); f.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
    let f2 = ISO8601DateFormatter()
    // Fraksi detik dari .NET bisa 7 digit; potong ke 3 digit agar terbaca
    let trimmed = s.replacingOccurrences(of: #"(\.\d{3})\d+"#, with: "$1", options: .regularExpression)
    guard let d = f.date(from: trimmed) ?? f2.date(from: s) else { return (s, false) }
    let rel = RelativeDateTimeFormatter(); rel.locale = Locale(identifier: "id_ID"); rel.unitsStyle = .full
    return (rel.localizedString(for: d, relativeTo: Date()), Date().timeIntervalSince(d) > 3600)
}
func fmtUptime(_ sec: Int64?) -> String {
    guard let sec else { return "-" }
    let d = sec / 86400, h = (sec % 86400) / 3600, m = (sec % 3600) / 60
    if d > 0 { return "\(d) hari \(h) jam" }
    if h > 0 { return "\(h) jam \(m) menit" }
    return "\(m) menit"
}
func fmtSize(mb: Int64) -> String { mb >= 1024 ? String(format: "%.1f GB", Double(mb) / 1024) : "\(mb) MB" }
func netType(_ t: String?) -> String {
    switch t { case "Wireless80211": return "Wi-Fi"; case "Ethernet": return "Ethernet"; default: return t ?? "-" }
}

// MARK: - Components
struct Card<Content: View>: View {
    let title: String; let icon: String; @ViewBuilder var content: Content
    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Label(title, systemImage: icon).font(.headline).foregroundStyle(.primary)
            content
        }
        .padding(16)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(T.card, in: RoundedRectangle(cornerRadius: T.r))
        .overlay(RoundedRectangle(cornerRadius: T.r).stroke(T.line, lineWidth: 1))
    }
}

struct InfoRow: View {
    let k: String; let v: String
    var body: some View {
        HStack(alignment: .firstTextBaseline) {
            Text(k).foregroundStyle(.secondary)
            Spacer(minLength: 16)
            Text(v).multilineTextAlignment(.trailing).textSelection(.enabled)
        }.font(.callout)
    }
}

struct Meter: View {
    let label: String; let detail: String; let value: Double  // 0...1
    var invert = false  // true: nilai tinggi = baik (baterai)
    var color: Color {
        let bad = invert ? value < 0.15 : value > 0.9, warn = invert ? value < 0.3 : value > 0.75
        return bad ? T.bad : warn ? T.warn : T.brand
    }
    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack { Text(label).font(.callout); Spacer(); Text(detail).font(.callout).foregroundStyle(.secondary) }
            GeometryReader { g in
                ZStack(alignment: .leading) {
                    Capsule().fill(Color.primary.opacity(0.08))
                    Capsule().fill(color).frame(width: max(8, g.size.width * min(max(value, 0), 1)))
                }
            }.frame(height: 8)
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("\(label): \(detail)")
    }
}

enum Level { case ok, warn, bad
    var color: Color { self == .ok ? T.ok : self == .warn ? T.warn : T.bad }
    var icon: String { self == .ok ? "checkmark.circle.fill" : self == .warn ? "exclamationmark.triangle.fill" : "xmark.octagon.fill" }
}

struct SecRow: View {
    let name: String; let hint: String; let on: Bool?
    var level: Level { on == true ? .ok : on == false ? .warn : .ok }
    var status: String { on == true ? "Aktif" : on == false ? "Nonaktif" : "Tidak diketahui" }
    var body: some View {
        HStack(spacing: 12) {
            Image(systemName: on == nil ? "questionmark.circle.fill" : level.icon)
                .foregroundStyle(on == nil ? Color.secondary : level.color).font(.title3).frame(width: 24)
            VStack(alignment: .leading, spacing: 2) {
                Text(name).font(.callout.weight(.medium))
                Text(on == false ? hint : "").font(.caption).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true).opacity(on == false ? 1 : 0).frame(height: on == false ? nil : 0)
            }
            Spacer()
            Text(status).font(.caption.weight(.semibold))
                .padding(.horizontal, 10).padding(.vertical, 4)
                .foregroundStyle(on == nil ? Color.secondary : level.color)
                .background((on == nil ? Color.gray : level.color).opacity(0.14), in: Capsule())
        }
        .accessibilityElement(children: .combine)
    }
}

// MARK: - Layar utama
struct ContentView: View {
    @ObservedObject var store: Store
    
    var issues: [String] {
        guard let s = store.snap?.security else { return [] }
        var r: [String] = []
        if s.diskEncryptionOn == false { r.append("FileVault") }
        if s.firewallEnabled == false { r.append("Firewall") }
        if s.sipEnabled == false { r.append("SIP") }
        if s.gatekeeperEnabled == false { r.append("Gatekeeper") }
        return r
    }

    var body: some View {
        VStack(spacing: 0) {
            ScrollView {
                VStack(spacing: 16) {
                    header
                    if let s = store.snap { details(s) } else { empty }
                }.padding(24)
            }
            Divider()
            footer
        }
        .frame(minWidth: 480, idealWidth: 520, minHeight: 560, idealHeight: 720)
        .background(T.bg)
    }

    var header: some View {
        HStack(spacing: 16) {
            Image(nsImage: NSApp.applicationIconImage).resizable().frame(width: 56, height: 56)
            VStack(alignment: .leading, spacing: 4) {
                Text(store.snap?.machineName ?? "Device Monitor").font(.title2.bold())
                if let s = store.snap {
                    let d = fmtDate(s.collectedAt)
                    Text("Data diperbarui \(d.text)").font(.callout).foregroundStyle(d.stale ? T.warn : .secondary)
                } else { Text("Status perangkat").font(.callout).foregroundStyle(.secondary) }
            }
            Spacer()
        }
    }

    var banner: some View {
        let lvl: Level = issues.isEmpty ? .ok : .warn
        return HStack(spacing: 12) {
            Image(systemName: lvl.icon).font(.title).foregroundStyle(lvl.color)
            VStack(alignment: .leading, spacing: 2) {
                Text(issues.isEmpty ? "Perangkat Anda dalam kondisi baik" : "\(issues.count) pengaturan keamanan perlu diaktifkan")
                    .font(.headline)
                Text(issues.isEmpty ? "Semua pengaturan keamanan aktif." : "Belum aktif: \(issues.joined(separator: ", ")). Hubungi tim IT bila perlu bantuan.")
                    .font(.callout).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
            Spacer(minLength: 0)
        }
        .padding(16)
        .background(lvl.color.opacity(0.12), in: RoundedRectangle(cornerRadius: T.r))
        .overlay(RoundedRectangle(cornerRadius: T.r).stroke(lvl.color.opacity(0.35), lineWidth: 1))
    }

    func details(_ s: Snapshot) -> some View {
        VStack(spacing: 16) {
            banner
            Card(title: "Perangkat", icon: "laptopcomputer") {
                InfoRow(k: "Model", v: s.model ?? "-")
                InfoRow(k: "Nomor seri", v: s.serialNumber ?? "-")
                InfoRow(k: "Sistem operasi", v: s.osDescription ?? "-")
                InfoRow(k: "Pengguna login", v: s.loggedInUser ?? "-")
                if let n = s.network?.first { InfoRow(k: "Jaringan", v: n.type == "Wireless80211" ? (store.ssid ?? "Wi-Fi") : netType(n.type)) }
                if let l = s.location {
                    InfoRow(k: "Perkiraan lokasi", v: [l.city, l.region, l.country].compactMap { $0 }.joined(separator: ", "))
                    InfoRow(k: "IP publik", v: l.publicIp ?? "-")
                }
                InfoRow(k: "Menyala selama", v: fmtUptime(s.uptimeSeconds))
                InfoRow(k: "Server IT", v: serverText(store.server))
            }
            Card(title: "Kinerja", icon: "gauge.with.dots.needle.50percent") {
                if let c = s.cpuPercent { Meter(label: "CPU", detail: "\(Int(c.rounded()))%", value: c / 100) }
                if let m = s.memory, m.totalMb > 0 {
                    let used = m.totalMb - m.freeMb
                    Meter(label: "Memori (RAM)", detail: "\(fmtSize(mb: used)) terpakai dari \(fmtSize(mb: m.totalMb))", value: Double(used) / Double(m.totalMb))
                }
                ForEach(s.disks ?? [], id: \.name) { d in
                    if d.totalGb > 0 {
                        Meter(label: "Penyimpanan", detail: "\(d.freeGb) GB kosong dari \(d.totalGb) GB", value: Double(d.totalGb - d.freeGb) / Double(d.totalGb))
                    }
                }
                if let b = s.battery, let p = b.chargePercent {
                    Meter(label: b.onAcPower == true ? "Baterai (mengisi daya)" : "Baterai", detail: "\(p)%", value: Double(p) / 100, invert: true)
                }
            }
            Card(title: "Keamanan", icon: "lock.shield") {
                let sec = s.security
                SecRow(name: "Enkripsi disk (FileVault)", hint: "Aktifkan di Pengaturan Sistem › Privasi & Keamanan › FileVault.", on: sec?.diskEncryptionOn)
                SecRow(name: "Firewall", hint: "Aktifkan di Pengaturan Sistem › Jaringan › Firewall.", on: sec?.firewallEnabled)
                SecRow(name: "System Integrity Protection", hint: "Hubungi tim IT.", on: sec?.sipEnabled)
                SecRow(name: "Gatekeeper", hint: "Hubungi tim IT.", on: sec?.gatekeeperEnabled)
            }
        }
    }

    var empty: some View {
        VStack(spacing: 12) {
            Image(systemName: "hourglass").font(.largeTitle).foregroundStyle(.secondary)
            Text(store.error == "unreadable" ? "Data belum bisa dibaca" : "Belum ada data").font(.headline)
            Text("Agent Device Monitor mengumpulkan data setiap beberapa menit. Tunggu sebentar lalu tekan Muat ulang. Jika tetap kosong, hubungi tim IT.")
                .font(.callout).foregroundStyle(.secondary).multilineTextAlignment(.center)
        }.padding(32).frame(maxWidth: .infinity)
    }

    var footer: some View {
        HStack {
            Text("Internal Device Monitor - IT Department").font(.caption).foregroundStyle(.secondary)
            Spacer()
            Button { store.load() } label: { Label("Muat ulang", systemImage: "arrow.clockwise") }
                .keyboardShortcut("r")
            Button("Tutup") { NSApp.terminate(nil) }.keyboardShortcut(.defaultAction)
        }
        .controlSize(.large).padding(.horizontal, 24).padding(.vertical, 12)
    }
}

// MARK: - App
final class Delegate: NSObject, NSApplicationDelegate {
    func applicationShouldTerminateAfterLastWindowClosed(_ app: NSApplication) -> Bool { true }
}

@main struct StatusApp: App {
    @NSApplicationDelegateAdaptor(Delegate.self) var delegate
    @StateObject private var store = Store()
    var body: some Scene {
        WindowGroup("Device Monitor") {
            ContentView(store: store).onAppear { NSApp.activate(ignoringOtherApps: true) }
        }
        .windowResizability(.contentMinSize)
        .commands { CommandGroup(replacing: .newItem) {} }
    }
}
