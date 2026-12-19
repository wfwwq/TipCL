import Cocoa
import ApplicationServices

func click(_ x: Double, _ y: Double) {
    let p = CGPoint(x: x, y: y)
    CGEvent(mouseEventSource: nil, mouseType: .mouseMoved, mouseCursorPosition: p, mouseButton: .left)?.post(tap: .cghidEventTap)
    usleep(120000)
    CGEvent(mouseEventSource: nil, mouseType: .leftMouseDown, mouseCursorPosition: p, mouseButton: .left)?.post(tap: .cghidEventTap)
    usleep(120000)
    CGEvent(mouseEventSource: nil, mouseType: .leftMouseUp, mouseCursorPosition: p, mouseButton: .left)?.post(tap: .cghidEventTap)
    usleep(120000)
}

func key(_ code: CGKeyCode, _ flags: CGEventFlags) {
    let down = CGEvent(keyboardEventSource: nil, virtualKey: code, keyDown: true)!
    down.flags = flags
    down.post(tap: .cghidEventTap)
    usleep(60000)
    let up = CGEvent(keyboardEventSource: nil, virtualKey: code, keyDown: false)!
    up.flags = flags
    up.post(tap: .cghidEventTap)
    usleep(90000)
}

func typeText(_ text: String) {
    for unit in text.utf16 {
        var c = unit
        let down = CGEvent(keyboardEventSource: nil, virtualKey: 0, keyDown: true)!
        down.keyboardSetUnicodeString(stringLength: 1, unicodeString: &c)
        down.post(tap: .cghidEventTap)
        let up = CGEvent(keyboardEventSource: nil, virtualKey: 0, keyDown: false)!
        up.keyboardSetUnicodeString(stringLength: 1, unicodeString: &c)
        up.post(tap: .cghidEventTap)
        usleep(15000)
    }
}

// The open panel is an out-of-process AppKit service; it ignores CGEvent unicode
// payloads, so type with the US hardware keycodes a real keyboard would send.
let keyMap: [Character: CGKeyCode] = [
    "a": 0, "s": 1, "d": 2, "f": 3, "h": 4, "g": 5, "z": 6, "x": 7, "c": 8, "v": 9,
    "b": 11, "q": 12, "w": 13, "e": 14, "r": 15, "y": 16, "t": 17,
    "1": 18, "2": 19, "3": 20, "4": 21, "6": 22, "5": 23, "=": 24, "9": 25, "7": 26,
    "-": 27, "_": 27, "8": 28, "0": 29, "]": 30, "o": 31, "u": 32, "[": 33, "i": 34, "p": 35,
    "l": 37, "j": 38, "'": 39, "k": 40, ";": 41, "\\": 42, ",": 43, "/": 44,
    "n": 45, "m": 46, ".": 47, " ": 49, "`": 50
]

func typeKeys(_ text: String) {
    for ch in text {
        let lower = Character(ch.lowercased())
        guard let code = keyMap[lower] else { continue }
        var flags: CGEventFlags = []
        if ch != lower || ch == "_" { flags.insert(.maskShift) }
        let down = CGEvent(keyboardEventSource: nil, virtualKey: code, keyDown: true)!
        down.flags = flags
        down.post(tap: .cghidEventTap)
        usleep(12000)
        let up = CGEvent(keyboardEventSource: nil, virtualKey: code, keyDown: false)!
        up.flags = flags
        up.post(tap: .cghidEventTap)
        usleep(12000)
    }
}

func doubleClick(_ x: Double, _ y: Double) {
    let p = CGPoint(x: x, y: y)
    CGEvent(mouseEventSource: nil, mouseType: .mouseMoved, mouseCursorPosition: p, mouseButton: .left)?.post(tap: .cghidEventTap)
    usleep(50000)
    for _ in 0..<2 {
        CGEvent(mouseEventSource: nil, mouseType: .leftMouseDown, mouseCursorPosition: p, mouseButton: .left)?.post(tap: .cghidEventTap)
        usleep(40000)
        CGEvent(mouseEventSource: nil, mouseType: .leftMouseUp, mouseCursorPosition: p, mouseButton: .left)?.post(tap: .cghidEventTap)
        usleep(70000)
    }
}

func attr(_ e: AXUIElement, _ k: String) -> CFTypeRef? {
    var v: CFTypeRef?
    return AXUIElementCopyAttributeValue(e, k as CFString, &v) == .success ? v : nil
}

func str(_ e: AXUIElement, _ k: String) -> String {
    (attr(e, k) as? String) ?? ""
}

func dump(_ e: AXUIElement, _ d: Int, _ maxDepth: Int, _ out: inout [String]) {
    if d > maxDepth { return }
    let kids = (attr(e, kAXChildrenAttribute) as? [AXUIElement]) ?? []
    out.append(String(repeating: " ", count: d) + str(e, kAXRoleAttribute) + "|" + str(e, kAXTitleAttribute) + "|" + ((attr(e, kAXValueAttribute) as? String) ?? ""))
    for k in kids { dump(k, d + 1, maxDepth, &out) }
}

let args = CommandLine.arguments
var index = 1

