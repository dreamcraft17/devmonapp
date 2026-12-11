// Device Monitor Notifier (macOS) — menampilkan pesan dari admin IT di tengah layar selama 5 detik.
// Berjalan di sesi login staff (LaunchAgent), tanpa ikon Dock. Hanya membaca message.json yang ditulis agent.
import AppKit

let dataDir = ProcessInfo.processInfo.environment["DEVICEMONITOR_DATA_DIR"] ?? "/Library/Application Support/DeviceMonitor"
let msgURL = URL(fileURLWithPath: dataDir).appendingPathComponent("message.json")
let screenURL = URL(fileURLWithPath: dataDir).appendingPathComponent("screen.json")

final class Overlay {
    private var panel: NSPanel?
    var showing: Bool { panel != nil }

    func show(_ text: String) {
        let maxW: CGFloat = 640, padX: CGFloat = 36, padY: CGFloat = 28

        let title = NSTextField(labelWithString: "PESAN DARI IT")
        title.font = .systemFont(ofSize: 12, weight: .bold)
        title.textColor = NSColor(red: 0.65, green: 0.55, blue: 0.98, alpha: 1)

        let body = NSTextField(wrappingLabelWithString: text)
        body.font = .systemFont(ofSize: 22, weight: .medium)
        body.textColor = .white
        body.alignment = .left
        body.preferredMaxLayoutWidth = maxW
        body.isSelectable = false

        let bodySize = body.sizeThatFits(NSSize(width: maxW, height: .greatestFiniteMagnitude))
        let w = max(360, min(maxW, bodySize.width)) + padX * 2
        let h = padY * 2 + 16 + 10 + bodySize.height

        let box = NSView(frame: NSRect(x: 0, y: 0, width: w, height: h))
        box.wantsLayer = true
        box.layer?.backgroundColor = NSColor(red: 0.11, green: 0.13, blue: 0.19, alpha: 0.96).cgColor
        box.layer?.cornerRadius = 18
        title.frame = NSRect(x: padX, y: h - padY - 16, width: w - padX * 2, height: 16)
        body.frame = NSRect(x: padX, y: padY, width: w - padX * 2, height: bodySize.height)
        box.addSubview(title); box.addSubview(body)

        let screen = NSScreen.main ?? NSScreen.screens[0]
        let f = screen.frame
        let p = NSPanel(contentRect: NSRect(x: f.midX - w / 2, y: f.midY - h / 2, width: w, height: h),
                        styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        p.isOpaque = false
        p.backgroundColor = .clear
        p.hasShadow = true
        p.level = .screenSaver              // di atas aplikasi lain, termasuk fullscreen
        p.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary]
        p.ignoresMouseEvents = true          // tidak menghalangi klik staff
        p.contentView = box
        p.alphaValue = 0
        p.orderFrontRegardless()             // tampil tanpa mencuri fokus
        panel = p
        NSAnimationContext.runAnimationGroup { $0.duration = 0.25; p.animator().alphaValue = 1 }

        DispatchQueue.main.asyncAfter(deadline: .now() + 5) { [weak self] in
            NSAnimationContext.runAnimationGroup({ $0.duration = 0.35; p.animator().alphaValue = 0 },
                                                 completionHandler: { p.orderOut(nil); self?.panel = nil })
        }
    }
}


// "Lihat layar" oleh admin IT: aktif hanya selama agent menulis screen.json (maks. 5 menit). Selama aktif ada banner merah
// permanen (staff bisa menekan Hentikan) dan snapshot JPEG dikirim tiap ±2,5 dtk ke topik Realtime acak. Tanpa banner = tanpa capture.
final class ScreenShare {
    private var banner: NSPanel?
    private var timer: Timer?
    private var activeId: Int64 = -1
    private var stoppedByStaff: Int64 = -1
    private var url = "", key = "", topic = ""
    private var expires = Date.distantPast
    private var busy = false
    private var askedPermission = false

    func poll() {
        if let data = try? Data(contentsOf: screenURL),
           let o = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
           let id = (o["sessionId"] as? NSNumber)?.int64Value,
           let u = o["url"] as? String, let k = o["key"] as? String, let t = o["topic"] as? String,
           let e = o["expiresUtc"] as? String, let exp = ShareDate.parse(e),
           id != stoppedByStaff, exp > Date() {
            if activeId != id { url = u; key = k; topic = t; expires = exp; activeId = id; start(id) }
            return
        }
        stop()
    }

    private func start(_ id: Int64) {
        if !CGPreflightScreenCaptureAccess() {
            if !askedPermission { askedPermission = true; CGRequestScreenCaptureAccess() }
        }
        showBanner(id)
        timer?.invalidate()
        timer = Timer.scheduledTimer(withTimeInterval: 2.5, repeats: true) { [weak self] _ in self?.sendFrame() }
    }

    private func stop() {
        timer?.invalidate(); timer = nil
        activeId = -1
        banner?.orderOut(nil); banner = nil
    }

    @objc func staffStop() { stoppedByStaff = activeId; stop() }

