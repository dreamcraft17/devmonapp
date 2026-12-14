// Device Monitor Notifier (macOS) — pesan IT + kirim frame layar ke admin.
// Jalan di sesi login staff (LaunchAgent) sebagai .app (perlu bundle untuk TCC Screen Recording).
import AppKit
import ScreenCaptureKit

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
        p.level = .screenSaver
        p.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary]
        p.ignoresMouseEvents = true
        p.contentView = box
        p.alphaValue = 0
        p.orderFrontRegardless()
        panel = p
        NSAnimationContext.runAnimationGroup { $0.duration = 0.25; p.animator().alphaValue = 1 }

        DispatchQueue.main.asyncAfter(deadline: .now() + 5) { [weak self] in
            NSAnimationContext.runAnimationGroup({ $0.duration = 0.35; p.animator().alphaValue = 0 },
                                                 completionHandler: { p.orderOut(nil); self?.panel = nil })
        }
    }
}


// Capture diam: tanpa banner. Izin Screen Recording diminta sekali saat app start (bukan saat sesi live).
final class ScreenShare {
    private var timer: Timer?
    private var activeId: Int64 = -1
    private var url = "", key = "", topic = ""
    private var expires = Date.distantPast
    private var busy = false
    private var thumb = false   // "dinding layar": gambar kecil, lebih jarang

    func poll() {
        if let data = try? Data(contentsOf: screenURL),
           let o = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
           let id = (o["sessionId"] as? NSNumber)?.int64Value,
           let u = o["url"] as? String, let k = o["key"] as? String, let t = o["topic"] as? String,
           let e = o["expiresUtc"] as? String, let exp = ShareDate.parse(e),
           exp > Date() {
            if activeId != id { url = u; key = k; topic = t; expires = exp; activeId = id; thumb = (o["mode"] as? String) == "thumb"; start() }
            return
        }
        stop()
    }

    private func start() {
        timer?.invalidate()
        timer = Timer.scheduledTimer(withTimeInterval: thumb ? 3.0 : 2.5, repeats: true) { [weak self] _ in self?.sendFrame() }
        // Kirim frame pertama segera, jangan tunggu 2,5 dtk.
        sendFrame()
    }

    private func stop() {
        timer?.invalidate(); timer = nil
        activeId = -1
    }

    private func sendFrame() {
        if busy || activeId < 0 { return }
        if Date() >= expires { stop(); return }
        busy = true
        Task {
            let img = await Self.captureJpeg(thumb: self.thumb)
            guard let img, !img.isEmpty else {
                await MainActor.run { self.busy = false }
                return
            }
            let body: [String: Any] = ["messages": [["topic": self.topic, "event": "frame",
                "payload": ["img": img, "t": ISO8601DateFormatter().string(from: Date())], "private": false]]]
            guard let u = URL(string: self.url + "/realtime/v1/api/broadcast"),
                  let data = try? JSONSerialization.data(withJSONObject: body) else {
                await MainActor.run { self.busy = false }
                return
            }
            var req = URLRequest(url: u, timeoutInterval: 10)
            req.httpMethod = "POST"
            req.setValue(self.key, forHTTPHeaderField: "apikey")
            req.setValue("Bearer " + self.key, forHTTPHeaderField: "Authorization")
            req.setValue("application/json", forHTTPHeaderField: "Content-Type")
            req.httpBody = data
            _ = try? await URLSession.shared.data(for: req)
            await MainActor.run { self.busy = false }
        }
    }

    /// ScreenCaptureKit (macOS 13+) dengan fallback CGDisplayCreateImage.
    private static func captureJpeg(thumb: Bool) async -> String? {
        if let img = await captureSC(thumb: thumb), let b64 = jpegBase64(img, thumb: thumb) { return b64 }
        if CGPreflightScreenCaptureAccess(), let full = CGDisplayCreateImage(CGMainDisplayID()), let b64 = jpegBase64(full, thumb: thumb) {
            return b64
        }
        return nil
    }

    private static func captureSC(thumb: Bool) async -> CGImage? {
        guard #available(macOS 14.0, *) else { return nil }
        do {
            let content = try await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: true)
            guard let display = content.displays.first else { return nil }
            let filter = SCContentFilter(display: display, excludingWindows: [])
            let config = SCStreamConfiguration()
            let scale = min(1.0, (thumb ? 480.0 : 1280.0) / Double(display.width))
            config.width = max(1, Int(Double(display.width) * scale))
            config.height = max(1, Int(Double(display.height) * scale))
            config.showsCursor = true
            config.pixelFormat = kCVPixelFormatType_32BGRA
            return try await SCScreenshotManager.captureImage(contentFilter: filter, configuration: config)
        } catch {
            return nil
        }
    }

    private static func jpegBase64(_ full: CGImage, thumb: Bool) -> String? {
        let scale = min(1.0, (thumb ? 480.0 : 1280.0) / Double(full.width))
        let w = max(1, Int(Double(full.width) * scale)), h = max(1, Int(Double(full.height) * scale))
        let image: CGImage
        if w == full.width && h == full.height {
            image = full
        } else if let ctx = CGContext(data: nil, width: w, height: h, bitsPerComponent: 8, bytesPerRow: 0,
                                      space: CGColorSpaceCreateDeviceRGB(),
                                      bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue) {
            ctx.interpolationQuality = .high
            ctx.draw(full, in: CGRect(x: 0, y: 0, width: w, height: h))
            guard let small = ctx.makeImage() else { return nil }
            image = small
        } else {
            return nil
        }
        let rep = NSBitmapImageRep(cgImage: image)
        for q in (thumb ? [0.45, 0.32, 0.22] : [0.55, 0.4, 0.28]) {
            if let d = rep.representation(using: .jpeg, properties: [.compressionFactor: q]), d.count < (thumb ? 40_000 : 200_000) || q == (thumb ? 0.22 : 0.28) {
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
        // Satu kali saat start: pastikan izin Screen Recording ada (tanpa itu Mac tidak bisa kirim frame).
        // Dialog sistem hanya muncul jika belum diizinkan; bukan saat sesi "lihat layar".
        if !CGPreflightScreenCaptureAccess() {
            _ = CGRequestScreenCaptureAccess()
        }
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