while index < args.count {
    let cmd = args[index]
    if cmd == "click", index + 2 < args.count, let x = Double(args[index + 1]), let y = Double(args[index + 2]) {
        click(x, y)
        print("CLICK \(x),\(y)")
        index += 3
    } else if cmd == "key", index + 2 < args.count, let code = CGKeyCode(args[index + 1]) {
        var flags: CGEventFlags = []
        for name in args[index + 2].split(separator: ",") {
            if name == "cmd" { flags.insert(.maskCommand) }
            if name == "shift" { flags.insert(.maskShift) }
            if name == "alt" { flags.insert(.maskAlternate) }
        }
        key(code, flags)
        print("KEY \(code) \(args[index + 2])")
        index += 3
    } else if cmd == "display", index + 2 < args.count, let w = Int(args[index + 1]), let h = Int(args[index + 2]) {
        var count: UInt32 = 0
        CGGetActiveDisplayList(0, nil, &count)
        var displays = [CGDirectDisplayID](repeating: 0, count: Int(count))
        CGGetActiveDisplayList(count, &displays, &count)
        for display in displays {
            let modes = (CGDisplayCopyAllDisplayModes(display, nil) as? [CGDisplayMode]) ?? []
            if let mode = modes.first(where: { $0.width == w && $0.height == h }) {
                CGDisplaySetDisplayMode(display, mode, nil)
                print("DISPLAY \(w)x\(h)")
                break
            }
        }
        index += 3
    } else if cmd == "modes" {
        var count: UInt32 = 0
        CGGetActiveDisplayList(0, nil, &count)
        var displays = [CGDirectDisplayID](repeating: 0, count: Int(count))
        CGGetActiveDisplayList(count, &displays, &count)
        for display in displays {
            let modes = (CGDisplayCopyAllDisplayModes(display, nil) as? [CGDisplayMode]) ?? []
            print("DISPLAYS \(display) modes=\(modes.count)")
            for mode in modes { print("MODE \(mode.width)x\(mode.height) \(mode.pixelWidth)x\(mode.pixelHeight)") }
        }
        index += 1
    } else if cmd == "displaymax" {
        var count: UInt32 = 0
        CGGetActiveDisplayList(0, nil, &count)
        var displays = [CGDirectDisplayID](repeating: 0, count: Int(count))
        CGGetActiveDisplayList(count, &displays, &count)
        for display in displays {
            let modes = (CGDisplayCopyAllDisplayModes(display, nil) as? [CGDisplayMode]) ?? []
            if let best = modes.filter({ $0.pixelWidth <= $0.width * 1 && $0.height >= 900 }).max(by: { $0.width * $0.height < $1.width * $1.height }) {
                CGDisplaySetDisplayMode(display, best, nil)
                print("DISPLAY \(best.width)x\(best.height)")
            } else if let best = modes.max(by: { $0.width * $0.height < $1.width * $1.height }) {
                CGDisplaySetDisplayMode(display, best, nil)
                print("DISPLAY \(best.width)x\(best.height)")
            }
        }
        index += 1
    } else if cmd == "type", index + 1 < args.count {
        typeText(args[index + 1])
        print("TYPE \(args[index + 1])")
        index += 2
    } else if cmd == "keys", index + 1 < args.count {
        typeKeys(args[index + 1])
        print("KEYS \(args[index + 1])")
        index += 2
    } else if cmd == "dclick", index + 2 < args.count, let x = Double(args[index + 1]), let y = Double(args[index + 2]) {
        doubleClick(x, y)
        print("DCLICK \(x),\(y)")
        index += 3
    } else if cmd == "clip", index + 1 < args.count {
        let pasteboard = NSPasteboard.general
        pasteboard.clearContents()
        pasteboard.setString(args[index + 1], forType: .string)
        print("CLIP \(args[index + 1])")
        index += 2
    } else if cmd == "sleep", index + 1 < args.count, let ms = UInt32(args[index + 1]) {
        usleep(ms * 1000)
        index += 2
    } else if cmd == "shot", index + 1 < args.count {
        let path = args[index + 1] as String
        var written = false
        for attempt in 0..<3 {
            try? FileManager.default.removeItem(atPath: path)
            let task = Process()
            task.executableURL = URL(fileURLWithPath: "/usr/sbin/screencapture")
            task.arguments = ["-x", path]
            do { try task.run() } catch {
                print("SHOT_RUN_FAILED \(path) \(error)")
                break
            }
            task.waitUntilExit()
            // The capture helper can outlive the command briefly; do not let the
            // next stage kill the session before the PNG is on disk.
            for _ in 0..<30 {
                let size = ((try? FileManager.default.attributesOfItem(atPath: path))?[.size] as? NSNumber)?.intValue ?? 0
                if size > 0 { written = true; break }
                usleep(100000)
            }
            if written { break }
            print("SHOT_RETRY \(path) attempt \(attempt + 1) status \(task.terminationStatus)")
        }
        // screencapture can hand the PNG off to a helper; keep this process (and
        // the window session) alive briefly so the file is complete on disk.
        if written { usleep(800000) }
        print(written ? "SHOT \(path)" : "SHOT_FAILED \(path)")
        index += 2
    } else if cmd == "dump", index + 1 < args.count, let pid = pid_t(args[index + 1]) {
        var lines: [String] = []
        dump(AXUIElementCreateApplication(pid), 0, 8, &lines)
        print(lines.prefix(400).joined(separator: "\n"))
        index += 2
    } else {
        index += 1
    }
}