    private func showBanner(_ id: Int64) {
        banner?.orderOut(nil)
        let w: CGFloat = 400, h: CGFloat = 34
        let box = NSView(frame: NSRect(x: 0, y: 0, width: w, height: h))
        box.wantsLayer = true
        box.layer?.backgroundColor = NSColor(red: 0.73, green: 0.11, blue: 0.11, alpha: 0.97).cgColor
        box.layer?.cornerRadius = 8
        let label = NSTextField(labelWithString: "●  IT sedang melihat layar Anda")
        label.font = .systemFont(ofSize: 13, weight: .bold); label.textColor = .white
        label.frame = NSRect(x: 16, y: 8, width: 260, height: 18)
        let btn = NSButton(title: "Hentikan", target: self, action: #selector(staffStop))
        btn.bezelStyle = .rounded; btn.frame = NSRect(x: w - 100, y: 4, width: 90, height: 26)
        box.addSubview(label); box.addSubview(btn)
        let f = (NSScreen.main ?? NSScreen.screens[0]).frame
        let p = NSPanel(contentRect: NSRect(x: f.midX - w / 2, y: f.maxY - h - 28, width: w, height: h),
                        styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        p.isOpaque = false; p.backgroundColor = .clear; p.hasShadow = true
        p.level = .screenSaver
        p.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary]
        p.contentView = box
        p.orderFrontRegardless()
        banner = p
    }

    private func sendFrame() {
        if busy || activeId < 0 { return }
        if Date() >= expires { stop(); return }
        guard CGPreflightScreenCaptureAccess(), let img = capture() else { return }
        busy = true
        let body: [String: Any] = ["messages": [["topic": topic, "event": "frame",
            "payload": ["img": img, "t": ISO8601DateFormatter().string(from: Date())], "private": false]]]
        guard let u = URL(string: url + "/realtime/v1/api/broadcast"),
              let data = try? JSONSerialization.data(withJSONObject: body) else { busy = false; return }
        var req = URLRequest(url: u, timeoutInterval: 10)
        req.httpMethod = "POST"
        req.setValue(key, forHTTPHeaderField: "apikey")
        req.setValue("Bearer " + key, forHTTPHeaderField: "Authorization")
        req.setValue("application/json", forHTTPHeaderField: "Content-Type")
        req.httpBody = data
        URLSession.shared.dataTask(with: req) { [weak self] _, _, _ in DispatchQueue.main.async { self?.busy = false } }.resume()
    }

    /// Layar utama, lebar maks. 1280, JPEG base64 (turunkan kualitas bila >200 KB; batas Realtime 250 KB).
    private func capture() -> String? {
        guard let full = CGDisplayCreateImage(CGMainDisplayID()) else { return nil }
        let scale = min(1.0, 1280.0 / Double(full.width))
        let w = Int(Double(full.width) * scale), h = Int(Double(full.height) * scale)
        guard let ctx = CGContext(data: nil, width: w, height: h, bitsPerComponent: 8, bytesPerRow: 0,
                                  space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue) else { return nil }
        ctx.interpolationQuality = .high
        ctx.draw(full, in: CGRect(x: 0, y: 0, width: w, height: h))
        guard let small = ctx.makeImage() else { return nil }
        let rep = NSBitmapImageRep(cgImage: small)
        for q in [0.55, 0.4, 0.28] {
            if let d = rep.representation(using: .jpeg, properties: [.compressionFactor: q]), d.count < 200_000 || q == 0.28 {
                return d.base64EncodedString()
            }
        }
        return nil
    }
}

enum ShareDate {
    static func parse(_ s: String) -> Date? {
        let f = ISO8601DateFormatter()
        f.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        if let d = f.date(from: s) { return d }
        f.formatOptions = [.withInternetDateTime]
        return f.date(from: s)
    }
}

final class Delegate: NSObject, NSApplicationDelegate {
    let overlay = Overlay()
    let share = ScreenShare()
    var lastId: Int64 = 0
    var timer: Timer?

    func applicationDidFinishLaunching(_ n: Notification) {
        timer = Timer.scheduledTimer(withTimeInterval: 1, repeats: true) { [weak self] _ in self?.check(); self?.share.poll() }
    }

    func check() {
        if overlay.showing { return }
        guard let attrs = try? FileManager.default.attributesOfItem(atPath: msgURL.path),
              let mtime = attrs[.modificationDate] as? Date,
              let data = try? Data(contentsOf: msgURL),
              let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let id = (obj["id"] as? NSNumber)?.int64Value, id != lastId else { return }
        lastId = id
        // Pesan basi (mis. app baru login) jangan ditampilkan.
        if Date().timeIntervalSince(mtime) > 30 { return }
        guard let text = obj["text"] as? String, !text.trimmingCharacters(in: .whitespaces).isEmpty else { return }
        overlay.show(text)
    }
}

let app = NSApplication.shared
app.setActivationPolicy(.accessory)
let delegate = Delegate()
app.delegate = delegate
app.run()
