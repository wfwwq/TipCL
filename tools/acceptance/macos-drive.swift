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
        let task = Process()
        task.executableURL = URL(fileURLWithPath: "/usr/sbin/screencapture")
        task.arguments = ["-x", args[index + 1]]
        try? task.run()
        task.waitUntilExit()
        print("SHOT \(args[index + 1])")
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
