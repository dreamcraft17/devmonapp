// Device Monitor — app Mac untuk IT admin. Terhubung ke DeviceMonitor.Server (HTTP Basic) dan menampilkan
// daftar perangkat, status keamanan, serta peta + riwayat lokasi. Hanya-baca: tidak mengubah apa pun di server.
import SwiftUI
import MapKit
import Security

// MARK: - Model (camelCase dari server)

struct Mem: Decodable { let totalMb: Int64; let freeMb: Int64 }
struct Disk: Decodable { let name: String; let totalGb: Int64; let freeGb: Int64 }
struct Batt: Decodable { let chargePercent: Int?; let onAcPower: Bool? }
struct Net: Decodable { let name: String; let type: String; let macAddress: String? }
struct Sec: Decodable {
    let defenderEnabled: Bool?; let diskEncryptionOn: Bool?; let firewallEnabled: Bool?
    let sipEnabled: Bool?; let gatekeeperEnabled: Bool?
}
struct SnapLoc: Decodable { let publicIp: String?; let city: String?; let region: String?; let country: String?; let isp: String? }
struct Snap: Decodable {
    let deviceId: String; let machineName: String; let loggedInUser: String?
    let manufacturer: String?; let model: String?; let serialNumber: String?
    let osDescription: String; let agentVersion: String
    let uptimeSeconds: Int64?; let cpuPercent: Double?
    let memory: Mem?; let disks: [Disk]?; let battery: Batt?; let network: [Net]?
    let security: Sec?; let location: SnapLoc?
    let appsToday: [String]?
}
struct DeviceRow: Decodable, Identifiable {
    let snapshot: Snap; let lastSeen: String; let offline: Bool
    var id: String { snapshot.deviceId }
    var seenDate: Date? { parseDate(lastSeen) }
    var isMac: Bool { snapshot.osDescription.lowercased().contains("mac") || snapshot.osDescription.lowercased().contains("darwin") }
    var atRisk: Bool { snapshot.security?.diskEncryptionOn == false || snapshot.security?.firewallEnabled == false }
}
struct LocPoint: Decodable, Identifiable {
    let collectedAt: String; let publicIp: String?; let city: String?; let region: String?; let country: String?
    let lat: Double; let lon: Double
    var id: String { collectedAt }
    var date: Date? { parseDate(collectedAt) }
    var coord: CLLocationCoordinate2D { CLLocationCoordinate2D(latitude: lat, longitude: lon) }
    var label: String { [city, region, country].compactMap { $0 }.filter { !$0.isEmpty }.joined(separator: ", ") }
}

