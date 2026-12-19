import Cocoa
import ApplicationServices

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

func windows() -> [[String: Any]] {
    (CGWindowListCopyWindowInfo([.optionOnScreenOnly], kCGNullWindowID) as? [[String: Any]]) ?? []
}

func click(_ x: Double, _ y: Double) {
    let p = CGPoint(x: x, y: y)
    CGEvent(mouseEventSource: nil, mouseType: .mouseMoved, mouseCursorPosition: p, mouseButton: .left)?.post(tap: .cghidEventTap)
    usleep(80000)
    CGEvent(mouseEventSource: nil, mouseType: .leftMouseDown, mouseCursorPosition: p, mouseButton: .left)?.post(tap: .cghidEventTap)
    usleep(90000)
    CGEvent(mouseEventSource: nil, mouseType: .leftMouseUp, mouseCursorPosition: p, mouseButton: .left)?.post(tap: .cghidEventTap)
}

let args = CommandLine.arguments
let cmd = args.count > 1 ? args[1] : ""

if cmd == "trust" {
    print("AX_TRUSTED \(AXIsProcessTrusted())")
    print("DISPLAY \(CGDisplayPixelsWide(CGMainDisplayID()))x\(CGDisplayPixelsHigh(CGMainDisplayID()))")
    for w in windows() {
        let name = w[kCGWindowOwnerName as String] as? String ?? ""
        let pid = w[kCGWindowOwnerPID as String] as? Int ?? 0
        let b = w[kCGWindowBounds as String] as? [String: Any] ?? [:]
        print("WIN \(pid) \(name) \(b["X"] ?? 0),\(b["Y"] ?? 0) \(b["Width"] ?? 0)x\(b["Height"] ?? 0)")
    }
} else if cmd == "dump", args.count > 2, let pid = pid_t(args[2]) {
    let app = AXUIElementCreateApplication(pid)
    var lines: [String] = []
    var v: CFTypeRef?
    let err = AXUIElementCopyAttributeValue(app, kAXWindowsAttribute as CFString, &v)
    lines.append("AXWINDOWS err=\(err.rawValue) count=\((v as? [AXUIElement])?.count ?? -1)")
    dump(app, 0, 6, &lines)
    print(lines.prefix(240).joined(separator: "\n"))
} else if cmd == "press", args.count > 3, let pid = pid_t(args[2]) {
    let app = AXUIElementCreateApplication(pid)
    var lines: [String] = []
    dump(app, 0, 8, &lines)
    guard let hit = lines.firstIndex(where: { $0.contains(args[3]) }) else {
        print("PRESS_MISS \(args[3])")
        exit(0)
    }
    print("PRESS_HIT_LINE \(hit) \(lines[hit])")
} else if cmd == "click", args.count > 3, let x = Double(args[2]), let y = Double(args[3]) {
    click(x, y)
    print("CLICKED \(x),\(y)")
}