/// Server mengirim pecahan detik 7 digit; buang saja supaya ISO8601DateFormatter bisa membacanya.
func parseDate(_ s: String) -> Date? {
    let cleaned = s.replacingOccurrences(of: #"\.\d+"#, with: "", options: .regularExpression)
    return ISO8601DateFormatter().date(from: cleaned)
}

// MARK: - Keychain (password admin)

enum Keychain {
    static let service = "id.devicemonitor.admin"
    static func set(_ value: String, key: String) {
        let q: [String: Any] = [kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: service, kSecAttrAccount as String: key]
        SecItemDelete(q as CFDictionary)
        var add = q; add[kSecValueData as String] = Data(value.utf8)
        SecItemAdd(add as CFDictionary, nil)
    }
    static func get(_ key: String) -> String? {
        let q: [String: Any] = [kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: service,
                                kSecAttrAccount as String: key, kSecReturnData as String: true, kSecMatchLimit as String: kSecMatchLimitOne]
        var out: AnyObject?
        guard SecItemCopyMatching(q as CFDictionary, &out) == errSecSuccess, let d = out as? Data else { return nil }
        return String(data: d, encoding: .utf8)
    }
    static func delete(_ key: String) {
        let q: [String: Any] = [kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: service, kSecAttrAccount as String: key]
        SecItemDelete(q as CFDictionary)
    }
}

// MARK: - Klien server

struct APIError: LocalizedError { let message: String; var errorDescription: String? { message } }

@MainActor
final class Client: ObservableObject {
    @Published var devices: [DeviceRow] = []
    @Published var error: String?
    @Published var loading = false
    @Published var configured = false
    @Published var lastRefresh: Date?

    private let session: URLSession = {
        let c = URLSessionConfiguration.ephemeral
        c.timeoutIntervalForRequest = 15
        return URLSession(configuration: c)
    }()

    var baseURL: String { UserDefaults.standard.string(forKey: "serverURL") ?? "https://devmonitor-five.vercel.app" }
    var user: String { UserDefaults.standard.string(forKey: "adminUser") ?? "admin@entropi.id" }

    init() { configured = !baseURL.isEmpty && Keychain.get("password") != nil }

    static func normalize(_ raw: String) -> String {
        var s = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        if !s.contains("://") { s = "https://" + s }
        while s.hasSuffix("/") { s.removeLast() }
        if s.hasSuffix("/api/snapshots") { s.removeLast("/api/snapshots".count) }
        return s
    }

    private func fetch(base: String, user: String, pass: String, path: String) async throws -> Data {
        guard let url = URL(string: base + path) else { throw APIError(message: "Alamat server tidak valid") }
        var req = URLRequest(url: url)
        let token = Data("\(user):\(pass)".utf8).base64EncodedString()
        req.setValue("Basic \(token)", forHTTPHeaderField: "Authorization")
        let (data, resp): (Data, URLResponse)
        do { (data, resp) = try await session.data(for: req) }
        catch { throw APIError(message: "Server tidak terjangkau: \(error.localizedDescription)") }
        guard let http = resp as? HTTPURLResponse else { throw APIError(message: "Respons tidak valid") }
        if http.statusCode == 401 { throw APIError(message: "Login ditolak (user/password salah)") }
        guard http.statusCode == 200 else { throw APIError(message: "Server membalas HTTP \(http.statusCode)") }
        return data
    }

    /// Uji koneksi lalu simpan. Mengembalikan pesan error, atau nil bila berhasil.
    func signIn(url: String, user: String, password: String) async -> String? {
        let base = Client.normalize(url)
        do {
            let data = try await fetch(base: base, user: user, pass: password, path: "/api/devices")
            devices = try JSONDecoder().decode([DeviceRow].self, from: data)
        } catch { return error.localizedDescription }
        UserDefaults.standard.set(base, forKey: "serverURL")
        UserDefaults.standard.set(user, forKey: "adminUser")
        Keychain.set(password, key: "password")
        lastRefresh = Date()
        configured = true
        return nil
    }

    func signOut() {
        Keychain.delete("password")
        devices = []
        configured = false
    }

    private func get(_ path: String) async throws -> Data {
        try await fetch(base: baseURL, user: user, pass: Keychain.get("password") ?? "", path: path)
    }

    func refresh() async {
        guard configured else { return }
        loading = true
        defer { loading = false }
        do {
            devices = try JSONDecoder().decode([DeviceRow].self, from: try await get("/api/devices"))
            error = nil
            lastRefresh = Date()
        } catch { self.error = error.localizedDescription }
    }

    func locations(for id: String) async -> [LocPoint] {
        let enc = id.addingPercentEncoding(withAllowedCharacters: .urlPathAllowed) ?? id
        do { return try JSONDecoder().decode([LocPoint].self, from: try await get("/api/devices/\(enc)/locations")) }
        catch { return [] }
    }
}

// MARK: - App

@main
struct AdminApp: App {
    @StateObject private var client = Client()
    var body: some Scene {
        WindowGroup {
            Group {
                if client.configured { MainView() } else { LoginView() }
            }
            .environmentObject(client)
            .frame(minWidth: 980, minHeight: 600)
        }
        .defaultSize(width: 1180, height: 740)
    }
}

// MARK: - Login

struct LoginView: View {
    @EnvironmentObject var client: Client
    @State private var url = UserDefaults.standard.string(forKey: "serverURL") ?? "https://devmonitor-five.vercel.app"
    @State private var user = UserDefaults.standard.string(forKey: "adminUser") ?? "admin@entropi.id"
    @State private var password = ""
    @State private var busy = false
    @State private var message: String?

    var body: some View {
        VStack(spacing: 18) {
            Image(systemName: "laptopcomputer.and.iphone").font(.system(size: 42)).foregroundStyle(.tint)
            Text("Device Monitor — IT Admin").font(.title2.bold())
            Text("Masuk ke server monitoring").foregroundStyle(.secondary)
            VStack(spacing: 10) {
                TextField("Alamat server (https://monitor.perusahaan.com)", text: $url).textFieldStyle(.roundedBorder)
                TextField("User", text: $user).textFieldStyle(.roundedBorder)
                SecureField("Password", text: $password).textFieldStyle(.roundedBorder)
                    .onSubmit { Task { await connect() } }
            }
            .frame(width: 360)
            if let m = message { Text(m).foregroundStyle(.red).font(.callout).multilineTextAlignment(.center).frame(width: 360) }
            Button { Task { await connect() } } label: {
                if busy { ProgressView().controlSize(.small) } else { Text("Masuk").frame(width: 120) }
            }
            .buttonStyle(.borderedProminent).controlSize(.large)
            .disabled(busy || url.isEmpty || password.isEmpty)
            .keyboardShortcut(.defaultAction)
            Text("Password disimpan di Keychain Mac ini.").font(.caption).foregroundStyle(.tertiary)
        }
        .padding(40)
    }

    private func connect() async {
        busy = true; message = nil
        message = await client.signIn(url: url, user: user, password: password)
        busy = false
    }
}

// MARK: - Layar utama

enum Filter: String, CaseIterable, Identifiable {
    case all = "Semua", offline = "Offline", risk = "Perlu perhatian"
    var id: String { rawValue }
}

struct MainView: View {
    @EnvironmentObject var client: Client
    @State private var selection: String?
    @State private var search = ""
    @State private var filter: Filter = .all
    private let timer = Timer.publish(every: 30, on: .main, in: .common).autoconnect()

    var filtered: [DeviceRow] {
        client.devices.filter { d in
            switch filter {
            case .all: break
            case .offline: if !d.offline { return false }
            case .risk: if !d.atRisk { return false }
            }
            if search.isEmpty { return true }
            let s = d.snapshot
            return [s.machineName, s.loggedInUser ?? "", s.serialNumber ?? "", s.model ?? ""]
                .contains { $0.localizedCaseInsensitiveContains(search) }
        }
    }

    var body: some View {
        NavigationSplitView {
            VStack(spacing: 0) {
                SummaryBar()
                Picker("", selection: $filter) { ForEach(Filter.allCases) { Text($0.rawValue).tag($0) } }
                    .pickerStyle(.segmented).labelsHidden().padding(.horizontal, 12).padding(.bottom, 8)
                List(filtered, selection: $selection) { d in DeviceRowView(d: d).tag(d.id) }
                    .overlay {
                        if filtered.isEmpty {
                            Text(client.devices.isEmpty ? "Belum ada perangkat yang melapor." : "Tidak ada yang cocok.")
                                .foregroundStyle(.secondary)
                        }
                    }
            }
            .searchable(text: $search, placement: .sidebar, prompt: "Cari nama, user, serial")
            .navigationSplitViewColumnWidth(min: 300, ideal: 340, max: 460)
        } detail: {
            if let id = selection, let d = client.devices.first(where: { $0.id == id }) {
                DeviceDetail(d: d)
            } else {
                Text("Pilih perangkat di sebelah kiri").foregroundStyle(.secondary)
            }
        }
        .navigationTitle("Device Monitor — IT Admin")
        .toolbar {
            ToolbarItem {
                Button { Task { await client.refresh() } } label: { Label("Muat ulang", systemImage: "arrow.clockwise") }
                    .keyboardShortcut("r").help("Muat ulang (⌘R)")
            }
            ToolbarItem {
                Button { client.signOut() } label: { Label("Keluar", systemImage: "rectangle.portrait.and.arrow.right") }
                    .help("Keluar dari server")
            }
        }
        .safeAreaInset(edge: .bottom) {
            HStack {
                if client.loading { ProgressView().controlSize(.small) }
                if let e = client.error { Text(e).foregroundStyle(.red) }
                else if let t = client.lastRefresh { Text("Diperbarui \(t.formatted(date: .omitted, time: .standard)) · \(client.baseURL)").foregroundStyle(.secondary) }
                Spacer()
                Text("Internal Device Monitor - IT Department").foregroundStyle(.tertiary)
            }
            .font(.caption).padding(.horizontal, 12).padding(.vertical, 5).background(.bar)
        }
        .task { await client.refresh() }
        .onReceive(timer) { _ in Task { await client.refresh() } }
    }
}

struct SummaryBar: View {
    @EnvironmentObject var client: Client
    var body: some View {
        let total = client.devices.count
        let off = client.devices.filter { $0.offline }.count
        let risk = client.devices.filter { $0.atRisk }.count
        HStack(spacing: 8) {
            Stat(n: total, label: "Perangkat", color: .primary)
            Stat(n: off, label: "Offline", color: off > 0 ? .orange : .secondary)
            Stat(n: risk, label: "Perhatian", color: risk > 0 ? .red : .secondary)
        }
        .padding(12)
    }
}

struct Stat: View {
    let n: Int; let label: String; let color: Color
    var body: some View {
        VStack(spacing: 2) {
            Text("\(n)").font(.title2.bold()).foregroundStyle(color)
            Text(label).font(.caption).foregroundStyle(.secondary)
        }
        .frame(maxWidth: .infinity).padding(.vertical, 8)
        .background(.quaternary.opacity(0.5), in: RoundedRectangle(cornerRadius: 8))
    }
}

struct DeviceRowView: View {
    let d: DeviceRow
    var body: some View {
        HStack(spacing: 10) {
            Image(systemName: d.isMac ? "laptopcomputer" : "pc").foregroundStyle(.secondary).frame(width: 22)
            VStack(alignment: .leading, spacing: 2) {
                Text(d.snapshot.machineName).fontWeight(.semibold)
                Text([d.snapshot.loggedInUser, relative(d.seenDate)].compactMap { $0 }.joined(separator: " · "))
                    .font(.caption).foregroundStyle(.secondary)
            }
            Spacer()
            if d.atRisk { Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(.red).help("Enkripsi disk atau firewall mati") }
            Circle().fill(d.offline ? Color.orange : Color.green).frame(width: 9, height: 9).help(d.offline ? "Offline" : "Online")
        }
        .padding(.vertical, 3)
    }
}

func relative(_ d: Date?) -> String {
    guard let d else { return "-" }
    let f = RelativeDateTimeFormatter()
    f.locale = Locale(identifier: "id_ID"); f.unitsStyle = .short
    return f.localizedString(for: d, relativeTo: Date())
}

// MARK: - Detail

struct Pill: View {
    let label: String; let value: Bool?
    var body: some View {
        let (bg, fg): (Color, Color) = value == true ? (.green, .green) : value == false ? (.red, .red) : (.gray, .gray)
        let mark = value == true ? "✓" : value == false ? "✗" : "?"
        Text("\(label) \(mark)").font(.caption.weight(.semibold)).foregroundStyle(fg)
            .padding(.horizontal, 9).padding(.vertical, 3).background(bg.opacity(0.15), in: Capsule())
    }
}

struct Card<Content: View>: View {
    let title: String; @ViewBuilder var content: Content
    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(title.uppercased()).font(.caption.weight(.semibold)).foregroundStyle(.secondary)
            content
        }
        .frame(maxWidth: .infinity, alignment: .leading).padding(14)
        .background(.quaternary.opacity(0.4), in: RoundedRectangle(cornerRadius: 10))
    }
}

struct KV: View {
    let k: String; let v: String?
    var body: some View {
        HStack(alignment: .top) {
            Text(k).foregroundStyle(.secondary).frame(width: 110, alignment: .leading)
            Text(v?.isEmpty == false ? v! : "-").textSelection(.enabled)
            Spacer(minLength: 0)
        }.font(.callout)
    }
}

func uptimeText(_ s: Int64?) -> String? {
    guard let s else { return nil }
    let d = s / 86400, h = (s % 86400) / 3600, m = (s % 3600) / 60
    return d > 0 ? "\(d) hari \(h) jam" : "\(h) jam \(m) mnt"
}

struct DeviceDetail: View {
    @EnvironmentObject var client: Client
    let d: DeviceRow
    @State private var locs: [LocPoint] = []
    @State private var camera: MapCameraPosition = .automatic

    var body: some View {
        let s = d.snapshot
        let sec = s.security
        ScrollView {
            VStack(alignment: .leading, spacing: 14) {
                HStack(alignment: .firstTextBaseline) {
                    Text(s.machineName).font(.title.bold())
                    if d.offline { Text("OFFLINE").font(.caption.bold()).padding(.horizontal, 8).padding(.vertical, 2)
                        .background(.orange.opacity(0.2), in: Capsule()).foregroundStyle(.orange) }
                    Spacer()
                    Text("Terakhir terlihat \(relative(d.seenDate))").foregroundStyle(.secondary)
                }
                HStack(spacing: 6) {
                    Pill(label: d.isMac ? "FileVault" : "BitLocker", value: sec?.diskEncryptionOn)
                    Pill(label: "Firewall", value: sec?.firewallEnabled)
                    if d.isMac {
                        Pill(label: "SIP", value: sec?.sipEnabled)
                        Pill(label: "Gatekeeper", value: sec?.gatekeeperEnabled)
                    } else {
                        Pill(label: "Defender", value: sec?.defenderEnabled)
                    }
                }
                HStack(alignment: .top, spacing: 14) {
                    Card(title: "Perangkat") {
                        KV(k: "Pengguna", v: s.loggedInUser)
                        KV(k: "Model", v: [s.manufacturer, s.model].compactMap { $0 }.joined(separator: " "))
                        KV(k: "Serial", v: s.serialNumber)
                        KV(k: "OS", v: s.osDescription)
                        KV(k: "Uptime", v: uptimeText(s.uptimeSeconds))
                        KV(k: "Agent", v: s.agentVersion)
                    }
                    Card(title: "Sumber daya") {
                        if let c = s.cpuPercent { KV(k: "CPU", v: String(format: "%.0f%%", c)) }
                        if let m = s.memory, m.totalMb > 0 {
                            let used = Double(m.totalMb - m.freeMb) / Double(m.totalMb)
                            KV(k: "Memori", v: String(format: "%.0f%% dari %.0f GB", used * 100, Double(m.totalMb) / 1024))
                            ProgressView(value: used)
                        }
                        ForEach(s.disks ?? [], id: \.name) { disk in
                            if disk.totalGb > 0 {
                                KV(k: "Disk \(disk.name)", v: "\(disk.freeGb) GB bebas dari \(disk.totalGb) GB")
                                ProgressView(value: Double(disk.totalGb - disk.freeGb) / Double(disk.totalGb))
                            }
                        }
                        if let b = s.battery, let p = b.chargePercent {
                            KV(k: "Baterai", v: "\(p)%" + (b.onAcPower == true ? " (mengisi/AC)" : ""))
                        }
                    }
                }
                Card(title: "Aplikasi hari ini (\(s.appsToday?.count ?? 0))") {
                    if let apps = s.appsToday, !apps.isEmpty {
                        ForEach(apps, id: \.self) { name in
                            Text(name).font(.callout)
                        }
                    } else {
                        Text("Belum ada data aplikasi hari ini.").foregroundStyle(.secondary)
                    }
                }
                Card(title: "Lokasi — perkiraan dari IP publik, setingkat kota (bukan GPS)") {
                    if locs.isEmpty {
                        Text("Belum ada catatan lokasi.").foregroundStyle(.secondary)
                    } else {
                        Map(position: $camera) {
                            MapPolyline(coordinates: locs.map { $0.coord }).stroke(.blue.opacity(0.5), lineWidth: 2)
                            ForEach(Array(locs.enumerated()), id: \.element.id) { i, l in
                                Marker(i == 0 ? "Terbaru: \(l.label)" : l.label, coordinate: l.coord).tint(i == 0 ? .red : .blue)
                            }
                        }
                        .frame(height: 320).clipShape(RoundedRectangle(cornerRadius: 8))
                        if let ip = s.location?.isp, !ip.isEmpty { KV(k: "ISP", v: ip) }
                        Divider()
                        ForEach(locs.prefix(30)) { l in
                            HStack {
                                Text(l.date?.formatted(date: .abbreviated, time: .shortened) ?? l.collectedAt).foregroundStyle(.secondary)
                                Text(l.label.isEmpty ? "tidak diketahui" : l.label)
                                Spacer()
                                Text(l.publicIp ?? "").foregroundStyle(.tertiary).textSelection(.enabled)
                            }.font(.callout)
                        }
                    }
                }
            }
            .padding(20)
        }
        .task(id: d.id) {
            locs = await client.locations(for: d.id)
            camera = .automatic
        }
    }
}
